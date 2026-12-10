using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers.Generation;

/// <summary>Which contracts the generator found, including any it refused. The build analyzer compares that set with the finished compilation.</summary>
internal sealed class ContractDiscovery(HashSet<string> names, HashSet<string> inputs)
{
    private const string Hint = "Oahu.ContractDiscovery.g.cs";
    private const string Header = "// Oahu contract discovery v1";
    private const string Option = "build_property.OahuCheckContractDiscovery";

    private (Compilation Compilation, ContractValues? Values)? _generatorInputs;

    internal static void Register(
        IncrementalGeneratorInitializationContext context, IncrementalValuesProvider<string> contractNames, IncrementalValueProvider<string> inputFiles)
    {
        var builds = context.AnalyzerConfigOptionsProvider.SelectMany(static (options, _) =>
            Enabled(options) ? ImmutableArray.Create(true) : []);
        var inventory = builds.Combine(contractNames.Collect().Combine(inputFiles)).Select(static (pair, _) => pair.Right);
        context.RegisterImplementationSourceOutput(inventory, static (output, contents) =>
        {
            // Comments keep the inventory out of the assembly. Even the empty set records that the generator ran.
            var (read, files) = contents;
            var entries = read.OrderBy(name => name, StringComparer.Ordinal).Select(name => "// " + name + "\n");
            output.AddSource(Hint, Header + "\n// " + files + "\n" + string.Concat(entries));
        });
    }

    internal static ContractDiscovery? Read(Compilation compilation, AnalyzerConfigOptionsProvider options, CancellationToken cancellation)
    {
        if (!Enabled(options))
            return null;

        var suffix = typeof(ExporterGenerator).FullName + "/" + Hint;
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (!tree.FilePath.Replace('\\', '/').EndsWith("/" + suffix, StringComparison.Ordinal))
                continue;

            var lines = tree.GetText(cancellation).Lines;
            if (lines.Count < 2 || lines[0].ToString() != Header || !lines[1].ToString().StartsWith("// ", StringComparison.Ordinal))
                continue;
            var names = new HashSet<string>(lines.Skip(2).Select(line => line.ToString())
                .Where(line => line.StartsWith("// ", StringComparison.Ordinal)).Select(line => line.Substring(3)), StringComparer.Ordinal);
            var inputs = new HashSet<string>(lines[1].ToString().Substring(3).Split(' '), StringComparer.Ordinal);
            return new ContractDiscovery(names, inputs);
        }
        return null;
    }

    internal bool Missed(INamedTypeSymbol contract, Compilation compilation, AnalyzerConfigOptionsProvider options)
    {
        var name = ExporterGenerator.MetadataName(contract);
        if (names.Contains(name))
            return false;

        // An edit can introduce a contract between generator runs. If the current project and initialization
        // sources already declare it with its attribute, regenerating can discover it.
        if (_generatorInputs is null)
        {
            var original = compilation.RemoveSyntaxTrees(compilation.SyntaxTrees.Where(tree => !ExporterSignature.IsInput(compilation, tree, inputs, options)));
            _generatorInputs = (original, ContractValues.Create(original));
        }
        var (before, values) = _generatorInputs.Value;
        return before.Assembly.GetTypeByMetadataName(name) is not { } prior || values is null || !values.IsContract(prior);
    }

    private static bool Enabled(AnalyzerConfigOptionsProvider options) =>
        options.GlobalOptions.TryGetValue(Option, out var value) && bool.TryParse(value, out var enabled) && enabled;
}

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers.Generation;

/// <summary>Which contracts the generator found, including any it refused. The build analyzer compares that set with the finished compilation.</summary>
internal sealed class ContractDiscovery(HashSet<string> names, string inputSnapshot)
{
    private const string Hint = "Oahu.ContractDiscovery.g.cs";
    private const string Header = "// Oahu contract discovery v1";
    private const string Option = "build_property.OahuCheckContractDiscovery";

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
        // A project that compiles the generator's output folder again has the previous run's inventory too, at the path
        // of this run's, so with its Compile item's options. The compiler adds generated files after the project's: this
        // run's inventory is the last at its path. A Compile item alone at its path is a saved inventory with none from
        // this run beside it, as where the analyzer runs without the generator: discovery did not run.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees.Reverse())
        {
            if (!tree.FilePath.Replace('\\', '/').EndsWith("/" + suffix, StringComparison.Ordinal))
                continue;
            var last = seen.Add(tree.FilePath);
            if (GeneratorInputs.IsCompileItem(tree, options) &&
                !(last && compilation.SyntaxTrees.Count(other => other.FilePath == tree.FilePath) > 1))
            {
                continue;
            }

            var lines = tree.GetText(cancellation).Lines;
            if (lines.Count < 2 || lines[0].ToString() != Header || !lines[1].ToString().StartsWith("// ", StringComparison.Ordinal))
                continue;
            var names = new HashSet<string>(lines.Skip(2).Select(line => line.ToString())
                .Where(line => line.StartsWith("// ", StringComparison.Ordinal)).Select(line => line.Substring(3)), StringComparer.Ordinal);
            return new ContractDiscovery(names, lines[1].ToString().Substring(3));
        }
        return null;
    }

    internal bool Missed(INamedTypeSymbol contract, ExporterSignature exporterSignature)
    {
        var name = ExporterGenerator.MetadataName(contract);
        if (names.Contains(name))
            return false;

        // An edit can introduce a contract between generator runs. If the current project and initialization
        // sources already declare it with its attribute, regenerating can discover it.
        var (before, values) = exporterSignature.InputsFor(inputSnapshot);
        return before.Assembly.GetTypeByMetadataName(name) is not { } prior || values is null || !values.IsContract(prior);
    }

    private static bool Enabled(AnalyzerConfigOptionsProvider options) =>
        options.GlobalOptions.TryGetValue(Option, out var value) && bool.TryParse(value, out var enabled) && enabled;
}

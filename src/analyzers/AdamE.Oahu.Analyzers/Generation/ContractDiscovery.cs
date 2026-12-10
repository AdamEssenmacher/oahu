using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers.Generation;

/// <summary>Which contracts the generator found, including any it refused. The build analyzer compares that set with the finished compilation.</summary>
internal static class ContractDiscovery
{
    private const string Hint = "Oahu.ContractDiscovery.g.cs";
    private const string Header = "// Oahu contract discovery v1";
    private const string Option = "build_property.OahuCheckContractDiscovery";

    internal static void Register(IncrementalGeneratorInitializationContext context, IncrementalValuesProvider<string> names)
    {
        var enabled = context.AnalyzerConfigOptionsProvider.Select(static (options, _) => Enabled(options));
        context.RegisterImplementationSourceOutput(enabled.Combine(names.Collect()), static (output, pair) =>
        {
            if (pair.Left)
            {
                // Comments keep the inventory out of the assembly. Even the empty set records that the generator ran.
                output.AddSource(Hint, Header + "\n" + string.Join("", pair.Right.OrderBy(name => name, StringComparer.Ordinal)
                    .Select(name => "// " + name + "\n")));
            }
        });
    }

    internal static HashSet<string>? Read(Compilation compilation, AnalyzerConfigOptionsProvider options, CancellationToken cancellation)
    {
        if (!Enabled(options))
            return null;

        var suffix = typeof(ExporterGenerator).FullName + "/" + Hint;
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (!tree.FilePath.Replace('\\', '/').EndsWith("/" + suffix, StringComparison.Ordinal))
                continue;

            var lines = tree.GetText(cancellation).Lines;
            if (lines[0].ToString() != Header)
                continue;
            return new HashSet<string>(lines.Skip(1).Select(line => line.ToString())
                .Where(line => line.StartsWith("// ", StringComparison.Ordinal)).Select(line => line.Substring(3)), StringComparer.Ordinal);
        }
        return null;
    }

    private static bool Enabled(AnalyzerConfigOptionsProvider options) =>
        options.GlobalOptions.TryGetValue(Option, out var value) && bool.TryParse(value, out var enabled) && enabled;
}

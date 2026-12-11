using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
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

        var suffix = "/" + typeof(ExporterGenerator).FullName + "/" + Hint;
        // A project that compiles a generator output folder again has a previous run's inventory as a Compile item. This
        // run's inventory is not one, unless a saved copy shares its path and so its options; the compiler adds
        // generated files after the project's, so it is then the last at that path. A Compile item alone at its path is a
        // saved copy with none from this run beside it, as where the analyzer runs without the generator. Paths are
        // compared as the analyzer config compares them.
        // The file name has no separator, so a tree whose path does not end with it is no inventory in any spelling: only
        // those that do are normalised, once each.
        var inventories = compilation.SyntaxTrees.Where(tree => tree.FilePath.EndsWith(Hint, StringComparison.Ordinal))
            .Select(tree => (Tree: tree, Path: PathOf(tree.FilePath))).Where(each => each.Path.EndsWith(suffix, StringComparison.Ordinal)).ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (tree, path) in Enumerable.Reverse(inventories))
        {
            var last = seen.Add(path);
            if (GeneratorInputs.IsCompileItem(tree, options) && !(last && inventories.Count(other => other.Path == path) > 1))
                continue;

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

    // A path as the analyzer config matches it against its sections, so two trees with one key get one section's options.
    // This repeats Roslyn's AnalyzerConfigSet.GetOptionsForSourcePath (5.12): each run of '\\' or '/' is one '/', a leading
    // pair kept; in an absolute path, the parts between ':' and separators lose '.' and take back one part for each '..';
    // on Windows the drive letter is upper case (Roslyn uses the current culture, which differs only for a Turkish 'i:').
    // Names are then compared with case.
    internal static string PathOf(string path)
    {
        var collapsed = new StringBuilder(path.Length);
        var start = path.Length > 1 && IsSeparator(path[0]) && IsSeparator(path[1]) ? 2 : 0;
        collapsed.Append('/', start);
        var inSeparators = false;
        for (var i = start; i < path.Length; i++)
        {
            if (IsSeparator(path[i]) && !inSeparators)
                collapsed.Append('/');
            else if (!IsSeparator(path[i]))
                collapsed.Append(path[i]);
            inSeparators = IsSeparator(path[i]);
        }

        var result = collapsed.ToString();
        var windows = Path.DirectorySeparatorChar != '/';
        var drive = windows && result.Length >= 3 && result[1] == ':' && result[2] == '/';
        if (drive || (result.Length > 1 && result[0] == '/'))
        {
            var kept = new List<string>();
            foreach (var part in result.Split(':', Path.DirectorySeparatorChar, '/').Where(part => part != ".").Skip(drive ? 2 : 1))
            {
                if (part != "..")
                    kept.Add(part);
                else if (kept.Count > 0)
                    kept.RemoveAt(kept.Count - 1);
            }
            result = (drive ? result.Substring(0, 2) : "") + "/" + string.Join("/", kept);
        }
        return drive ? char.ToUpperInvariant(result[0]) + result.Substring(1) : result;

        static bool IsSeparator(char c) => c is '\\' or '/';
    }

    private static bool Enabled(AnalyzerConfigOptionsProvider options) =>
        options.GlobalOptions.TryGetValue(Option, out var value) && bool.TryParse(value, out var enabled) && enabled;
}

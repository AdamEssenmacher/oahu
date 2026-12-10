using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers.Generation;

internal static class GeneratorInputs
{
    internal static bool IsProjectSource(SyntaxTree tree, AnalyzerConfigOptionsProvider options) =>
        options.GetOptions(tree).TryGetValue("build_metadata.Compile.OahuProjectSource", out var source) &&
        bool.TryParse(source, out var marked) && marked;

    // Marked files are available to the generator even after an edit. Remember the remaining inputs,
    // including post-initialization output, without embedding checkout paths in the generated assembly.
    internal static ImmutableArray<string> UnmarkedChecksums(Compilation compilation, AnalyzerConfigOptionsProvider options,
        CancellationToken cancellationToken) =>
        [.. compilation.SyntaxTrees.Where(tree => !IsProjectSource(tree, options)).Select(tree => Checksum(tree, cancellationToken))
            .Distinct(StringComparer.Ordinal).OrderBy(checksum => checksum, StringComparer.Ordinal)];

    internal static Compilation Current(Compilation compilation, AnalyzerConfigOptionsProvider options, HashSet<string> entries,
        CancellationToken cancellationToken) =>
        compilation.RemoveSyntaxTrees(compilation.SyntaxTrees.Where(tree =>
            !IsProjectSource(tree, options) && !entries.Contains(Checksum(tree, cancellationToken))));

    private static string Checksum(SyntaxTree tree, CancellationToken cancellationToken) =>
        Convert.ToBase64String(tree.GetText(cancellationToken).GetChecksum().ToArray());
}

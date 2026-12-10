using System.Collections.Generic;
using System.Linq;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers.Generation;

internal static class GeneratorInputs
{
    internal const string Constant = "OahuInputFiles";

    // The MSBuild metadata the package sets on the project's own Compile items.
    internal const string ProjectSource = "build_metadata.Compile.OahuProjectSource";

    internal static bool IsProjectSource(SyntaxTree tree, AnalyzerConfigOptionsProvider options) =>
        options.GetOptions(tree).TryGetValue(ProjectSource, out var source) &&
        bool.TryParse(source, out var marked) && marked;

    // Both hosts see the compiler's path map. Keep the compact identity in generated metadata, never the path.
    internal static string FileId(Compilation compilation, SyntaxTree tree) => FileId(InputPath(compilation.Options.SourceReferenceResolver, tree));

    internal static string InputPath(SourceReferenceResolver? resolver, SyntaxTree tree) =>
        resolver?.NormalizePath(tree.FilePath, baseFilePath: null) ?? tree.FilePath;

    internal static string FileId(string path) => ContractSignature.HashText(ContractSignature.Hash(path));

    internal static bool IsInput(Compilation compilation, SyntaxTree tree, HashSet<string> inputs, AnalyzerConfigOptionsProvider options) =>
        options.GetOptions(tree).TryGetValue(ProjectSource, out _) || inputs.Contains(FileId(compilation, tree));

    internal static string Read(INamedTypeSymbol exporter) =>
        exporter.GetMembers(Constant).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue as string ?? "";

    internal static Compilation Current(Compilation compilation, AnalyzerConfigOptionsProvider options, HashSet<string> inputs) =>
        compilation.RemoveSyntaxTrees(compilation.SyntaxTrees.Where(tree => !IsInput(compilation, tree, inputs, options)));
}

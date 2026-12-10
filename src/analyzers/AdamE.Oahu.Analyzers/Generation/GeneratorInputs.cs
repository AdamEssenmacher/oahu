using System;
using System.Collections.Generic;
using System.Linq;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers.Generation;

internal static class GeneratorInputs
{
    internal const string Constant = "OahuInputFiles";

    internal static bool IsProjectSource(SyntaxTree tree, AnalyzerConfigOptionsProvider options) =>
        options.GetOptions(tree).TryGetValue("build_metadata.Compile.OahuProjectSource", out var source) &&
        bool.TryParse(source, out var marked) && marked;

    // Both hosts see the compiler's path map. Keep the compact identity in generated metadata, never the path.
    internal static string FileId(Compilation compilation, SyntaxTree tree) => FileId(InputPath(compilation, tree));

    internal static string InputPath(Compilation compilation, SyntaxTree tree) =>
        compilation.Options.SourceReferenceResolver?.NormalizePath(tree.FilePath, baseFilePath: null) ?? tree.FilePath;

    internal static string FileId(string path) => ContractSignature.HashText(ContractSignature.Hash(path));

    internal static bool IsInput(Compilation compilation, SyntaxTree tree, HashSet<string> inputs, AnalyzerConfigOptionsProvider options) =>
        options.GetOptions(tree).TryGetValue("build_metadata.Compile.OahuProjectSource", out _) || inputs.Contains(FileId(compilation, tree));

    internal static HashSet<string> Read(INamedTypeSymbol exporter)
    {
        var files = exporter.GetMembers(Constant).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue as string;
        return new HashSet<string>((files ?? "").Split(' '), StringComparer.Ordinal);
    }

    internal static Compilation Current(Compilation compilation, AnalyzerConfigOptionsProvider options, HashSet<string> inputs) =>
        compilation.RemoveSyntaxTrees(compilation.SyntaxTrees.Where(tree => !IsInput(compilation, tree, inputs, options)));
}

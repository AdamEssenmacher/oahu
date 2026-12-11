using System;
using System.Buffers.Binary;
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

    // A single fingerprint keeps its original spelling. Pack larger snapshots as one base64 string.
    // Sort before writing so source tree order does not affect the generated text.
    internal static string Encode(SortedSet<ulong> hashes)
    {
        if (hashes.Count == 0)
            return "";
        if (hashes.Count == 1)
            return ContractSignature.HashText(hashes.Min);

        var bytes = new byte[checked(hashes.Count * sizeof(ulong))];
        var offset = 0;
        foreach (var hash in hashes)
        {
            BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(offset), hash);
            offset += sizeof(ulong);
        }
        return "!" + Convert.ToBase64String(bytes);
    }

    internal static HashSet<string> Parse(string text)
    {
        // Existing exporters and discovery inventories have space-separated hexadecimal fingerprints.
        if (!text.StartsWith("!", StringComparison.Ordinal))
            return new HashSet<string>(text.Split([' '], StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

        var files = new HashSet<string>(StringComparer.Ordinal);
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(text.Substring(1));
        }
        catch (FormatException)
        {
            return files;
        }
        if (bytes.Length % sizeof(ulong) != 0)
            return files;

        for (var offset = 0; offset < bytes.Length; offset += sizeof(ulong))
            files.Add(ContractSignature.HashText(BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(offset))));
        return files;
    }

    // A Compile item of the project, with the package's marker of either value: one the compiler and every generator
    // read. The marker's value says only whether the file is the project's own, where a diagnostic may be placed.
    internal static bool IsCompileItem(SyntaxTree tree, AnalyzerConfigOptionsProvider options) =>
        options.GetOptions(tree).TryGetValue(ProjectSource, out _);

    internal static bool IsInput(Compilation compilation, SyntaxTree tree, HashSet<string> inputs, AnalyzerConfigOptionsProvider options) =>
        IsCompileItem(tree, options) || inputs.Contains(FileId(compilation, tree));

    internal static string Read(INamedTypeSymbol exporter) =>
        exporter.GetMembers(Constant).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue as string ?? "";

    internal static Compilation Current(Compilation compilation, AnalyzerConfigOptionsProvider options, HashSet<string> inputs) =>
        compilation.RemoveSyntaxTrees(compilation.SyntaxTrees.Where(tree => !IsInput(compilation, tree, inputs, options)));
}

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AdamE.Oahu.Analyzers;

// Rebind fields with the base declarations that Oahu missed removed together. Two enclosing
// classes can independently supply the same inherited name, so removing either alone can hide the change.
internal sealed class GeneratedBases
{
    private sealed record Base(INamedTypeSymbol Type, List<SyntaxNode> Declarations);

    private readonly Compilation _compilation;
    private readonly CancellationToken _cancellationToken;
    private readonly List<Base> _bases = [];

    private GeneratedBases(Compilation compilation, CancellationToken cancellationToken) =>
        (_compilation, _cancellationToken) = (compilation, cancellationToken);

    internal bool IsEmpty => _bases.Count == 0;

    internal static GeneratedBases Read(Compilation compilation, string? names, ExporterSignature exporterSignature,
        HashSet<string> inputs, CancellationToken cancellationToken) =>
        Read(compilation, string.IsNullOrEmpty(names) ? [] : names!.Split(','), exporterSignature, inputs, cancellationToken);

    // The replacement may reach lookup scopes the exporter never saw. Include late bases on
    // input classes in those scopes when testing what the replacement can explain by itself.
    internal static GeneratedBases ReadAddedToInputs(Compilation compilation, ExporterSignature exporterSignature,
        HashSet<string> inputs, CancellationToken cancellationToken)
    {
        var names = new HashSet<string>(System.StringComparer.Ordinal);
        var lookup = new TypeLookup(compilation, cancellationToken);
        foreach (var tree in compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (exporterSignature.IsInput(tree, inputs))
                continue;

            foreach (var part in tree.GetRoot(cancellationToken)
                .DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax)
                .OfType<TypeDeclarationSyntax>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (part.BaseList is not null && lookup.Model(tree).GetDeclaredSymbol(part, cancellationToken) is
                    INamedTypeSymbol { TypeKind: TypeKind.Class, BaseType.SpecialType: not SpecialType.System_Object } type &&
                    type.DeclaringSyntaxReferences.Any(declaration => exporterSignature.IsInput(declaration.SyntaxTree, inputs)))
                    names.Add(ExporterGenerator.MetadataName(type));
            }
        }
        return Read(compilation, names, exporterSignature, inputs, cancellationToken);
    }

    private static GeneratedBases Read(Compilation compilation, IEnumerable<string> names, ExporterSignature exporterSignature,
        HashSet<string> inputs, CancellationToken cancellationToken)
    {
        var result = new GeneratedBases(compilation, cancellationToken);
        var lookup = new TypeLookup(compilation, cancellationToken);
        foreach (var name in names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (compilation.Assembly.GetTypeByMetadataName(name) is not { BaseType: { SpecialType: not SpecialType.System_Object } parent } derived)
                continue;

            var remove = new List<SyntaxNode>();
            foreach (var part in derived.DeclaringSyntaxReferences)
            {
                if (part.GetSyntax(cancellationToken) is not TypeDeclarationSyntax { BaseList: { Types.Count: > 0 } list } ||
                    !SymbolEqualityComparer.Default.Equals(parent, lookup.Model(part.SyntaxTree).GetTypeInfo(list.Types[0].Type, cancellationToken).Type))
                    continue;
                if (exporterSignature.IsInput(part.SyntaxTree, inputs))
                {
                    remove.Clear();
                    break;
                }
                remove.Add(list.Types.Count == 1 ? list : list.Types[0]);
            }

            if (remove.Count > 0)
                result._bases.Add(new Base(derived, remove));
        }
        return result;
    }

    internal Compilation WithoutAll() => Without(_bases);

    // Starting with the generator's binding, put back each base whose presence preserves it.
    // The remaining declarations identify the change without implicating unrelated generated bases.
    internal List<INamedTypeSymbol> ResponsibleFor(IParameterSymbol previousField)
    {
        var needed = new List<Base>(_bases);
        var holderName = ExporterGenerator.MetadataName(previousField.ContainingType);
        for (var i = needed.Count - 1; i >= 0 && needed.Count > 1; i--)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var candidate = needed[i];
            needed.RemoveAt(i);
            var comparison = Without(needed);
            if (comparison.Assembly.GetTypeByMetadataName(holderName) is { } holder &&
                ContractValues.Create(comparison) is { } values &&
                ExporterSignature.PreviousParameter(holder, previousField, values, _cancellationToken) is { } field &&
                ExporterSignature.SameBinding(field.Type, previousField.Type))
                continue;
            needed.Insert(i, candidate);
        }
        return needed.Select(each => each.Type).ToList();
    }

    private Compilation Without(IEnumerable<Base> bases)
    {
        var result = _compilation;
        foreach (var group in bases.SelectMany(each => each.Declarations).GroupBy(node => node.SyntaxTree))
        {
            var tree = group.Key;
            var root = tree.GetRoot(_cancellationToken).RemoveNodes(group, SyntaxRemoveOptions.KeepDirectives)!;
            result = result.ReplaceSyntaxTree(tree, tree.WithRootAndOptions(root, tree.Options));
        }
        return result;
    }
}

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace AdamE.Oahu.Analyzers;

internal static class WriterConversions
{
    // A reader-only type has no writer. For each written type, compare the actual writer parameter
    // before building any speculative compilation. Most exporters match here, even in a big project.
    internal static Dictionary<string, ITypeSymbol> Find(Compilation compilation, INamedTypeSymbol? codecs,
        ImmutableArray<ContractModelBuilder.TypeUse> types, CancellationToken cancellationToken)
    {
        var converted = new Dictionary<string, ITypeSymbol>(System.StringComparer.Ordinal);
        if (codecs is null)
            return converted;

        foreach (var (type, _) in types)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (WriterTarget(codecs, type.Name) is { } target && !SymbolEqualityComparer.Default.Equals(type, target) &&
                compilation.ClassifyConversion(type, target) is { IsImplicit: true, IsUserDefined: true, MethodSymbol: not null })
            {
                converted.Add(type.Name, target);
            }
        }
        return converted;
    }

    internal static ITypeSymbol? WriterTarget(INamedTypeSymbol? codecs, string name) =>
        codecs?.GetMembers(ValueCode.WriterName(name)).OfType<IMethodSymbol>().FirstOrDefault() is { Parameters.Length: 2 } method
            ? method.Parameters[1].Type : null;

    internal static ITypeSymbol Underlying(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0] : type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
}

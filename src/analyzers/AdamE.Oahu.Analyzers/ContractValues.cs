using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AdamE.Oahu.Analyzers;

internal sealed class ContractValues
{
    private readonly INamedTypeSymbol _attribute;
    private readonly INamedTypeSymbol _list;
    private readonly ImmutableHashSet<INamedTypeSymbol> _streams;

    private ContractValues(INamedTypeSymbol attribute, INamedTypeSymbol list, ImmutableHashSet<INamedTypeSymbol> streams)
    {
        _attribute = attribute;
        _list = list;
        _streams = streams;
    }

    internal static ContractValues? Create(Compilation compilation)
    {
        var core = compilation.AssemblyName == "AdamE.Oahu" ? compilation.Assembly :
            compilation.SourceModule.ReferencedAssemblySymbols.FirstOrDefault(assembly => assembly.Name == "AdamE.Oahu");
        if (core?.GetTypeByMetadataName("AdamE.Oahu.OahuContractAttribute") is not { } attribute ||
            core.GetTypeByMetadataName("AdamE.Oahu.OahuList`1") is not { } list)
        {
            return null;
        }

        var streams = ImmutableHashSet.CreateBuilder<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var name in new[] { "IOahuState", "IOahuEditable", "IOahuEvents", "IOahuKeyedList" })
        {
            if (core.GetTypeByMetadataName($"AdamE.Oahu.{name}`1") is { } stream)
            {
                streams.Add(stream);
            }
        }

        return new ContractValues(attribute, list, streams.ToImmutable());
    }

    internal bool IsContract(INamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Interface && type.GetAttributes().Any(attribute =>
            SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, _attribute));

    internal IEnumerable<INamedTypeSymbol> ReachableFrom(INamedTypeSymbol contract, CancellationToken cancellationToken)
    {
        var pending = new Stack<ITypeSymbol>();
        foreach (var member in contract.GetMembers())
        {
            if (member is IPropertySymbol { IsStatic: false, Type: INamedTypeSymbol stream } &&
                _streams.Contains(stream.OriginalDefinition))
            {
                pending.Push(stream.TypeArguments[0]);
            }
            else if (member is IMethodSymbol { IsStatic: false, MethodKind: MethodKind.Ordinary } method)
            {
                // Contract methods accept values, and return only void or Task.
                foreach (var parameter in method.Parameters)
                {
                    pending.Push(parameter.Type);
                }
            }
        }

        var visited = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pending.Pop() is not INamedTypeSymbol value || !visited.Add(value))
            {
                continue;
            }

            if (value.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ||
                SymbolEqualityComparer.Default.Equals(value.OriginalDefinition, _list))
            {
                pending.Push(value.TypeArguments[0]);
                continue;
            }

            if (value.IsGenericType || !IsRecord(value))
            {
                continue;
            }

            yield return value;
            foreach (var field in PositionalParameters(value, cancellationToken))
            {
                pending.Push(field.Type);
            }

            if (value.BaseType is { IsRecord: true } parent)
            {
                pending.Push(parent);
            }

            if (value.IsAbstract)
            {
                foreach (var nested in value.GetTypeMembers())
                {
                    if (SymbolEqualityComparer.Default.Equals(nested.BaseType, value))
                    {
                        pending.Push(nested);
                    }
                }
            }
        }
    }

    internal static ImmutableArray<IParameterSymbol> PositionalParameters(INamedTypeSymbol record, CancellationToken cancellationToken)
    {
        if (!record.DeclaringSyntaxReferences.IsEmpty)
        {
            foreach (var constructor in record.InstanceConstructors)
            {
                if (constructor.DeclaringSyntaxReferences.Any(reference =>
                    reference.GetSyntax(cancellationToken) is RecordDeclarationSyntax { ParameterList: not null }))
                {
                    return constructor.Parameters;
                }
            }
        }
        else
        {
            // The positional constructor is unmarked in metadata. Its synthesized Deconstruct
            // exposes precisely the positional parameters, including their original names.
            foreach (var method in record.GetMembers("Deconstruct").OfType<IMethodSymbol>())
            {
                if (!method.IsStatic && method.ReturnsVoid && method.Parameters.All(parameter => parameter.RefKind == RefKind.Out)
                    && IsCompilerGenerated(method))
                {
                    return method.Parameters;
                }
            }
        }

        return ImmutableArray<IParameterSymbol>.Empty;
    }

    private static bool IsRecord(INamedTypeSymbol type) =>
        type.IsRecord ||
        // Roslyn cannot mark an imported struct as a record. The C# compiler emits this
        // equality operator even for an empty record struct with no Deconstruct method.
        (type.TypeKind == TypeKind.Struct && type.DeclaringSyntaxReferences.IsEmpty &&
            type.GetMembers("op_Equality").Any(IsCompilerGenerated));

    internal static bool IsCompilerGenerated(ISymbol symbol) =>
        symbol.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.CompilerGeneratedAttribute");
}

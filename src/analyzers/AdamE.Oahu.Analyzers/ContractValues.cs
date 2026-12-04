using System.Collections.Concurrent;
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
    private readonly Compilation _compilation;
    private readonly ConcurrentDictionary<IAssemblySymbol, ILookup<INamedTypeSymbol, INamedTypeSymbol>> _derived =
        new(SymbolEqualityComparer.Default);

    private ContractValues(INamedTypeSymbol attribute, INamedTypeSymbol list, ImmutableHashSet<INamedTypeSymbol> streams,
        IAssemblySymbol core, Compilation compilation)
    {
        _attribute = attribute;
        _list = list;
        _streams = streams;
        _compilation = compilation;
        State = core.GetTypeByMetadataName("AdamE.Oahu.IOahuState`1");
        Editable = core.GetTypeByMetadataName("AdamE.Oahu.IOahuEditable`1");
        Events = core.GetTypeByMetadataName("AdamE.Oahu.IOahuEvents`1");
        KeyedList = core.GetTypeByMetadataName("AdamE.Oahu.IOahuKeyedList`1");
        Keyed = core.GetTypeByMetadataName("AdamE.Oahu.IOahuKeyed");
        Unit = core.GetTypeByMetadataName("AdamE.Oahu.OahuUnit");
        Color = core.GetTypeByMetadataName("AdamE.Oahu.OahuColor");
        var framework = Framework(compilation);
        Task = framework.GetTypeByMetadataName("System.Threading.Tasks.Task");
        CancellationToken = framework.GetTypeByMetadataName("System.Threading.CancellationToken");
        DateTimeOffset = framework.GetTypeByMetadataName("System.DateTimeOffset");
        TimeSpan = framework.GetTypeByMetadataName("System.TimeSpan");
    }

    // The framework's own types are looked up in the assembly that defines object. A compilation looks a name up in
    // its own assembly first, so a type the contract's assembly declares under a framework type's name would otherwise
    // be taken for the framework's in source, and not in a compiled assembly.
    private static IAssemblySymbol Framework(Compilation compilation) =>
        compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly;

    internal INamedTypeSymbol List => _list;

    internal INamedTypeSymbol? State { get; }

    internal INamedTypeSymbol? Editable { get; }

    internal INamedTypeSymbol? Events { get; }

    internal INamedTypeSymbol? KeyedList { get; }

    internal INamedTypeSymbol? Keyed { get; }

    internal INamedTypeSymbol? Unit { get; }

    internal INamedTypeSymbol? Color { get; }

    internal INamedTypeSymbol? Task { get; }

    internal INamedTypeSymbol? CancellationToken { get; }

    internal INamedTypeSymbol? DateTimeOffset { get; }

    internal INamedTypeSymbol? TimeSpan { get; }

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

        return new ContractValues(attribute, list, streams.ToImmutable(), core, compilation);
    }

    internal bool IsContract(INamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Interface && type.GetAttributes().Any(attribute =>
            SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, _attribute));

    internal IEnumerable<(INamedTypeSymbol Record, ISymbol Member)> ReachableFrom(
        IEnumerable<ISymbol> members, CancellationToken cancellationToken)
    {
        var pending = new Stack<(ITypeSymbol Value, ISymbol Member)>();
        foreach (var member in members)
        {
            if (member is IPropertySymbol { IsStatic: false, Type: INamedTypeSymbol stream } &&
                _streams.Contains(stream.OriginalDefinition))
            {
                pending.Push((stream.TypeArguments[0], member));
            }
            else if (member is IMethodSymbol { IsStatic: false, MethodKind: MethodKind.Ordinary } method)
            {
                // Contract methods accept values, and return only void or Task.
                foreach (var parameter in method.Parameters)
                {
                    pending.Push((parameter.Type, method));
                }
            }
        }

        var visited = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (pendingValue, member) = pending.Pop();
            if (pendingValue is not INamedTypeSymbol value || !visited.Add(value))
            {
                continue;
            }

            if (value.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ||
                SymbolEqualityComparer.Default.Equals(value.OriginalDefinition, _list))
            {
                pending.Push((value.TypeArguments[0], member));
                continue;
            }

            if (value.IsGenericType || !IsRecord(value))
            {
                continue;
            }

            yield return (value, member);
            foreach (var field in PositionalParameters(value, cancellationToken))
            {
                pending.Push((field.Type, member));
            }

            if (value.BaseType is { IsRecord: true } parent)
            {
                pending.Push((parent, member));
            }

            if (value.IsAbstract)
            {
                foreach (var nested in UnionCases(value))
                {
                    pending.Push((nested, member));
                }
            }
        }
    }

    // A record's fields. In source, the parameters of its primary constructor. In a compiled assembly, which does not
    // mark that constructor, the parameters of the Deconstruct the compiler wrote, which it marks as its own: a record
    // with no fields has none. A record whose fields cannot be read so has none here, and is refused, as Unreadable says.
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

            return ImmutableArray<IParameterSymbol>.Empty;
        }

        return Unreadable(record) is null && MarkedDeconstructs(record).FirstOrDefault() is { } written
            ? written.Parameters
            : ImmutableArray<IParameterSymbol>.Empty;
    }

    // Why the fields of a record of a compiled assembly cannot be read, or null when they can. In source they always can.
    internal static string? Unreadable(INamedTypeSymbol record)
    {
        if (!record.DeclaringSyntaxReferences.IsEmpty)
            return null;

        // Roslyn 4.2 is the first compiler to mark the members it writes for a record. Every record has an equality
        // operator, which only the compiler writes.
        if (EqualityOperator(record) is { } equality && !IsCompilerGenerated(equality))
        {
            var assembly = record.ContainingAssembly.Name;
            return $"The assembly {assembly} was compiled before Roslyn 4.2, the compiler of the .NET 6.0.300 SDK, which " +
                "does not mark the members it writes for a record. Generated code reads a record's fields from the " +
                $"Deconstruct the compiler marks as its own, so it cannot read the fields of {assembly}'s records: " +
                "recompile it with a later compiler.";
        }

        if (MarkedDeconstructs(record).Skip(1).Any())
        {
            return $"{record.ToDisplayString()} has more than one Deconstruct marked [CompilerGenerated], so its fields " +
                "cannot be read. Generated code reads a record's fields from the Deconstruct the compiler writes and " +
                "marks, and no other Deconstruct has that mark.";
        }

        return null;
    }

    // The Deconstruct methods of a record of a compiled assembly that are marked as the compiler's.
    private static IEnumerable<IMethodSymbol> MarkedDeconstructs(INamedTypeSymbol record) =>
        record.GetMembers("Deconstruct").OfType<IMethodSymbol>().Where(method => !method.IsStatic && IsCompilerGenerated(method));

    internal static IEnumerable<INamedTypeSymbol> UnionCases(INamedTypeSymbol record) =>
        record.GetTypeMembers().Where(nested => SymbolEqualityComparer.Default.Equals(nested.BaseType, record));

    internal static bool HasPositionalPropertyShape(IPropertySymbol property) =>
        !property.IsStatic && !property.IsIndexer && !property.IsVirtual && !property.IsRequired &&
        property.SetMethod?.IsInitOnly == (property.ContainingType.TypeKind != TypeKind.Struct || property.ContainingType.IsReadOnly) &&
        IsPublicGeneratedAccessor(property.GetMethod) && IsPublicGeneratedAccessor(property.SetMethod);

    private static bool IsPublicGeneratedAccessor(IMethodSymbol? accessor) =>
        // A positional parameter can mark its property obsolete. Marking an individual
        // accessor obsolete requires an accessor declaration, even on an auto-property.
        accessor is { DeclaredAccessibility: Accessibility.Public } && IsCompilerGenerated(accessor) &&
        !accessor.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute");

    private static IMethodSymbol? EqualityOperator(INamedTypeSymbol type) =>
        type.GetMembers("op_Equality").OfType<IMethodSymbol>().FirstOrDefault(method =>
            method.MethodKind == MethodKind.UserDefinedOperator && method.Parameters.Length == 2 &&
            method.ReturnType.SpecialType == SpecialType.System_Boolean &&
            method.Parameters.All(parameter => SymbolEqualityComparer.Default.Equals(parameter.Type, type)));

    // A record class, which Roslyn tells by the clone method the compiler writes for one, or a record struct. Roslyn
    // tells a record struct in source only: in a compiled assembly it is a struct with the equality operator the compiler
    // writes and marks for a record. A record struct compiled before Roslyn 4.2 has no mark, and is not told from an
    // ordinary struct.
    internal static bool IsRecord(INamedTypeSymbol type) =>
        type.IsRecord || type.TypeKind == TypeKind.Struct && type.DeclaringSyntaxReferences.IsEmpty &&
            EqualityOperator(type) is { } equality && IsCompilerGenerated(equality);

    // Whether generated code, which is in the contract's assembly, can name the symbol: an internal type of another
    // assembly is accessible when that assembly gives the contract's access with InternalsVisibleTo.
    internal bool IsAccessibleToGeneratedCode(ISymbol symbol) =>
        _compilation.IsSymbolAccessibleWithin(symbol, _compilation.Assembly);

    // The types that derive directly from the type, in its own assembly and in the contract's: an analyzer sees no other
    // assembly that might.
    internal IEnumerable<INamedTypeSymbol> DerivedTypes(INamedTypeSymbol type, CancellationToken cancellationToken) =>
        new[] { type.ContainingAssembly, _compilation.Assembly }.Distinct<IAssemblySymbol>(SymbolEqualityComparer.Default)
            .SelectMany(assembly => _derived.GetOrAdd(assembly, _ => ByBaseType(assembly, cancellationToken))[type]);

    private static ILookup<INamedTypeSymbol, INamedTypeSymbol> ByBaseType(IAssemblySymbol assembly, CancellationToken cancellationToken) =>
        Types(assembly.GlobalNamespace, cancellationToken).Where(type => type.BaseType is not null)
            .ToLookup<INamedTypeSymbol, INamedTypeSymbol>(type => type.BaseType!.OriginalDefinition, SymbolEqualityComparer.Default);

    // Every type in the namespace and the namespaces in it, nested types included.
    private static IEnumerable<INamedTypeSymbol> Types(INamespaceOrTypeSymbol container, CancellationToken cancellationToken)
    {
        foreach (var member in container.GetMembers())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (member is INamespaceSymbol @namespace)
            {
                foreach (var type in Types(@namespace, cancellationToken))
                    yield return type;
            }
            else if (member is INamedTypeSymbol named)
            {
                yield return named;
                foreach (var type in Types(named, cancellationToken))
                    yield return type;
            }
        }
    }

    private static bool IsCompilerGenerated(ISymbol symbol) =>
        symbol.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.CompilerGeneratedAttribute");
}

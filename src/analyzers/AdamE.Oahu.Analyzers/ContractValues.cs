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
    // be taken for the framework's.
    private static IAssemblySymbol Framework(Compilation compilation) =>
        compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly;

    internal INamedTypeSymbol List => _list;

    /// <summary>
    /// Whether the compilation being read declares a type. A type of a referenced project has syntax too, in that
    /// project's compilation, so this asks for the assembly and not for syntax. The compilation being read is the one
    /// these values were made from: a type of the same source in a later compilation is not declared by it.
    /// </summary>
    internal bool Declares(INamedTypeSymbol type) =>
        SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, _compilation.Assembly);

    /// <summary>
    /// The contracts the compilation being read declares, nested ones included. A contract of a referenced assembly or
    /// project is not one of them: it is read in its own compilation.
    /// </summary>
    internal IEnumerable<INamedTypeSymbol> Contracts(CancellationToken cancellationToken) =>
        _compilation.GetSymbolsWithName(static _ => true, SymbolFilter.Type, cancellationToken)
            .OfType<INamedTypeSymbol>().Where(IsContract);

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

    /// <summary>
    /// Whether a compiled assembly marks the symbol as written by the compiler, with [CompilerGenerated]. A symbol read
    /// from an assembly has the mark. A referenced project's symbol does not have it yet, so it is asked what the
    /// compiler will mark: what it declares itself, and an accessor with no body of a property that has storage.
    /// </summary>
    internal bool Marks(ISymbol? symbol, CancellationToken cancellationToken) =>
        symbol is not null && (symbol.IsImplicitlyDeclared || IsCompilerGenerated(symbol) || IsAutoAccessor(symbol, cancellationToken));

    // The symbol does not say that an accessor has no body, so its syntax is asked. A partial property's accessors are
    // written in its implementation.
    private static bool IsAutoAccessor(ISymbol symbol, CancellationToken cancellationToken)
    {
        if (symbol is not IMethodSymbol { AssociatedSymbol: IPropertySymbol { IsAbstract: false, IsExtern: false } property } accessor)
            return false;

        if (property.PartialImplementationPart is { } implementation)
            accessor = (accessor.MethodKind == MethodKind.PropertyGet ? implementation.GetMethod : implementation.SetMethod) ?? accessor;
        return accessor.DeclaringSyntaxReferences.Any(reference =>
            reference.GetSyntax(cancellationToken) is AccessorDeclarationSyntax { Body: null, ExpressionBody: null });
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

            if (value.IsGenericType || !IsRecord(value, cancellationToken))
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
            // Older compilers leave both the record equality operator and Deconstruct unmarked.
            // Match the constructor even for marked methods: a source generator can add
            // another marked Deconstruct overload with unrelated outputs.
            bool acceptsUnmarked = EqualityOperator(record) is { } equality && !IsCompilerGenerated(equality);
            var methods = DeconstructsWithMatchingConstructors(record)
                .Where(method => acceptsUnmarked || IsCompilerGenerated(method)).ToArray();

            // A fieldless case cannot repeat any base fields. This also rules out
            // a lone convenience overload on a union with no positional fields.
            var cases = record.IsAbstract && methods.Length > 0 ? UnionCases(record).ToArray() : [];
            if (cases.Any(IsFieldlessCase))
                return ImmutableArray<IParameterSymbol>.Empty;

            if (methods.Length == 1)
                return methods[0].Parameters;

            // Convenience overloads can reorder positional fields or repeat a subset.
            // Select a signature that covers the fields of every property-backed match.
            var positional = methods.Where(method => method.Parameters.All(parameter => HasPositionalAccessors(record, parameter)))
                .ToArray();
            if (cases.Length > 0 && positional.Length > 1)
            {
                // Each union case repeats the base positional fields. A legacy overload
                // can include a declared auto-property that a case does not repeat.
                var caseFields = cases.Select(type => PositionalParameters(type, cancellationToken))
                    .Where(fields => !fields.IsEmpty).ToArray();
                var supported = positional.Where(method => caseFields.All(fields => CoversFields(fields, method.Parameters)))
                    .ToArray();
                if (supported.Length > 0)
                    positional = supported;
            }

            var full = positional.FirstOrDefault(candidate => positional.All(other =>
                CoversFields(candidate.Parameters, other.Parameters)));
            if (full is not null)
                return full.Parameters;
        }

        return ImmutableArray<IParameterSymbol>.Empty;
    }

    internal static IEnumerable<INamedTypeSymbol> UnionCases(INamedTypeSymbol record) =>
        record.GetTypeMembers().Where(nested => SymbolEqualityComparer.Default.Equals(nested.BaseType, record));

    private static bool IsFieldlessCase(INamedTypeSymbol type) =>
        type.InstanceConstructors.Any(ctor => ctor.Parameters.IsEmpty) &&
        !DeconstructsWithMatchingConstructors(type).Any();

    private static IEnumerable<IMethodSymbol> DeconstructsWithMatchingConstructors(INamedTypeSymbol type) =>
        type.GetMembers("Deconstruct").OfType<IMethodSymbol>().Where(method =>
            method.DeclaredAccessibility == Accessibility.Public && !method.IsStatic && !method.IsGenericMethod &&
            method.ReturnsVoid && !method.Parameters.IsEmpty && method.Parameters.All(parameter => parameter.RefKind == RefKind.Out) &&
            type.InstanceConstructors.Any(ctor => MatchesConstructor(ctor, method)));

    private static bool HasPositionalAccessors(INamedTypeSymbol record, IParameterSymbol parameter)
    {
        for (INamedTypeSymbol? type = record; type is not null; type = type.BaseType)
        {
            if (type.GetMembers(parameter.Name).OfType<IPropertySymbol>().Any(property =>
                HasPositionalPropertyShape(property) &&
                SymbolEqualityComparer.IncludeNullability.Equals(property.Type, parameter.Type)))
                return true;
        }
        return false;
    }

    internal static bool HasPositionalPropertyShape(IPropertySymbol property) =>
        !property.IsStatic && !property.IsIndexer && !property.IsVirtual && !property.IsRequired &&
        property.SetMethod?.IsInitOnly == (property.ContainingType.TypeKind != TypeKind.Struct || property.ContainingType.IsReadOnly) &&
        IsPublicGeneratedAccessor(property.GetMethod) && IsPublicGeneratedAccessor(property.SetMethod);

    private static bool IsPublicGeneratedAccessor(IMethodSymbol? accessor) =>
        // A positional parameter can mark its property obsolete. Marking an individual
        // accessor obsolete requires an accessor declaration, even on an auto-property.
        accessor is { DeclaredAccessibility: Accessibility.Public } && IsCompilerGenerated(accessor) &&
        !accessor.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute");

    private static bool CoversFields(ImmutableArray<IParameterSymbol> fields, ImmutableArray<IParameterSymbol> other) =>
        fields.Length >= other.Length && other.All(parameter => fields.Any(field => HasSameNameAndType(parameter, field)));

    private static bool HasSameNameAndType(IParameterSymbol left, IParameterSymbol right) =>
        left.Name == right.Name && SymbolEqualityComparer.IncludeNullability.Equals(left.Type, right.Type);

    private static bool MatchesConstructor(IMethodSymbol constructor, IMethodSymbol deconstruct)
    {
        if (constructor.Parameters.Length != deconstruct.Parameters.Length)
            return false;

        for (int i = 0; i < constructor.Parameters.Length; i++)
        {
            var input = constructor.Parameters[i];
            var output = deconstruct.Parameters[i];
            if (input.RefKind is not (RefKind.None or RefKind.In or RefKind.RefReadOnlyParameter) || !HasSameNameAndType(input, output))
                return false;
        }

        return true;
    }

    private static IMethodSymbol? EqualityOperator(INamedTypeSymbol type) =>
        type.GetMembers("op_Equality").OfType<IMethodSymbol>().FirstOrDefault(method =>
            method.MethodKind == MethodKind.UserDefinedOperator && method.Parameters.Length == 2 &&
            method.ReturnType.SpecialType == SpecialType.System_Boolean &&
            method.Parameters.All(parameter => SymbolEqualityComparer.Default.Equals(parameter.Type, type)));

    // A record class, which Roslyn tells by the clone method the compiler writes for one, or a record struct. Roslyn
    // tells a record struct in source only: in a compiled assembly it is a struct with the equality operator the compiler
    // writes and marks for a record. A record struct compiled before Roslyn 4.2 has no mark, and is not told from an
    // ordinary struct.
    internal bool IsRecord(INamedTypeSymbol type, CancellationToken cancellationToken) =>
        type.IsRecord || type.TypeKind == TypeKind.Struct && !Declares(type) &&
            EqualityOperator(type) is { } equality && Marks(equality, cancellationToken);

    private static bool IsCompilerGenerated(ISymbol symbol) =>
        symbol.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.CompilerGeneratedAttribute");
}

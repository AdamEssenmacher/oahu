using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AdamE.Oahu.Analyzers;

internal sealed class ContractValues
{
    private readonly INamedTypeSymbol _attribute;
    private readonly INamedTypeSymbol _list;
    private readonly Compilation _compilation;
    private readonly ConcurrentDictionary<IAssemblySymbol, ILookup<INamedTypeSymbol, INamedTypeSymbol>> _derived =
        new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<INamedTypeSymbol, string?>[] _names =
        [new(SymbolEqualityComparer.Default), new(SymbolEqualityComparer.Default)];
    private readonly object _gate = new();
    private NameProbe? _probe;
    private CSharpCompilation? _calls;

    private ContractValues(INamedTypeSymbol attribute, INamedTypeSymbol list, IAssemblySymbol core, Compilation compilation)
    {
        _attribute = attribute;
        _list = list;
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
    /// Whether the compilation being read declares a symbol, and so whether its compiler checks it and reports what is
    /// wrong in it. A symbol of a referenced project has syntax too, in that project's compilation, and a file linked
    /// into both projects is in both compilations' syntax trees, so this asks for the assembly and not for syntax. The
    /// compilation being read is the one these values were made from: a symbol of the same source in a later
    /// compilation is not declared by it.
    /// </summary>
    /// <param name="symbol">A type, or a member or parameter of one.</param>
    /// <returns>Whether the symbol is the compilation's own.</returns>
    internal bool Declares(ISymbol symbol) =>
        SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, _compilation.Assembly);

    /// <summary>
    /// Whether the compiler checks a symbol's declaration in the compilation being read: whether it is in the
    /// compilation's source module. A module linked into the compilation's assembly declares symbols of that assembly
    /// too, but it was compiled on its own, so the compiler reports nothing of what is wrong in them here.
    /// </summary>
    /// <param name="symbol">A type, or a member or parameter of one.</param>
    /// <returns>Whether the symbol is in the compilation's source.</returns>
    internal bool Compiles(ISymbol symbol) =>
        SymbolEqualityComparer.Default.Equals(symbol.ContainingModule, _compilation.SourceModule);

    // The field, constructor parameter, base or interface as its declaring project bound it, before Roslyn substituted
    // the consumer's references. A linked module or an emitted assembly has no source binding in this compilation.
    internal ITypeSymbol? TypeInDeclaringProject(ISymbol writer, ITypeSymbol read, int? interfaceIndex, CancellationToken cancellationToken)
    {
        var owner = writer as INamedTypeSymbol ?? writer.ContainingType;
        if (owner is null || owner.DeclaringSyntaxReferences.IsEmpty ||
            _compilation.GetMetadataReference(owner.ContainingAssembly) is not CompilationReference reference)
            return null;

        if (SymbolEqualityComparer.Default.Equals(owner.ContainingAssembly, reference.Compilation.Assembly))
            return writer is IParameterSymbol field ? field.Type : read;

        if (writer is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } } input)
        {
            if (input.DeclaringSyntaxReferences.FirstOrDefault() is not { } declaration)
                return null;
            var model = reference.Compilation.GetSemanticModel(declaration.SyntaxTree);
            return (model.GetDeclaredSymbol(declaration.GetSyntax(cancellationToken), cancellationToken) as IParameterSymbol)?.Type;
        }

        var original = reference.Compilation.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(owner));
        if (original is null)
            return null;
        if (writer is IParameterSymbol parameter)
            return MarkedDeconstructs(original, cancellationToken).FirstOrDefault()?.Parameters.ElementAtOrDefault(parameter.Ordinal)?.Type;
        return interfaceIndex is { } index ? original.Interfaces.ElementAtOrDefault(index) : original.BaseType;
    }

    /// <summary>
    /// The contracts the compilation being read declares, nested ones included. A contract of a referenced assembly or
    /// project is not one of them: it is read in its own compilation. Each type's attributes are bound to tell, so a
    /// cancellation is honoured between types.
    /// </summary>
    internal IEnumerable<INamedTypeSymbol> Contracts(CancellationToken cancellationToken) =>
        _compilation.GetSymbolsWithName(static _ => true, SymbolFilter.Type, cancellationToken)
            .OfType<INamedTypeSymbol>().Where(type =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return IsContract(type);
            });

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

        return new ContractValues(attribute, list, core, compilation);
    }

    /// <summary>
    /// The members of a type as the compilation being read is given them by a build. A type it declares has all of its
    /// own. Any other is read as its reference assembly shows it, which is what a build hands the compiler for a
    /// referenced project: an editor hands it the project itself, with every member and its syntax, and the two must
    /// find the same rules broken, since the build decides whether a contract has an exporter.
    /// </summary>
    internal IEnumerable<ISymbol> Members(INamedTypeSymbol type) =>
        Declares(type) ? type.GetMembers() : type.GetMembers().Where(Shows);

    /// <summary>The property's get accessor, if the compilation being read is shown it, as <see cref="Members"/> says.</summary>
    internal IMethodSymbol? Getter(IPropertySymbol property) => Shown(property.GetMethod);

    /// <summary>The property's set or init accessor, if the compilation being read is shown it.</summary>
    internal IMethodSymbol? Setter(IPropertySymbol property) => Shown(property.SetMethod);

    private IMethodSymbol? Shown(IMethodSymbol? accessor) =>
        accessor is not null && (Declares(accessor.ContainingType) || Shows(accessor)) ? accessor : null;

    /// <summary>
    /// Whether a compiled assembly shows the compilation being read a member of a type it does not declare. It shows
    /// what the compilation's code could use: what is public or protected, and what is internal where the member's
    /// assembly names the compilation's a friend. It also shows two things that are private: the instance fields of a
    /// struct, and the members that implement an interface's explicitly.
    /// </summary>
    internal bool Shows(ISymbol member) =>
        member is IFieldSymbol { IsStatic: false, ContainingType.TypeKind: TypeKind.Struct }
            or IPropertySymbol { ExplicitInterfaceImplementations.IsEmpty: false }
            or IEventSymbol { ExplicitInterfaceImplementations.IsEmpty: false }
            or IMethodSymbol { ExplicitInterfaceImplementations.IsEmpty: false } ||
        member.DeclaredAccessibility switch
        {
            Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
            Accessibility.Internal or Accessibility.ProtectedAndInternal => member.ContainingAssembly.GivesAccessTo(_compilation.Assembly),
            _ => false,
        };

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

    /// <summary>
    /// The type as generated C# names it: global:: or an extern alias written with @, then its namespaces, containing
    /// types and name, keywords escaped. The qualifier is the first under which the name binds to this type, as the
    /// compiler binds it in the generated file, in a namespace or at file scope for a contract in the global namespace:
    /// global::, then each other alias of the references in ordinal order, then @global:: last, an alias of the
    /// references that list global among their aliases. Null when none does, as when two assemblies that one qualifier
    /// reaches declare the type's full name. The compilation is copied once for every name, the first time one is asked;
    /// a copy that is cancelled is made again the next time.
    /// </summary>
    internal string? QualifiedName(INamedTypeSymbol type, bool atFileScope, CancellationToken cancellationToken) =>
        _names[atFileScope ? 1 : 0].GetOrAdd(type, each => Probe(cancellationToken).Name(each, atFileScope));

    // Built once for the compilation, at the first name asked. A cancelled build leaves nothing, so a later name builds
    // it again.
    private NameProbe Probe(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return _probe ??= new NameProbe(_compilation, Contracts(cancellationToken));
        }
    }

    // The errors the compiler gives calls of generated code to referenced declarations, in a file of its own: bound with
    // the compilation's references, options, language version and name, which is all such a call reads. A name the
    // project's own source declares is not among them, so the file names only referenced types, as global:: or an
    // extern alias names them. Built once for the compilation, at the first call asked.
    internal ImmutableArray<Diagnostic> CallErrors(string source, CancellationToken cancellationToken)
    {
        CSharpCompilation calls;
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            calls = _calls ??= CSharpCompilation.Create(
                _compilation.AssemblyName, [], _compilation.References, (CSharpCompilationOptions)_compilation.Options);
        }

        var options = _compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions ?? CSharpParseOptions.Default;
        var file = CSharpSyntaxTree.ParseText(source, options, cancellationToken: cancellationToken);
        return [.. calls.AddSyntaxTrees(file).GetSemanticModel(file).GetDiagnostics(cancellationToken: cancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)];
    }

    // Whether a referenced declaration comes from a project the compilation references as a project, as an editor gives
    // one, whose own declarations do not compile: those errors are the project's own to fix.
    internal bool InProjectThatDoesNotCompile(ISymbol symbol, CancellationToken cancellationToken) =>
        symbol.ContainingAssembly is { } assembly && _compilation.GetMetadataReference(assembly) is CompilationReference reference &&
        reference.Compilation.GetDeclarationDiagnostics(cancellationToken).Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

    // The compilation with the files the generated ones add to it: two that declare every extern alias of its
    // references, one at file scope and one in a namespace, as a generated file does, and one that declares every
    // exporter. A name is bound in them as it would be in the generated file.
    private sealed class NameProbe
    {
        private static readonly SymbolDisplayFormat Unqualified =
            SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

        private readonly Dictionary<IAssemblySymbol, IAssemblySymbol> _assemblies = new(SymbolEqualityComparer.Default);
        private readonly Compilation _copy;
        private readonly ImmutableArray<string> _aliases;
        private readonly (SemanticModel Model, int Position)[] _scopes;

        internal NameProbe(Compilation compilation, IEnumerable<INamedTypeSymbol> contracts)
        {
            // Each alias is written verbatim, with @, so that no keyword, contextual or not, changes how C# reads it,
            // and declared once: one declared twice binds nothing. An alias C# reads as another, as it drops a soft
            // hyphen, or not as an identifier at all, is one no declaration reaches, and would break the declarations
            // after it. @global is an alias of the references that list global alone, where global:: reaches every
            // reference without an alias as well: it is tried last, after global:: and the other aliases.
            var aliases = compilation.References.SelectMany(reference => reference.Properties.Aliases)
                .Where(alias => SyntaxFactory.ParseToken("@" + alias) is var token &&
                    token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == alias)
                .Distinct(StringComparer.Ordinal).OrderBy(alias => alias, StringComparer.Ordinal).ToArray();
            _aliases = [.. aliases.Where(alias => alias != "global").Concat(aliases.Where(alias => alias == "global"))
                .Select(alias => "@" + alias)];
            var declared = string.Concat(_aliases.Select(alias => $"extern alias {alias};\n"));

            // The probe's class and namespace have a name that no namespace or type of the compilation has: one of the
            // project's would merge with them and change what a name binds to. The two share the name, which the
            // compiler reports in the probe's files alone.
            var probe = Enumerable.Range(0, int.MaxValue).Select(count => "OahuProbe" + count)
                .First(name => !compilation.GlobalNamespace.GetMembers(name).Any());

            // An exporter's class hides a type or namespace of its full name, and so a type in it, in the generated
            // files, and a class here hides it as well. Every contract has its exporter here, one with a problem too:
            // whether a contract has one depends on the names read here, and this way the analyzer and the generator
            // read them alike. Where the project already declares the full name, there is none here: the analyzer's
            // compilation has the generated exporter, and the name binds to it as to a class here; and a type or
            // namespace of the project's own is the compiler's error in the generated file, which a class here, of
            // another kind than a struct, a record or a namespace, would turn into two symbols of one name.
            var exporters = string.Concat(contracts.Where(contract => !Declared(contract)).Select(contract =>
                ContractModelBuilder.Namespace(contract) is { Length: > 0 } space
                    ? $"namespace {space} {{ class {Exporter(contract)} {{ }} }}\n"
                    : $"class {Exporter(contract)} {{ }}\n"));

            var options = compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions ?? CSharpParseOptions.Default;
            SyntaxTree[] trees =
            [
                CSharpSyntaxTree.ParseText(declared + $"class {probe} {{ }}", options),
                CSharpSyntaxTree.ParseText($"namespace {probe} {{\n" + declared + "}", options),
            ];
            _copy = compilation.AddSyntaxTrees([.. trees, CSharpSyntaxTree.ParseText(exporters, options)]);
            _scopes = [.. trees.Select(tree => (_copy.GetSemanticModel(tree), tree.ToString().LastIndexOf('}') - 1))];

            // Each assembly of the compilation, and the copy's of the same reference. The copy's assemblies are the
            // compilation's, but for the compilation's own and any that references it, which the compiler binds anew.
            _assemblies[compilation.Assembly] = _copy.Assembly;
            foreach (var reference in compilation.References)
            {
                if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly &&
                    _copy.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol copied)
                {
                    _assemblies[assembly] = copied;
                }
            }
        }

        internal string? Name(INamedTypeSymbol type, bool atFileScope)
        {
            var name = type.ToDisplayString(Unqualified);
            var (model, position) = _scopes[atFileScope ? 0 : 1];

            // The type as the copy has it: of the copy's assembly for the same reference, by its full name there.
            var expected = _assemblies.TryGetValue(type.ContainingAssembly, out var assembly) ? Find(assembly, type) : null;
            foreach (var qualifier in _aliases.Insert(0, "global"))
            {
                var candidate = qualifier + "::" + name;
                var info = model.GetSpeculativeSymbolInfo(position, SyntaxFactory.ParseTypeName(candidate),
                    SpeculativeBindingOption.BindAsTypeOrNamespace);

                // A type the probe cannot access is named all the same, and the rules of access report it. Two such
                // types the name reaches are as ambiguous as two it can access.
                var bound = info.Symbol ??
                    (info.CandidateReason == CandidateReason.Inaccessible && info.CandidateSymbols.Length == 1 ? info.CandidateSymbols[0] : null);

                // A generic contract, which a rule of its own reports, binds as constructed from its definition.
                if (expected is not null && SymbolEqualityComparer.Default.Equals(bound?.OriginalDefinition, expected))
                    return candidate;
            }

            return null;
        }

        private static string Exporter(INamedTypeSymbol contract) =>
            NoExporter.Exporter(ContractModelBuilder.NativeName(contract.Name));

        // Whether the project declares a namespace, or a type the generated file would see, with the full name of the
        // contract's exporter. A contract's namespace is its assembly's, and holds the project's own members alone. A
        // generic type's name has its arity, and a file-local type is seen in its own file alone.
        private static bool Declared(INamedTypeSymbol contract) =>
            contract.ContainingNamespace.GetMembers(Exporter(contract))
                .Any(member => member is INamespaceSymbol or INamedTypeSymbol { Arity: 0, IsFileLocal: false });

        // The assembly's type of the given one's namespaces, containing types and metadata name, which one assembly
        // declares once at most. The metadata name carries the arity, and a file-local type's is its own, though its
        // name in source may be another type's.
        private static INamedTypeSymbol? Find(IAssemblySymbol assembly, INamedTypeSymbol type) =>
            (type.ContainingType is { } outer ? Find(assembly, outer) : (INamespaceOrTypeSymbol?)Find(assembly, type.ContainingNamespace))
            ?.GetTypeMembers(type.Name).FirstOrDefault(member => member.MetadataName == type.MetadataName);

        private static INamespaceSymbol? Find(IAssemblySymbol assembly, INamespaceSymbol space) => space.IsGlobalNamespace
            ? assembly.GlobalNamespace
            : Find(assembly, space.ContainingNamespace)?.GetNamespaceMembers().FirstOrDefault(member => member.Name == space.Name);
    }

    // A record's fields. Of a record the compilation declares, the parameters of its primary constructor. Of any other,
    // read as a compiled assembly shows it, which does not mark that constructor, the parameters of the Deconstruct the
    // compiler wrote, which it marks as its own: a record with no fields has none. A record whose fields cannot be read
    // so has none here, and is refused, as Unreadable says.
    internal ImmutableArray<IParameterSymbol> PositionalParameters(INamedTypeSymbol record, CancellationToken cancellationToken)
    {
        if (Declares(record))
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

        return Unreadable(record, cancellationToken) is null && MarkedDeconstructs(record, cancellationToken).FirstOrDefault() is { } written
            ? written.Parameters
            : ImmutableArray<IParameterSymbol>.Empty;
    }

    // Why the fields of a record the compilation does not declare cannot be read, or null when they can. Those of a
    // record it declares always can.
    internal string? Unreadable(INamedTypeSymbol record, CancellationToken cancellationToken)
    {
        if (Declares(record))
            return null;

        // Roslyn 4.2 is the first compiler to mark the members it writes for a record. Every record has an equality
        // operator, which only the compiler writes.
        if (EqualityOperator(record) is { } equality && !Marks(equality, cancellationToken))
        {
            var assembly = record.ContainingAssembly.Name;
            return $"The assembly {assembly} was compiled before Roslyn 4.2, the compiler of the .NET 6.0.300 SDK, which " +
                "does not mark the members it writes for a record. Generated code reads a record's fields from the " +
                $"Deconstruct the compiler marks as its own, so it cannot read the fields of {assembly}'s records: " +
                "recompile it with a later compiler.";
        }

        if (MarkedDeconstructs(record, cancellationToken).Skip(1).Any())
        {
            return $"{record.ToDisplayString()} has more than one Deconstruct marked [CompilerGenerated], so its fields " +
                "cannot be read. Generated code reads a record's fields from the Deconstruct the compiler writes and " +
                "marks, and no other Deconstruct has that mark.";
        }

        // The mark is an attribute, which any method can carry. The Deconstruct the compiler writes is public, returns
        // nothing and gives each positional parameter out, and each of those is a member of that name and type that the
        // record has or inherits. A marked one that is not so tells no fields that generated code could read.
        if (MarkedDeconstructs(record, cancellationToken).FirstOrDefault() is { } written)
        {
            if (written is not { DeclaredAccessibility: Accessibility.Public, ReturnsVoid: true, IsGenericMethod: false } ||
                written.Parameters.Any(parameter => parameter.RefKind != RefKind.Out))
            {
                return $"{record.ToDisplayString()} has a Deconstruct marked [CompilerGenerated] that is not the one the " +
                    "compiler writes for a record: that one is public, returns nothing, and gives each field as an out " +
                    "parameter. Generated code reads a record's fields from the Deconstruct the compiler writes and marks, " +
                    "and no other Deconstruct has that mark.";
            }

            if (written.Parameters.FirstOrDefault(parameter => !Reads(record, parameter)) is { } unread)
            {
                return $"{record.ToDisplayString()} has a Deconstruct marked [CompilerGenerated] that gives {unread.Name}, " +
                    $"and no member {unread.Name} of that type that generated code can read. Generated code reads a " +
                    "record's fields from the Deconstruct the compiler writes and marks, and each field by its name: no " +
                    "other Deconstruct has that mark.";
            }
        }

        return null;
    }

    // Whether generated code can read the field a Deconstruct gives, as a member of the record: the nearest instance
    // member of the field's name that the record has or inherits is a property or a field of the field's type that the
    // contract's assembly can read. A record the contract's assembly cannot name is refused as that, and nothing of it
    // is accessible, so its members are not asked.
    private bool Reads(INamedTypeSymbol record, IParameterSymbol field)
    {
        var named = _compilation.IsSymbolAccessibleWithin(record, _compilation.Assembly);
        for (var type = record; type is not null; type = type.BaseType)
        {
            if (Members(type).FirstOrDefault(member => member.Name == field.Name && !member.IsStatic) is { } member)
            {
                return member switch
                {
                    IPropertySymbol property => Same(property.Type) && Getter(property) is { } getter && Accessible(getter),
                    IFieldSymbol stored => Same(stored.Type) && Accessible(stored),
                    _ => false,
                };
            }
        }

        return false;

        // A type with a part that cannot be found is not always one symbol: Roslyn may bind it once for each member of a
        // record that it binds at once on different threads, and those are not equal. So such a type is compared as it
        // is written; the rules that read it report the part that cannot be found.
        bool Same(ITypeSymbol type) => SymbolEqualityComparer.Default.Equals(type, field.Type) ||
            Model.ContractModelBuilder.UnfoundIn(field.Type).Any() && type.ToDisplayString() == field.Type.ToDisplayString();

        bool Accessible(ISymbol member) => !named || _compilation.IsSymbolAccessibleWithin(member, _compilation.Assembly);
    }

    // The Deconstruct methods of a record the compilation does not declare that are marked as the compiler's.
    private IEnumerable<IMethodSymbol> MarkedDeconstructs(INamedTypeSymbol record, CancellationToken cancellationToken) =>
        record.GetMembers("Deconstruct").OfType<IMethodSymbol>()
            .Where(method => !method.IsStatic && Shows(method) && Marks(method, cancellationToken));

    // A union's cases: its nested records that derive from it.
    internal static IEnumerable<INamedTypeSymbol> UnionCases(INamedTypeSymbol record) =>
        record.GetTypeMembers().Where(nested => nested.IsRecord && SymbolEqualityComparer.Default.Equals(nested.BaseType, record));

    // The types declared directly inside a union that derive from it and are no record, so no case: what their author
    // meant for cases. C# refuses each, CS8865, where it is declared.
    internal static IEnumerable<INamedTypeSymbol> MeantCases(INamedTypeSymbol record) =>
        record.GetTypeMembers().Where(nested => !nested.IsRecord && SymbolEqualityComparer.Default.Equals(nested.BaseType, record));

    // A valid case has one declaration, with its non-generic union base first. A qualifier can have type
    // arguments when an inherited nested type is named through a derived type. Ignore trivia between tokens.
    internal CaseBase? ReadCaseBase(string unionName, INamedTypeSymbol nested, CancellationToken cancellationToken)
    {
        var references = nested.DeclaringSyntaxReferences;
        if (references.Length != 1 || references[0].GetSyntax(cancellationToken) is not RecordDeclarationSyntax declaration ||
            declaration.BaseList?.Types.FirstOrDefault()?.Type is not NameSyntax { Arity: 0 } name)
        {
            return null;
        }

        var entry = unionName + "." + nested.Name + " " + TokenText(name);
        // Only the first identifier of a qualified type name can be a using alias. Look in the import
        // scopes even when a type currently hides that alias. A generated declaration can change the binding.
        var alias = name.GetFirstToken().Parent is IdentifierNameSyntax first
            ? _compilation.GetSemanticModel(name.SyntaxTree).GetImportScopes(name.SpanStart, cancellationToken)
                .SelectMany(scope => scope.Aliases).FirstOrDefault(each => each.Name == first.Identifier.ValueText)
                ?.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) as UsingDirectiveSyntax
            : null;
        return new CaseBase(entry, alias);
    }

    private static string TokenText(SyntaxNode syntax) => string.Concat(syntax.DescendantTokens().Select(token => token.Text));

    internal sealed record CaseBase(string Declaration, UsingDirectiveSyntax? Alias)
    {
        // Compare the written target. Its binding can legitimately change when another generator adds a type.
        internal string Entry => Alias is null ? Declaration : Declaration + "=" + TokenText(Alias.NamespaceOrType);
    }

    // Whether a property of a record the compilation does not declare has the shape of the one the compiler generates
    // from a positional parameter: public accessors the compiler wrote, the setter init-only unless the record is a
    // struct that is not readonly, and nothing a parameter cannot give its property.
    internal bool HasPositionalPropertyShape(IPropertySymbol property, CancellationToken cancellationToken) =>
        !property.IsStatic && !property.IsIndexer && !property.IsVirtual && !property.IsRequired &&
        Setter(property)?.IsInitOnly == (property.ContainingType.TypeKind != TypeKind.Struct || property.ContainingType.IsReadOnly) &&
        IsPublicGeneratedAccessor(Getter(property), cancellationToken) && IsPublicGeneratedAccessor(Setter(property), cancellationToken);

    private bool IsPublicGeneratedAccessor(IMethodSymbol? accessor, CancellationToken cancellationToken) =>
        // A positional parameter can mark its property obsolete. Marking an individual
        // accessor obsolete requires an accessor declaration, even on an auto-property.
        accessor is { DeclaredAccessibility: Accessibility.Public } && Marks(accessor, cancellationToken) &&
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
    internal bool IsRecord(INamedTypeSymbol type, CancellationToken cancellationToken) =>
        type.IsRecord || type.TypeKind == TypeKind.Struct && !Declares(type) &&
            EqualityOperator(type) is { } equality && Marks(equality, cancellationToken);

    // The priority a method's [OverloadResolutionPriority] gives it, or 0 without one. Of the methods that could take a
    // call, the compiler looks only at those of the highest priority.
    internal static int Priority(IMethodSymbol method)
    {
        var attribute = method.GetAttributes().FirstOrDefault(candidate =>
            candidate.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.OverloadResolutionPriorityAttribute" &&
            candidate.AttributeConstructor is { Parameters.Length: 1 } constructor &&
            constructor.Parameters[0] is { Type.SpecialType: SpecialType.System_Int32, RefKind: RefKind.None });
        return attribute is { ConstructorArguments.Length: 1 } &&
            attribute.ConstructorArguments[0] is { Kind: TypedConstantKind.Primitive, Value: int priority } ? priority : 0;
    }

    // Whether generated code, which is in the contract's assembly, can name the symbol: an internal type of another
    // assembly is accessible when that assembly gives the contract's access with InternalsVisibleTo.
    internal bool IsAccessibleToGeneratedCode(ISymbol symbol, INamedTypeSymbol contract) =>
        _compilation.IsSymbolAccessibleWithin(symbol, contract.ContainingAssembly);

    // The types that derive directly from the type, in its own assembly and in the contract's: an analyzer sees no other
    // assembly that might.
    internal IEnumerable<INamedTypeSymbol> DerivedTypes(INamedTypeSymbol type, INamedTypeSymbol contract, CancellationToken cancellationToken) =>
        new[] { type.ContainingAssembly, contract.ContainingAssembly }.Distinct<IAssemblySymbol>(SymbolEqualityComparer.Default)
            .SelectMany(assembly => _derived.GetOrAdd(assembly, _ => ByBaseType(assembly, cancellationToken))[type]);

    private static ILookup<INamedTypeSymbol, INamedTypeSymbol> ByBaseType(IAssemblySymbol assembly, CancellationToken cancellationToken) =>
        Types(assembly.GlobalNamespace, cancellationToken).Where(type => type.BaseType is not null)
            .ToLookup<INamedTypeSymbol, INamedTypeSymbol>(type => type.BaseType!.OriginalDefinition, SymbolEqualityComparer.Default);

    // Every type in the namespace and the namespaces in it, nested types included.
    private static IEnumerable<INamedTypeSymbol> Types(INamespaceOrTypeSymbol container, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // A namespace contains only namespaces and types. Inside a type, skip methods, fields, properties and events.
        var members = container is INamedTypeSymbol outer ? outer.GetTypeMembers().CastArray<ISymbol>() : container.GetMembers();
        foreach (var member in members)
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

    /// <summary>
    /// Whether the symbol carries [CompilerGenerated]. The one test of the mark: <see cref="Marks"/> reads a compiled
    /// symbol by it, and the model refuses a record's own Deconstruct that carries it.
    /// </summary>
    internal static bool IsCompilerGenerated(ISymbol symbol) =>
        symbol.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.CompilerGeneratedAttribute");
}

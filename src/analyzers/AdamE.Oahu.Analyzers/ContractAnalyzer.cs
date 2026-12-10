using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers;

/// <summary>
/// Reports the rules a contract in this compilation breaks, as the contract model finds them when it reads the
/// contract: one diagnostic for each problem, on what breaks the rule.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ContractAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor NoSettersRule = new(
        ContractRules.NoSetters, "A contract record's property has no setter", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NoDeclaredInitRule = new(
        ContractRules.NoDeclaredInit, "Only the positional property the compiler generates has an init accessor", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ReadonlyRecordStructsRule = new(
        ContractRules.ReadonlyRecordStructs, "A contract record struct is readonly", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NotGenericRule = new(
        ContractRules.NotGeneric, "A contract is not generic, nor declared in a generic type", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor AccessibleRule = new(
        ContractRules.Accessible, "A contract is public or internal", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NoNestedTypesRule = new(
        ContractRules.NoNestedTypes, "A contract declares no nested type", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor OneDeclarationRule = new(
        ContractRules.OneDeclaration, "A contract is one declaration", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor StreamsAndMethodsOnlyRule = new(
        ContractRules.StreamsAndMethodsOnly, "A contract declares streams and methods only", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor StreamShapeRule = new(
        ContractRules.StreamShape, "A stream is a get-only property that is never null and does not return by reference", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NoDefaultImplementationsRule = new(
        ContractRules.NoDefaultImplementations, "A contract's members have no default implementations", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor AccessibleMembersRule = new(
        ContractRules.AccessibleMembers, "A contract's member is public, internal or protected internal", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor MethodReturnsRule = new(
        ContractRules.MethodReturns, "A contract's method returns void or Task", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor OneValueRule = new(
        ContractRules.OneValue, "A contract's method takes one value at most", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor TokenRule = new(
        ContractRules.Token, "A method's cancellation token is its last parameter, on a Task method", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NoParameterModifiersRule = new(
        ContractRules.NoParameterModifiers, "A contract method's parameter has no modifier", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NoOptionalParametersRule = new(
        ContractRules.NoOptionalParameters, "A contract method's parameter is not optional", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NoGenericMethodsRule = new(
        ContractRules.NoGenericMethods, "A contract's method is not generic", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor MemberNamesRule = new(
        ContractRules.MemberNames, "A contract's streams and methods have distinct names", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NotAValueRule = new(
        ContractRules.NotAValue, "A contract value has a type a contract value may have", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor CaseAloneRule = new(
        ContractRules.CaseAlone, "A union's case is never used on its own", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NoValueOutsideEventsRule = new(
        ContractRules.NoValueOutsideEvents, "OahuUnit is only the whole type of an events stream", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor TypeNamesRule = new(
        ContractRules.TypeNames, "The types a contract uses have distinct names", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NotGenericValuesRule = new(
        ContractRules.NotGenericValues, "A record, a union, a union's case and an enum are not generic", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor AccessibleValuesRule = new(
        ContractRules.AccessibleValues, "An enum, record or union a contract uses is public or internal", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor RecordStateRule = new(
        ContractRules.RecordState, "All of a record's state is in its primary constructor", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor CopyConstructorsRule = new(
        ContractRules.CopyConstructors, "A contract record uses the compiler's copy constructor", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor DerivedRecordsRule = new(
        ContractRules.DerivedRecords, "A contract record is sealed and derives from no record, except a union's case from its union, whose parameters it passes on", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor OnePrimaryConstructorRule = new(
        ContractRules.OnePrimaryConstructor, "Generated code can read a contract record's fields and build it from them", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NoRequiredMembersRule = new(
        ContractRules.NoRequiredMembers, "A contract record has no required members", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnionsRule = new(
        ContractRules.Unions, "A union is an abstract record with sealed cases declared directly inside it, and nothing else derives from it", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor CaseOrderRule = new(
        ContractRules.CaseOrder, "A union's cases are in one declaration, each declared once", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor EnumsRule = new(
        ContractRules.Enums, "A contract enum has members with distinct numbers and names, and no [Flags]", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor FieldNamesRule = new(
        ContractRules.FieldNames, "A record's fields have distinct names", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor BuildableRule = new(
        ContractRules.Buildable, "A contract value can be built", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor CyclesRule = new(
        ContractRules.Cycles, "A record does not hold itself through records alone", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ListItemsRule = new(
        ContractRules.ListItems, "A list's item is not a record that is no bytes", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor RowsRule = new(
        ContractRules.Rows, "A row is keyed by its positional Key, and a keyed list's row is a row", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NullableReferenceTypesRule = new(
        ContractRules.NullableReferenceTypes, "A contract's and its values' reference types have nullable annotations", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor AsciiNamesRule = new(
        ContractRules.AsciiNames, "A name in a contract is ASCII", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NameStartsRule = new(
        ContractRules.NameStarts, "A name in a contract starts with a letter", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor TypeNameCaseRule = new(
        ContractRules.TypeNameCase, "A type's name starts with an upper-case letter", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor CaseNamesRule = new(
        ContractRules.CaseNames, "A case's name is not its union's, a field's of its union or another case's", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NativeNamesRule = new(
        ContractRules.NativeNames, "A name in the module generated for an assembly's contracts is one thing", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ListDepthRule = new(
        ContractRules.ListDepth, "A value's type has at most 8 lists, one inside another", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor QualifiedNamesRule = new(
        ContractRules.QualifiedNames, "Generated C# can name each type a contract uses", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnseenPartsRule = new(
        ContractRules.UnseenParts, "Oahu's generator sees every part of a type a contract uses", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ZeroByteConstructionRule = new(
        ContractRules.ZeroByteConstruction, "A zero-byte record fits the construction budget", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly ImmutableDictionary<string, DiagnosticDescriptor> Rules = new[]
    {
        NoSettersRule,
        NoDeclaredInitRule,
        ReadonlyRecordStructsRule,
        NotGenericRule,
        AccessibleRule,
        NoNestedTypesRule,
        OneDeclarationRule,
        StreamsAndMethodsOnlyRule,
        StreamShapeRule,
        NoDefaultImplementationsRule,
        AccessibleMembersRule,
        MethodReturnsRule,
        OneValueRule,
        TokenRule,
        NoParameterModifiersRule,
        NoOptionalParametersRule,
        NoGenericMethodsRule,
        MemberNamesRule,
        NotAValueRule,
        CaseAloneRule,
        NoValueOutsideEventsRule,
        TypeNamesRule,
        NotGenericValuesRule,
        AccessibleValuesRule,
        RecordStateRule,
        CopyConstructorsRule,
        DerivedRecordsRule,
        OnePrimaryConstructorRule,
        NoRequiredMembersRule,
        UnionsRule,
        CaseOrderRule,
        EnumsRule,
        FieldNamesRule,
        BuildableRule,
        CyclesRule,
        ListItemsRule,
        RowsRule,
        NullableReferenceTypesRule,
        AsciiNamesRule,
        NameStartsRule,
        TypeNameCaseRule,
        CaseNamesRule,
        NativeNamesRule,
        ListDepthRule,
        QualifiedNamesRule,
        UnseenPartsRule,
        ZeroByteConstructionRule,
    }.ToImmutableDictionary(rule => rule.Id);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        Rules.Values.OrderBy(rule => rule.Id, System.StringComparer.Ordinal).ToImmutableArray();

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(start =>
        {
            if (ContractValues.Create(start.Compilation) is not { } values)
                return;

            var compilation = start.Compilation;
            var options = start.Options.AnalyzerConfigOptionsProvider;
            var gate = new object();
            Dictionary<ISymbol, List<Diagnostic>>? owned = null;

            // Each type reports the diagnostics it owns, so that the analysis of one document, which an editor runs
            // while the document is open, reports what is wrong in that document.
            start.RegisterSymbolAction(symbolContext =>
            {
                var type = (INamedTypeSymbol)symbolContext.Symbol;
                // A class that acquired a generated base has both its original and generated declarations.
                var splitClass = type.TypeKind == TypeKind.Class && type.DeclaringSyntaxReferences.Length > 1;
                if (!splitClass && !type.IsRecord && type.TypeKind != TypeKind.Enum && !values.IsContract(type))
                    return;

                foreach (var diagnostic in Owned(type, symbolContext.CancellationToken))
                    symbolContext.ReportDiagnostic(diagnostic);
            }, SymbolKind.NamedType);

            IReadOnlyList<Diagnostic> Owned(INamedTypeSymbol type, CancellationToken cancellationToken)
            {
                // Built once for the compilation, at the first type that asks. A cancelled build leaves nothing, so a
                // later analysis builds it again.
                lock (gate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    owned ??= Index(compilation, values, options, cancellationToken);
                    return owned.TryGetValue(type, out var diagnostics) ? diagnostics : [];
                }
            }
        });
    }

    // Every problem of every contract in the compilation, as a diagnostic, by the type that owns it, each once. A
    // problem is on what breaks the rule, and is the record's, union's or enum's that is or has it, or else the
    // contract's. A problem of something outside the compilation, in a referenced assembly or project, is on the nearest
    // use of it in the compilation, as the problem's own Place says.
    private static Dictionary<ISymbol, List<Diagnostic>> Index(
        Compilation compilation, ContractValues values, AnalyzerConfigOptionsProvider options, CancellationToken cancellationToken)
    {
        var owned = new Dictionary<ISymbol, List<Diagnostic>>(SymbolEqualityComparer.Default);
        var reported = new HashSet<(string Rule, Location Location, string Message)>();
        var contracts = values.Contracts(cancellationToken).ToArray();

        var read = new List<(INamedTypeSymbol Contract, ImmutableArray<ContractModelBuilder.TypeUse> Types)>(contracts.Length);
        foreach (var contract in contracts)
        {
            var (model, problems, types) = ContractModelBuilder.BuildWithTypes(contract, values, cancellationToken);
            read.Add((contract, types));
            foreach (var problem in problems)
                Add(contract, problem);
            if (model is not null)
            {
                foreach (var problem in UnseenParts(contract, model, types, values, compilation, options, cancellationToken))
                    Add(contract, problem);
            }
        }

        // Every contract's native model lands in one generated module, with the types the contracts use, so a name there
        // is one thing across the contracts of the compilation too. The model reads one contract, so these problems are
        // asked for here, with all of them, and each is its own contract's. The native code generator compares the
        // contracts of an app's assemblies.
        foreach (var (contract, problem) in ContractModelBuilder.NativeNameClashes(read))
            Add(contract, problem);

        return owned;

        void Add(INamedTypeSymbol contract, ModelProblem problem)
        {
            var (on, location, message) = problem.Rule == ContractRules.UnseenParts
                ? PlaceUnseenParts(contract, problem, options)
                : problem.Shown(contract, compilation);
            // A generated base is reported on the derived class, including when lookup reached a
            // constructed ancestor. Roslyn runs the symbol action on its declaration.
            var owner = problem.Rule == ContractRules.UnseenParts && on is INamedTypeSymbol named
                ? named.OriginalDefinition : Owner(on, contract);
            if (!reported.Add((problem.Rule, location, message)))
                return;

            if (!owned.TryGetValue(owner, out var diagnostics))
                owned.Add(owner, diagnostics = []);
            diagnostics.Add(Diagnostic.Create(Rules[problem.Rule], location, message));
        }
    }

    private const string ProjectSource = "build_metadata.Compile.OahuProjectSource";

    // A generator can disable every warning in its files, so OAHU047 is never placed in one: it is on a declaration of the
    // type in a file the package marks as the project's own, through MSBuild, or else on the contract's stream or
    // parameter that first reaches the type, in such a file. Roslyn's compilation has the generated declarations too,
    // and their paths and text can look like source, so a file that is not marked is not taken for the project's, even
    // where nothing is marked, as where the analyzer runs without the package's props. With neither, the error is the
    // project's, with no location, which no #pragma suppresses.
    private static (ISymbol On, Location Location, string Message) PlaceUnseenParts(
        INamedTypeSymbol contract, ModelProblem problem, AnalyzerConfigOptionsProvider options)
    {
        if (InProjectSource(problem.Symbol) is { } declaration)
            return (problem.Symbol, declaration, problem.Message);

        var use = problem.Uses.Single();
        if (InProjectSource(use) is { } used)
            return (use, used, problem.Message);

        return (contract, Location.None, problem.Message);

        Location? InProjectSource(ISymbol symbol) => symbol.Locations.FirstOrDefault(location =>
            location.SourceTree is { } tree &&
            options.GetOptions(tree).TryGetValue(ProjectSource, out var source) &&
            bool.TryParse(source, out var marked) && marked);
    }

    // The parts of the contract's partial types that Oahu's generator did not see, as the exporter it wrote says what it
    // read. The model is read here from the project as built, with every generator's output. With no exporter, or none
    // that says what it read, there is nothing to compare: the generator did not run, or gave the contract no exporter.
    // The exporter is the class the generator writes, as it writes it: of the exporter's name in the contract's
    // namespace, not file-local, an OahuExporter, and marked as generated by Oahu. A class the project declares of that
    // name is another, which can be file-local, in a file of its own, beside the exporter.
    private static IEnumerable<ModelProblem> UnseenParts(
        INamedTypeSymbol contract, ContractModel model, ImmutableArray<ContractModelBuilder.TypeUse> types, ContractValues values,
        Compilation compilation, AnalyzerConfigOptionsProvider options, CancellationToken cancellationToken)
    {
        if (model.Types.IsEmpty)
            yield break;

        var exporter = contract.ContainingNamespace.GetTypeMembers(NoExporter.Exporter(model.NativeName), 0).FirstOrDefault(type =>
            !type.IsFileLocal &&
            type.BaseType?.ToDisplayString() == ExporterEmitter.BaseClass &&
            type.GetAttributes().Any(GeneratedByOahu));
        if (exporter is null)
            yield break;

        foreach (var problem in ReboundTypes(contract, exporter, model, types, values, compilation, options, cancellationToken))
            yield return problem;

        if (exporter.GetMembers(PartsRead.Constant).OfType<IFieldSymbol>().FirstOrDefault() is not { ConstantValue: string text } ||
            PartsRead.Read(text) is not { } read)
        {
            yield break;
        }

        // Each type a contract with a model uses has a name of its own in it, as a rule says, so its use is found by name.
        var uses = types.ToDictionary(use => use.Type.Name, System.StringComparer.Ordinal);
        var keyed = values.Keyed;

        foreach (var type in model.Types)
        {
            // A type is the one the generator read when it has the same name in C#: another of the same name on the wire
            // is a type the contract uses after an edit, which the generator has not read.
            if (!read.TryGetValue(type.QualifiedName, out var seen))
                continue;

            // The partial interfaces that have more declarations than the generator read and make the type a row, when
            // the generator read no row: the parts another generator wrote of them can be what makes it one. Only the
            // interfaces the model counts are matched by name, so a referenced interface of the same name is not one.
            // Each is named as the error list names a type, so two of one name are told apart.
            var use = uses[type.Name];
            var grown = PartsRead.Grown(seen, type);
            List<string> through = keyed is null || seen.IsKeyed || grown.Count == 0
                ? []
                : [.. use.Type.AllInterfaces.Select(each => each.OriginalDefinition).Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
                    .Where(each => ContractModelBuilder.CanHaveUnseenParts(each, values, cancellationToken) &&
                        grown.Contains(ExporterGenerator.MetadataName(each)) &&
                        each.AllInterfaces.Contains(keyed, SymbolEqualityComparer.Default))
                    .Select(each => each.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat))
                    .OrderBy(name => name, System.StringComparer.Ordinal)];
            // A type's own declarations are compared only where another generator can write one: a part added in an edit
            // where none can is source.
            var own = ContractModelBuilder.CanHaveUnseenParts(use.Type, values, cancellationToken) && PartsRead.InOwnParts(seen, type);
            if (PartsRead.Unseen(seen, type, own, through.Count > 0) is not { } unseen)
                continue;

            var kind = type.Kind == NamedKind.Union ? "Union" : "Record";
            var interfaces = PartsRead.List(through);
            yield return new ModelProblem(ContractRules.UnseenParts, use.Type,
                (own, through.Count) switch
                {
                    (_, 0) => $"{kind} {type.Name} has a part another source generator writes.",
                    (false, 1) => $"{kind} {type.Name} is a row through {interfaces}, which has a part another source generator writes.",
                    (false, _) => $"{kind} {type.Name} is a row through {interfaces}, which have parts another source generator writes.",
                    (true, 1) => $"{kind} {type.Name} has a part another source generator writes, and is a row through {interfaces}, which has one too.",
                    (true, _) => $"{kind} {type.Name} has a part another source generator writes, and is a row through {interfaces}, which have parts too.",
                } +
                $" No generator sees what another writes in its ordinary output, so Oahu's generator read {type.Name} without it, and its exporter was " +
                $"written without {unseen}. Declare that part in source, or have that generator write it in its " +
                "post-initialization output, which every generator sees.",
                [use.Use]);
        }
    }

    // Each reachable record, union or enum needs a named writer or reader. A generated nested type or base
    // class can change name lookup, leaving a codec for a different type or no codec with the new type's name.
    private static IEnumerable<ModelProblem> ReboundTypes(
        INamedTypeSymbol contract, INamedTypeSymbol exporter, ContractModel model, ImmutableArray<ContractModelBuilder.TypeUse> types,
        ContractValues values, Compilation compilation,
        AnalyzerConfigOptionsProvider options, CancellationToken cancellationToken)
    {
        // Compile items were inputs to the generator, even those marked false for diagnostic placement.
        // An editor can add a project file and analyze it before regenerating the exporter.
        var classesWithoutBase = NamesIn(ExporterEmitter.ClassesWithoutBase);
        var candidates = types.Where(use => use.Type.ContainingType is not null && (classesWithoutBase.Count > 0 || CouldBeGenerated(use.Type))).ToArray();
        if (candidates.Length == 0)
            yield break;

        var codecs = exporter.GetTypeMembers(ValueCode.Codecs).FirstOrDefault();
        var referenced = NamesIn(ExporterEmitter.ReferencedTypes);
        var rebound = new Dictionary<string, ITypeSymbol?>(System.StringComparer.Ordinal);
        foreach (var (type, _, _) in types)
        {
            var writer = codecs?.GetMembers(ValueCode.WriterName(type.Name)).OfType<IMethodSymbol>().FirstOrDefault();
            var codecType = writer is { Parameters.Length: 2 } ? writer.Parameters[1].Type :
                codecs?.GetMembers(ValueCode.ReaderName(type.Name)).OfType<IMethodSymbol>().FirstOrDefault(method => !method.ReturnsVoid)?.ReturnType;
            // The codec symbol itself may now bind to a generated local replacement for a referenced type.
            if (codecType?.TypeKind != TypeKind.Error && (!SymbolEqualityComparer.Default.Equals(codecType, type) ||
                (values.Declares(type) && referenced.Contains(type.Name))))
            {
                rebound.Add(type.Name, codecType);
            }
        }

        if (!candidates.Any(use => rebound.ContainsKey(use.Type.Name)))
            yield break;

        var uses = types.ToDictionary(use => use.Type.Name, use => use.Use, System.StringComparer.Ordinal);
        var changed = ChangedWireDefinitions(model, codecs, rebound, uses, cancellationToken);

        // A stream or method parameter uses its codec directly. A missing codec here has a specific use even
        // when an added field on an earlier stream also reaches the same type.
        var missing = new HashSet<string>(rebound.Where(pair => pair.Value is null).Select(pair => pair.Key), System.StringComparer.Ordinal);
        foreach (var stream in model.Streams)
        {
            if (NamedItem(stream.Type) is { } name && missing.Remove(name))
                changed[name] = (contract.GetMembers(stream.Name).OfType<IPropertySymbol>().Single(), null);
        }

        foreach (var member in model.Members)
        {
            if (member.Value is { } value && NamedItem(value.Type) is { } name && missing.Remove(name))
            {
                var method = contract.GetMembers(member.Name).OfType<IMethodSymbol>().Single(each => each.MethodKind == MethodKind.Ordinary);
                changed[name] = (method.Parameters[0], null);
            }
        }

        foreach (var use in candidates)
        {
            if (!changed.TryGetValue(use.Type.Name, out var at))
                continue;

            var inherited = GeneratedBase(use, classesWithoutBase, compilation, options, cancellationToken);
            if (inherited is null && !CouldBeGenerated(use.Type))
                continue;

            var codecType = rebound[use.Type.Name];
            var binding = codecType switch
            {
                _ when at.Field is not null => $"was written for a different wire type at {at.Field}, which now uses {use.Type.ToDisplayString()}",
                null => $"has no codec for {use.Type.ToDisplayString()}",
                _ when SymbolEqualityComparer.Default.Equals(codecType, use.Type) => $"was written for {use.Type.ToDisplayString()} from a referenced assembly, but the built contract uses the type of that name in this project",
                _ => $"uses {codecType.ToDisplayString()}, but the built contract uses {use.Type.ToDisplayString()}",
            };
            var declaration = inherited is null ? "the nested type" : $"the base class ({inherited.Name} : {inherited.BaseType!.Name})";
            yield return new ModelProblem(ContractRules.UnseenParts, inherited ?? use.Type,
                $"The exporter of {model.NativeName} {binding}. The wire definition at this use differs from the exporter's. " +
                $"Declare {declaration} in source, or have its generator write it in " +
                "post-initialization output so Oahu's generator sees it.", [at.Use]);
        }

        bool CouldBeGenerated(INamedTypeSymbol type) => values.Declares(type) &&
            !type.DeclaringSyntaxReferences.Any(part => options.GetOptions(part.SyntaxTree).TryGetValue(ProjectSource, out _));

        HashSet<string> NamesIn(string constant) =>
            exporter.GetMembers(constant).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue is string names
                ? new HashSet<string>(names.Split(','), System.StringComparer.Ordinal) : [];
    }

    // Follow lookup at the field itself: an unqualified name can be inherited by an enclosing type,
    // and a qualified name can be inherited by its qualifier. A base repeated in source was visible to Oahu.
    // Only reached after the codec and wire definition at a use differ. The field and the base lists may be in different
    // syntax trees, and each name is bound in its own tree.
    private static INamedTypeSymbol? GeneratedBase(ContractModelBuilder.TypeUse use, HashSet<string> classesWithoutBase, Compilation compilation,
        AnalyzerConfigOptionsProvider options, CancellationToken cancellationToken)
    {
        if (classesWithoutBase.Count == 0 || use.DirectUse.DeclaringSyntaxReferences.FirstOrDefault() is not { } reference ||
            !compilation.ContainsSyntaxTree(reference.SyntaxTree) ||
            reference.GetSyntax(cancellationToken) is not ParameterSyntax { Type: { } fieldType })
            return null;

        var pending = new Queue<INamedTypeSymbol>();
        var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var lookup = new TypeLookup(compilation, cancellationToken);
        foreach (var (name, semantic) in lookup.Names(fieldType, use.DirectUse.ContainingType))
        {
            if (name.Identifier.ValueText != use.Type.Name ||
                !SymbolEqualityComparer.Default.Equals(semantic.GetSymbolInfo(name, cancellationToken).Symbol, use.Type))
                continue;

            var enclosing = name.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null ? use.DirectUse.ContainingType : null;
            TraceName(name, enclosing, semantic);
        }

        // Each queued class supplied an inherited member along a lookup path. Its base may be
        // generated directly, or the name in its own base list may depend on another such path.
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var type = pending.Dequeue();
            var hasBaseDeclaration = false;
            var baseInSource = false;
            foreach (var part in type.DeclaringSyntaxReferences)
            {
                if (part.GetSyntax(cancellationToken) is not TypeDeclarationSyntax { BaseList.Types: { Count: > 0 } bases })
                    continue;

                var baseName = bases[0].Type;
                var model = lookup.Model(part.SyntaxTree);
                if (!SymbolEqualityComparer.Default.Equals(type.BaseType, model.GetTypeInfo(baseName, cancellationToken).Type))
                    continue;

                hasBaseDeclaration = true;
                baseInSource |= options.GetOptions(part.SyntaxTree).TryGetValue(ProjectSource, out _);
                TraceName(Rightmost(baseName), type.ContainingType, model);
            }

            if (hasBaseDeclaration && !baseInSource && classesWithoutBase.Contains(ExporterGenerator.MetadataName(type)))
                return type;
        }

        return null;

        // For Group.Detail, either Detail is inherited by Group or Group itself is inherited.
        // Walk the written name back to its root, continuing at the using directive that supplied it.
        void TraceName(SimpleNameSyntax? component, INamedTypeSymbol? enclosing, SemanticModel model)
        {
            while (component is not null && component.Parent is not AliasQualifiedNameSyntax)
            {
                if (lookup.UsingTarget(component, model, enclosing) is { } target)
                {
                    component = Rightmost(target);
                    model = lookup.Model(target.SyntaxTree);
                    enclosing = null; // A using directive has namespace scope.
                    continue;
                }

                var qualifier = component.Parent is QualifiedNameSyntax qualified && qualified.Right == component ? qualified.Left : null;
                if (model.GetSymbolInfo(component, cancellationToken).Symbol is INamedTypeSymbol { ContainingType: { } owner })
                {
                    if (qualifier is null)
                    {
                        for (var scope = enclosing; scope is not null; scope = scope.ContainingType)
                        {
                            if (TraceBasePath(scope, owner))
                                break;
                        }
                    }
                    else if (model.GetSymbolInfo(qualifier, cancellationToken).Symbol is INamedTypeSymbol scope)
                    {
                        TraceBasePath(scope, owner);
                    }
                }

                component = Rightmost(qualifier);
            }
        }

        bool TraceBasePath(INamedTypeSymbol scope, INamedTypeSymbol owner)
        {
            for (var type = scope; type is not null; type = type.BaseType)
            {
                if (!SymbolEqualityComparer.Default.Equals(type, owner))
                    continue;

                for (var derived = scope; !SymbolEqualityComparer.Default.Equals(derived, owner); derived = derived.BaseType!)
                {
                    var definition = derived.OriginalDefinition;
                    if (SymbolEqualityComparer.Default.Equals(definition.ContainingAssembly, compilation.Assembly) && visited.Add(definition))
                        pending.Enqueue(definition);
                }
                return true;
            }

            return false;
        }

        static SimpleNameSyntax? Rightmost(TypeSyntax? type) => type is QualifiedNameSyntax path ? path.Right : type as SimpleNameSyntax;
    }

    // A rebound type changes the wire if its own line differs, or if a field with the same wire name now
    // reaches a different type whose definition differs. A field still bound to the original type cannot
    // attribute that type's independent changes to its parent. Walk back to parents once, including in cycles.
    private static Dictionary<string, (ISymbol Use, string? Field)> ChangedWireDefinitions(ContractModel model, INamedTypeSymbol? codecs,
        Dictionary<string, ITypeSymbol?> rebound, Dictionary<string, ISymbol> uses, CancellationToken cancellationToken)
    {
        var definitions = new Dictionary<string, (string Line, NamedTypeModel Type)>(System.StringComparer.Ordinal);
        if (codecs?.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) is { } declaration)
        {
            foreach (var trivia in declaration.GetLeadingTrivia())
            {
                var text = trivia.ToString();
                if (!text.StartsWith(ExporterEmitter.WireDefinitionPrefix, System.StringComparison.Ordinal))
                    continue;
                var line = text.Substring(ExporterEmitter.WireDefinitionPrefix.Length);
                if (ContractSignature.ParseLine(line) is { } type)
                    definitions[type.Name] = (line, type);
            }
        }

        var changed = new HashSet<string>(System.StringComparer.Ordinal);
        var locations = new Dictionary<string, (ISymbol Use, string? Field)>(System.StringComparer.Ordinal);
        var parents = new Dictionary<string, List<string>>(System.StringComparer.Ordinal);
        foreach (var type in model.Types)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // A newly reachable type has no previous definition to compare. Its containing field establishes
            // a rebinding only if the exporter recorded that field with a different wire type.
            if (!definitions.TryGetValue(type.Name, out var before))
                continue;

            var sameLine = ContractSignature.Line(type) == before.Line;
            if (!rebound.ContainsKey(type.Name))
            {
                // The containing type still binds to its codec, but one of its fields can have lost a nullable,
                // list or named wrapper. Attribute that change to this use, even if another stream reaches the
                // same nested type through a field whose wire type stayed the same.
                if (!sameLine)
                {
                    foreach (var (child, field) in ChangedFieldTypes(type, before.Type))
                    {
                        if (rebound.ContainsKey(child) && !locations.ContainsKey(child))
                            locations.Add(child, (uses[type.Name], field));
                    }
                }

                continue;
            }

            if (!sameLine)
            {
                changed.Add(type.Name);
                continue;
            }

            foreach (var (_, field) in WireFields(type))
            {
                if (NamedItem(field.Type) is not { } child || !rebound.ContainsKey(child))
                    continue;

                if (!parents.TryGetValue(child, out var list))
                    parents.Add(child, list = []);
                list.Add(type.Name);
            }
        }

        var pending = new Queue<string>(changed);
        while (pending.Count > 0)
        {
            if (parents.TryGetValue(pending.Dequeue(), out var list))
            {
                foreach (var parent in list)
                {
                    if (changed.Add(parent))
                        pending.Enqueue(parent);
                }
            }
        }

        // A changed definition affects every use. Report it at the first stream or parameter reaching the type.
        foreach (var name in changed)
            locations[name] = (uses[name], null);
        return locations;
    }

    private static IEnumerable<(string Child, string Field)> ChangedFieldTypes(NamedTypeModel type, NamedTypeModel before)
    {
        var oldFields = WireFields(before).ToDictionary(item => (item.Case, item.Field.Name), item => item.Field.Type);
        foreach (var (caseName, field) in WireFields(type))
        {
            if (oldFields.TryGetValue((caseName, field.Name), out var oldType) && oldType != field.Type && NamedItem(field.Type) is { } child)
            {
                var owner = caseName is null ? type.Name : $"{type.Name}.{caseName}";
                yield return (child, $"{owner}.{field.Name}");
            }
        }
    }

    private static IEnumerable<(string? Case, FieldModel Field)> WireFields(NamedTypeModel type)
    {
        foreach (var field in type.Fields)
            yield return (null, field);
        foreach (var @case in type.Cases)
        {
            foreach (var field in @case.Fields)
                yield return (@case.Name, field);
        }
    }

    private static string? NamedItem(ValueTypeModel value)
    {
        while (value.Kind == ValueKind.List)
            value = value.Item!;
        return value.Name;
    }

    // A project's own GeneratedCodeAttribute can take the tool and version in a params array. Roslyn exposes
    // that argument through Values and throws if asked for its scalar Value.
    private static bool GeneratedByOahu(AttributeData attribute)
    {
        if (attribute.AttributeClass?.ToDisplayString() != "System.CodeDom.Compiler.GeneratedCodeAttribute")
            return false;

        var arguments = attribute.ConstructorArguments;
        if (arguments.Length == 1 && arguments[0].Kind == TypedConstantKind.Array)
            arguments = arguments[0].Values;

        return !arguments.IsDefaultOrEmpty && arguments[0].Kind == TypedConstantKind.Primitive && arguments[0].Value is ExporterEmitter.Tool;
    }

    // The record, union or enum that is or holds the symbol, the nearest one out; or the contract if none does.
    private static INamedTypeSymbol Owner(ISymbol symbol, INamedTypeSymbol contract)
    {
        for (var type = symbol as INamedTypeSymbol ?? symbol.ContainingType; type is not null; type = type.ContainingType)
        {
            if (type.IsRecord || type.TypeKind == TypeKind.Enum)
                return type;
        }

        return contract;
    }
}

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
        ContractRules.NullableReferenceTypes, "A contract's values declare their wire nullability", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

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

    private static readonly DiagnosticDescriptor ReferencedTypesRule = new(
        ContractRules.ReferencedTypes, "Every type a contract's rules read can be read", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor QualifiedNamesRule = new(
        ContractRules.QualifiedNames, "Generated C# can name each type a contract uses", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnseenPartsRule = new(
        ContractRules.UnseenParts, "Oahu's generator sees every part of a type a contract uses", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ZeroByteConstructionRule = new(
        ContractRules.ZeroByteConstruction, "A zero-byte record fits the construction budget", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor MinimumWireDepthRule = new(
        ContractRules.MinimumWireDepth, "A contract member has a value within the wire depth limit", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ConvertedFieldRule = new(
        ContractRules.ConvertedField, "A generated field writer applies a user-defined conversion", "{0}", "Contracts", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnseenContractRule = new(
        ContractRules.UnseenContract, "Oahu's generator sees the contract declaration and its attribute", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ExporterNameRule = new(
        ContractRules.ExporterName, "No other type or namespace has a contract's exporter's full name", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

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
        ReferencedTypesRule,
        QualifiedNamesRule,
        UnseenPartsRule,
        ZeroByteConstructionRule,
        MinimumWireDepthRule,
        UnseenContractRule,
        ConvertedFieldRule,
        ExporterNameRule,
    }.ToImmutableDictionary(rule => rule.Id);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        Rules.Values.Append(ExporterLookup.Rule).OrderBy(rule => rule.Id, System.StringComparer.Ordinal).ToImmutableArray();

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(start =>
        {
            if (ContractValues.Create(start.Compilation) is not { } values)
                return;

            var core = values.List.ContainingAssembly;
            if (core.GetTypeByMetadataName("AdamE.Oahu.Hosting.OahuContractLookupAttribute") is { } marker &&
                core.GetTypeByMetadataName("AdamE.Oahu.Hosting.OahuExporterRegistrationAttribute`1") is { } registration)
            {
                var lookups = new ExporterLookup.Lookups(marker, registration);
                start.RegisterOperationAction(lookups.CheckInvocation, OperationKind.Invocation);
                start.RegisterOperationAction(lookups.CheckReference, OperationKind.MethodReference);
            }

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
                // An interface that is no contract in the build can have an exporter Oahu's generator wrote for it.
                if (!splitClass && !type.IsRecord && type.TypeKind is not (TypeKind.Enum or TypeKind.Interface))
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
        var exporterSignature = new ExporterSignature(compilation, options);
        var owned = new Dictionary<ISymbol, List<Diagnostic>>(SymbolEqualityComparer.Default);
        var reported = new HashSet<(string Rule, Location Location, string Message)>();
        var contracts = values.Contracts(cancellationToken).ToArray();

        var discovered = contracts.Length == 0 ? null : ContractDiscovery.Read(compilation, options, cancellationToken);
        var read = new List<(INamedTypeSymbol Contract, ImmutableArray<ContractModelBuilder.TypeUse> Types)>(contracts.Length);
        var exported = new List<(INamedTypeSymbol Contract, INamedTypeSymbol Exporter, ContractModel? Model, ImmutableArray<ModelProblem> Problems, System.Lazy<bool> Current)>();
        foreach (var contract in contracts)
        {
            var (model, problems, types, _, _) = ContractModelBuilder.BuildWithTypes(contract, values, cancellationToken);
            read.Add((contract, types));

            // A union said to have no case, or none that ends it, beside a nested type whose base the compiler cannot
            // bind here, where every generator's output is, is left to the compiler's error at that base. Fixing the
            // base either gives the union its case, or brings this problem back without the nested type to rest on.
            // Each is shown as ShownAll says, as the generator's error quotes it.
            var reportedProblems = problems.Where(problem => problem.Unbound.IsEmpty).ToArray();
            var shownProblems = ModelProblem.ShownAll(reportedProblems, contract, compilation, cancellationToken).ToArray();
            for (var i = 0; i < reportedProblems.Length; i++)
                Add(contract, reportedProblems[i], shownProblems[i]);
            var copiedReported = false;
            if (!problems.Any(problem => problem.Rule == ContractRules.ExporterName) &&
                CopiedExporter(contract, options, cancellationToken) is { } copied)
            {
                // No exporter was written, so there is nothing of one to compare: the class of its name is the copy.
                Add(contract, copied);
                model = null;
                copiedReported = true;
            }
            var exporter = copiedReported ? null : ExporterMatch.Find(contract, model?.NativeName ?? ContractModelBuilder.NativeName(contract.Name));
            var explained = false;
            // Whether the generator's inputs as they are now give the exporter in the build: asked at most once.
            var current = exporter is null ? null : new System.Lazy<bool>(() => exporterSignature.IsCurrentExporter(contract, exporter,
                ExporterSignature.Recorded(exporter, ExporterSignature.Signature), GeneratorInputs.Read(exporter), cancellationToken));
            if (model is not null && exporter is not null)
            {
                // A conversion's warning names no cause of a different exporter: the general error below still applies.
                foreach (var problem in ExporterOmissions(contract, exporter, model, types, values, exporterSignature, options, current!, cancellationToken))
                {
                    explained |= problem.Rule != ContractRules.ConvertedField;
                    Add(contract, problem);
                }
            }

            if (discovered is not null && discovered.Missed(contract, exporterSignature))
            {
                Add(contract, new ModelProblem(ContractRules.UnseenContract, contract,
                    $"Oahu's generator did not see contract {contract.ToDisplayString()}, so it did not write " +
                    $"{NoExporter.Exporter(ContractModelBuilder.NativeName(contract.Name))}. Declare the interface and its [OahuContract] attribute or alias in " +
                    "project source or in the other generator's post-initialization output.", [contract]));
            }

            // Last, when no diagnostic above names a cause, and once the contracts are compared with each other: the
            // exporter is the one Oahu's generator writes for the contract as built. A part of the contract itself that the
            // generator did not see is the rule that a contract is one declaration, which reads every part, and the
            // compiler's error too when the contract is not partial. A type or namespace that takes the exporter's name
            // is its rule's alone, and the compiler's error beside the exporter: in whichever generator's output it is,
            // the exporter is not what changed.
            if (!explained && exporter is not null &&
                !problems.Any(problem => problem.Rule is ContractRules.OneDeclaration or ContractRules.ExporterName))
            {
                exported.Add((contract, exporter, model, problems, current!));
            }
        }

        // Every contract's native model lands in one generated module, with the types the contracts use, so a name there
        // is one thing across the contracts of the compilation too. The model reads one contract, so these problems are
        // asked for here, with all of them, and each is its own contract's. The native code generator compares the
        // contracts of an app's assemblies.
        var clashing = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var (contract, problem) in ContractModelBuilder.NativeNameClashes(read))
        {
            clashing.Add(contract);
            Add(contract, problem);
        }

        // The generator writes an exporter for a contract with a model whose names clash with no other contract's. With
        // no model, no clash and no problem reported, the builder left the contract to the compiler, whose error is in the
        // build: nothing is said beside it.
        foreach (var (contract, exporter, model, problems, current) in exported)
        {
            var refused = clashing.Contains(contract);
            if (!refused && model is null && !problems.Any(problem => problem.Unbound.IsEmpty))
                continue;
            if (NotAsBuilt(compilation, contract, exporter, refused ? null : model, problems, current, exporterSignature, options, cancellationToken) is { } unlike)
                Add(contract, unlike);
        }

        foreach (var (contract, problem) in ExportersOfNoContract(compilation, values, exporterSignature, options, cancellationToken))
            Add(contract, problem);

        return owned;

        void Add(INamedTypeSymbol contract, ModelProblem problem, (ISymbol On, Location Location, string Message)? shown = null)
        {
            var (on, location, message) = shown ?? (problem.Rule is ContractRules.UnseenParts or ContractRules.UnseenContract or ContractRules.ConvertedField
                ? PlaceExporterOmission(contract, problem, options)
                : problem.Shown(contract, compilation));
            // A generated base is reported on the derived class, including when lookup reached a
            // constructed ancestor. Roslyn runs the symbol action on its declaration.
            var owner = problem.Rule == ContractRules.UnseenParts && on is INamedTypeSymbol named
                ? named.OriginalDefinition : Owner(on, contract);
            if (!reported.Add((problem.Rule, location, message)))
                return;

            if (!owned.TryGetValue(owner, out var diagnostics))
                owned.Add(owner, diagnostics = []);
            diagnostics.Add(Diagnostic.Create(Rules[problem.Rule], location, problem.Also.IsDefault ? null : problem.Also, message));
        }
    }

    // The exporter in the build, when it is not the one Oahu's generator writes for the contract as built: written from
    // the analyzer's model with what the exporter recorded of the generator's view, or none at all when the build refuses
    // the contract, which a null model here says: it breaks a rule, or its names clash with another contract's. Equal
    // text is the common case, and needs nothing more. A difference is reported only when the generator's inputs as
    // they are now still give the exporter in the build, as the diagnostics above check: then a fresh run writes it
    // again, and what changed the contract is output the generator does not see, or, where a type name of the
    // contract's is an exporter this compilation's generator writes, its own. Otherwise a source edit is pending, and
    // the next run writes another exporter, or none.
    private static ModelProblem? NotAsBuilt(Compilation build, INamedTypeSymbol contract, INamedTypeSymbol exporter, ContractModel? model,
        ImmutableArray<ModelProblem> problems, System.Lazy<bool> current, ExporterSignature exporterSignature, AnalyzerConfigOptionsProvider options,
        CancellationToken cancellationToken)
    {
        (string Exporter, string Built)? difference = null;
        if (model is not null && (difference = ExporterMatch.FirstDifference(exporter, model, cancellationToken)) is null)
            return null;

        var inputs = GeneratorInputs.Read(exporter);
        if (!current.Value)
            return null;

        if (difference is null && Shadowed(build, problems, inputs, exporterSignature, options, cancellationToken) is var (use, taken, former, argument, compilation))
        {
            var where = use is IParameterSymbol { ContainingSymbol: IMethodSymbol method } parameter
                ? method.MethodKind == MethodKind.Constructor
                    ? $"parameter {parameter.Name} of {method.ContainingType.ToDisplayString()}"
                    : $"parameter {parameter.Name} of {method.ContainingType.ToDisplayString()}.{method.Name}"
                : $"{use.ContainingType.ToDisplayString()}.{use.Name}";
            var whose = ExporterMatch.ContractOf(taken) is { } other ? $", the exporter Oahu's generator writes for {other.ToDisplayString()}" : "";
            var place = argument ? "a type argument of the type of" : "the type of";
            var written = argument ? "that type argument" : "the type";
            return new ModelProblem(ContractRules.UnseenParts, contract,
                $"Exporter {exporter.Name} was written for {contract.ToDisplayString()} when {place} {where} bound to " +
                $"{ExporterMatch.Shown(former, compilation, taken)}. In the build that name binds to " +
                $"{ExporterMatch.Shown(taken.OriginalDefinition, build, former)}{whose}, which no generator sees when it reads a contract. " +
                $"Qualify {written} where the contract names it, so that the name no longer binds to the exporter, or rename one of the two.", [contract]);
        }

        var what = difference is { } first
            ? $"Exporter {exporter.Name} is not the one Oahu's generator writes for {contract.ToDisplayString()} as built. " +
              $"The first difference is '{first.Exporter}' in the exporter and '{first.Built}' in the one for the built contract. "
            : $"Exporter {exporter.Name} was written for {contract.ToDisplayString()}, which breaks a rule as built, so Oahu's generator " +
              "writes no exporter for it. The rule's own error says which. ";
        return new ModelProblem(ContractRules.UnseenParts, contract, what +
            "Another source generator's ordinary output changed the contract after Oahu's generator read it, and no generator sees that output. " +
            "Declare the part, type, base class or alias it adds in project source, or have that generator write it in its " +
            "post-initialization output, which every generator sees.", [contract]);
    }

    // A problem's stream, parameter or field whose type in the build has one of Oahu's exporters where the same
    // declaration, as the generator read it, bound another type. The exporter is one this run wrote: in this assembly,
    // at the path the generator writes it at, and in none of the files the generator read for the contract.
    private static (ISymbol Use, INamedTypeSymbol Exporter, INamedTypeSymbol Former, bool Argument, Compilation Inputs)? Shadowed(
        Compilation build, ImmutableArray<ModelProblem> problems, string inputs, ExporterSignature exporterSignature,
        AnalyzerConfigOptionsProvider options, CancellationToken cancellationToken)
    {
        foreach (var problem in problems)
        {
            var built = problem.Symbol switch
            {
                IParameterSymbol parameter => parameter.Type,
                IPropertySymbol property => property.Type,
                IFieldSymbol field => field.Type,
                _ => null,
            };
            if (built is not null && exporterSignature.TypeInInputs(problem.Symbol, inputs, cancellationToken) is var (type, compilation) &&
                ExporterMatch.Shadowed(built, type) is var (exporter, former, argument) &&
                SymbolEqualityComparer.Default.Equals(exporter.ContainingAssembly, build.Assembly) &&
                ExporterMatch.WrittenTree(exporter) is { } written && ExporterMatch.ContractOf(exporter) is INamedTypeSymbol owner &&
                ExporterMatch.WrittenByThisRun(written, owner, options) && !compilation.ContainsSyntaxTree(written))
            {
                return (problem.Symbol, exporter, former, argument, compilation);
            }
        }
        return null;
    }

    // A class that looks like the exporter, of one declaration, is the one Oahu's generator wrote only where it is in
    // the file the generator writes it in, by that file's path, and that file is no Compile item of the project, of
    // either marker value. One anywhere else came from somewhere the generator read: the project's source, as a
    // generated file copied into it or one the compiler wrote to disk and the project then compiles, whatever its
    // marker says, or another generator's post-initialization output. The copy's own record of what the generator read
    // is the one it was copied from, and the contract has no exporter of this run to list the files the generator reads
    // now: where the class is tells this, and that a Compile item is one. A file at the path the project compiles with
    // no marker, as without the package's props, is not told from the generator's own here. The generator, which
    // read it, took it for a type of the exporter's name and wrote no exporter, so the names are asked as the generator
    // asks them, with no exporter written. A copy in another generator's ordinary output is one the generator did not
    // read: it wrote the exporter beside it, and the compiler made one class of the two, which is not of one declaration.
    private static ModelProblem? CopiedExporter(INamedTypeSymbol contract, AnalyzerConfigOptionsProvider options, CancellationToken cancellationToken)
    {
        var exporter = ContractModelBuilder.ExporterNameMembers(contract).OfType<INamedTypeSymbol>()
            .FirstOrDefault(type => type.DeclaringSyntaxReferences.Length == 1 && ExporterEmitter.IsExporter(type));
        if (exporter is null)
            return null;

        var tree = exporter.DeclaringSyntaxReferences[0].SyntaxTree;
        if (ExporterMatch.WrittenByThisRun(tree, contract, options))
            return null;

        return ContractModelBuilder.ExporterNameProblem(contract, ContractModelBuilder.ExporterNameTakers(contract, exportersWritten: false, cancellationToken));
    }

    // An exporter this run of Oahu's generator wrote and registered for an interface that is no contract in the build:
    // the attribute that made it one in the generator's inputs binds to another type now. Start from the registrations
    // the compiler has on the assembly, as the contracts of the build cannot list it. Reported only where the
    // generator's inputs as they are now write the exporter again, so an edit that removes the attribute is quiet. A
    // file at the exporter's path that the project compiles is no exporter of this run where it is a Compile item, as
    // the package's props mark every one. Without the props, such a file carries the record of the run that wrote it,
    // from before it was compiled again, and is not told from the generator's own.
    private static IEnumerable<(INamedTypeSymbol Interface, ModelProblem Problem)> ExportersOfNoContract(
        Compilation compilation, ContractValues values, ExporterSignature exporterSignature, AnalyzerConfigOptionsProvider options,
        CancellationToken cancellationToken)
    {
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var registration in compilation.Assembly.GetAttributes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (registration.AttributeClass is not { Name: "RegistrationAttribute", ContainingType: { } exporter } ||
                !ExporterEmitter.IsExporter(exporter) || !seen.Add(exporter) ||
                ExporterMatch.ContractOf(exporter) is not INamedTypeSymbol { TypeKind: TypeKind.Interface } contract ||
                values.IsContract(contract) ||
                ExporterMatch.WrittenTree(exporter) is not { } written || !ExporterMatch.WrittenByThisRun(written, contract, options))
            {
                continue;
            }

            var inputs = GeneratorInputs.Read(exporter);
            if (!exporterSignature.IsCurrentExporter(contract, exporter, ExporterSignature.Recorded(exporter, ExporterSignature.Signature), inputs,
                    cancellationToken) ||
                MarkedInInputs(contract, inputs, exporterSignature, cancellationToken) is not { } marked ||
                BoundNow(compilation, contract, marked, exporterSignature, inputs, cancellationToken) is not { } now)
            {
                continue;
            }

            yield return (contract, new ModelProblem(ContractRules.UnseenParts, contract,
                $"Exporter {exporter.Name} was written for {contract.ToDisplayString()}, which is not a contract in the build: Oahu's " +
                $"generator read its [{marked.Name}] as Oahu's contract attribute, and in the build it binds to {now.Bound}. The build " +
                "registers the exporter for an interface that no contract describes. " +
                (now.Generated
                    ? "If the interface is a contract, rename that type or alias. If it is not, have that generator write it in its " +
                      "post-initialization output, which every generator sees, so that Oahu's generator writes no exporter for it."
                    : "If the interface is a contract, make its attribute bind to AdamE.Oahu.OahuContractAttribute."), [contract]));
        }
    }

    // The attribute of the contract, as the generator's inputs have it, that binds to Oahu's: its name as written.
    private static AttributeSyntax? MarkedInInputs(
        INamedTypeSymbol contract, string inputs, ExporterSignature exporterSignature, CancellationToken cancellationToken)
    {
        var (previous, values) = exporterSignature.InputsFor(inputs);
        return values is not null && previous.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(contract)) is { } before
            ? values.ContractAttributes(before).Select(attribute => attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken))
                .OfType<AttributeSyntax>().FirstOrDefault()
            : null;
    }

    // What the attribute binds to in the build: the class of the interface's attribute there, as the compiler bound it,
    // and the alias it binds through. A declaration in a file the generator's inputs do not have is in another
    // generator's ordinary output, the only source of the build beside those inputs and Oahu's own output; a class of a
    // referenced assembly is named with it. An attribute that binds to no class is the compiler's error, at its cause:
    // nothing is said beside it.
    private static (string Bound, bool Generated)? BoundNow(
        Compilation compilation, INamedTypeSymbol contract, AttributeSyntax marked, ExporterSignature exporterSignature, string inputs,
        CancellationToken cancellationToken)
    {
        var bound = contract.GetAttributes().FirstOrDefault(attribute =>
            attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) == marked)?.AttributeClass;
        if (bound is null || bound.TypeKind == TypeKind.Error)
            return null;

        var (previous, _) = exporterSignature.InputsFor(inputs);
#pragma warning disable RS1030 // The attribute's tree is the interface's, which only the symbol action of the interface has.
        var alias = compilation.GetSemanticModel(marked.SyntaxTree).GetAliasInfo(Leftmost(marked.Name), cancellationToken);
#pragma warning restore RS1030
        // The global namespace's alias, as in global::, is declared nowhere and takes nothing.
        if (alias is { DeclaringSyntaxReferences.IsEmpty: true })
            alias = null;
        var through = alias is null ? "" : $"through the {(alias.Target is INamespaceSymbol ? "namespace alias" : "alias")} {alias.Name}";
        const string Generated = "declared in another generator's ordinary output, which Oahu's generator does not read";
        var name = bound.ContainingAssembly is { } assembly && !SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly)
            ? $"{bound.ToDisplayString()} of assembly {assembly.Identity.Name}"
            : bound.ToDisplayString();
        var (classGenerated, aliasGenerated) = (OnlyInBuild(bound), alias is not null && OnlyInBuild(alias));
        return (alias, classGenerated, aliasGenerated) switch
        {
            (null, true, _) => ($"{name}, {Generated}", true),
            (null, false, _) => (name, false),
            (_, true, true) => ($"{name}, {through}, both {Generated}", true),
            (_, false, true) => ($"{name}, {through} {Generated}", true),
            (_, true, false) => ($"{name}, {Generated}, {through}", true),
            _ => ($"{name}, {through}", false),
        };

        // The alias a name binds through is its leftmost part's: the type alias of a simple name, or the alias that
        // qualifies a dotted or alias-qualified one.
        static NameSyntax Leftmost(NameSyntax name) => name switch
        {
            QualifiedNameSyntax qualified => Leftmost(qualified.Left),
            AliasQualifiedNameSyntax qualified => qualified.Alias,
            _ => name,
        };

        bool OnlyInBuild(ISymbol symbol) => symbol.DeclaringSyntaxReferences.FirstOrDefault()?.SyntaxTree is { } tree &&
            compilation.ContainsSyntaxTree(tree) && !previous.ContainsSyntaxTree(tree);
    }

    // A generator can disable every warning in its files. Place an exporter omission on a declaration of the type
    // in a file the package marks as the project's own, through MSBuild, or else on the contract's stream or
    // parameter that reaches the type, in such a file. Roslyn's compilation has the generated declarations too,
    // and their paths and text can look like source, so a file that is not marked is not taken for the project's, even
    // where nothing is marked, as where the analyzer runs without the package's props. With neither, the error is the
    // project's, with no location, which no #pragma suppresses.
    private static (ISymbol On, Location Location, string Message) PlaceExporterOmission(
        INamedTypeSymbol contract, ModelProblem problem, AnalyzerConfigOptionsProvider options)
    {
        if (InProjectSource(problem.Symbol) is { } declaration)
            return (problem.Symbol, declaration, problem.Message);

        var use = problem.Uses.Single();
        if (InProjectSource(use) is { } used)
            return (use, used, problem.Message);

        return (contract, Location.None, problem.Message);

        Location? InProjectSource(ISymbol symbol) => symbol.Locations.FirstOrDefault(location =>
            location.SourceTree is { } tree && GeneratorInputs.IsProjectSource(tree, options));
    }

    // Cases and partial declarations that the exporter could not see when it was written. The analyzer reads the
    // model from the project as built, with every generator's output. With no exporter, or none
    // that says what it read, there is nothing to compare: the generator did not run, or gave the contract no exporter.
    private static IEnumerable<ModelProblem> ExporterOmissions(
        INamedTypeSymbol contract, INamedTypeSymbol exporter, ContractModel model, ImmutableArray<ContractModelBuilder.TypeUse> types, ContractValues values,
        ExporterSignature exporterSignature, AnalyzerConfigOptionsProvider options, System.Lazy<bool> current, CancellationToken cancellationToken)
    {
        var signature = ExporterSignature.Recorded(exporter, ExporterSignature.Signature);
        var built = model.Signature;
        var inputs = GeneratorInputs.Read(exporter);
        var original = signature == built ? model : signature.Length > 0 ? ContractSignature.Parse(signature).Model : null;
        var comparison = new WireComparison(contract, original ?? model, model, cancellationToken);
        var explained = false;
        foreach (var problem in ExplainExporterOmissions(contract, exporter, model, types, values, exporterSignature, options,
            original, inputs, comparison, cancellationToken))
        {
            explained |= problem.Rule != ContractRules.ConvertedField;
            yield return problem;
        }

        if (signature.Length == 0 || signature == built)
            yield break;

        // A specific diagnostic names its cause on the members it affects. Any other member whose exporter
        // differs from its built contract is reported here, whatever changed its binding. Rebuild the
        // exporter at most once to tell a pending source edit from a difference a fresh build still has.
        if (original is not null)
        {
            // A union whose cases differ is reported on each member that reaches it, whatever else the member has: the
            // cases are the union's, not the member's. Where the cases are all that differs in the union, its line is
            // not quoted again. The union, its cases and the members that reach it are read from one model: the
            // generator's view as it is now, which is the exporter's when the exporter is current and what regeneration
            // writes when an edit awaits it. Its union must be the built one by qualified name: another union with the
            // wire name is a replaced type, which its own diagnostic names. Every union of the view is compared, so one
            // that an edit awaiting regeneration first makes the contract reach is compared too. Only a contract with a
            // union asks for the view.
            var casesOnly = new HashSet<string>(System.StringComparer.Ordinal);
            var hasUnion = model.Types.Any(type => type.Kind == NamedKind.Union);
            var isCurrent = hasUnion && current.Value;
            var (view, viewTypes) = hasUnion ? exporterSignature.InputView(contract, inputs, cancellationToken) : (null, []);
            var inputAssembly = view is null ? null : exporterSignature.InputsFor(inputs).Compilation.Assembly;
            var owners = view is null || isCurrent ? comparison : new WireComparison(contract, view, model, cancellationToken);
            var atFileScope = contract.ContainingNamespace.IsGlobalNamespace;
            foreach (var now in view?.Types ?? [])
            {
                var name = now.Name;
                if (now.Kind != NamedKind.Union || !comparison.After.TryGetValue(name, out var after) || after.Kind != NamedKind.Union ||
                    now.QualifiedName != after.QualifiedName)
                    continue;
                var union = types.Select(use => use.Type).FirstOrDefault(type => type.Name == name &&
                    values.QualifiedName(type, atFileScope, cancellationToken) == after.QualifiedName);
                if (!SameDeclarer(viewTypes.Select(use => use.Type).FirstOrDefault(type => type.Name == name), inputAssembly, union, contract.ContainingAssembly))
                    continue;
                var (lost, gained) = CaseDifference(now, after);
                if (lost.Length == 0 && gained.Length == 0)
                    continue;
                if (isCurrent && ContractSignature.Line(now with { Cases = now.Cases.Except(lost).ToImmutableArray() }) ==
                    ContractSignature.Line(after with { Cases = after.Cases.Except(gained).ToImmutableArray() }))
                {
                    casesOnly.Add(ContractSignature.Line(now));
                }
                foreach (var member in owners.OwnersOf(name).DefaultIfEmpty())
                {
                    explained = true;
                    var location = member?.Location ?? contract;
                    if (gained.Length > 0)
                        yield return new ModelProblem(ContractRules.UnseenParts, location, Gained(name, gained), [location]);
                    if (lost.Length > 0)
                        yield return new ModelProblem(ContractRules.UnseenParts, location, Lost(name, union, lost), [location]);
                }
            }

            foreach (var member in comparison.Members.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (member.HasSpecificDiagnostic || comparison.Difference(member) is not { } difference || casesOnly.Contains(difference.Before))
                    continue;
                if (!current.Value)
                    yield break;
                explained = true;
                yield return Difference(member.Location, difference.Before, difference.After);
            }
        }

        // A contract-wide difference (for example type ordering) may have no individual member.
        if (!explained && current.Value)
            yield return Difference(contract, signature, built);

        ModelProblem Difference(ISymbol location, string previous, string now)
        {
            var generatedLines = previous.Split('\n');
            var builtLines = now.Split('\n');
            var line = 0;
            while (line < generatedLines.Length && line < builtLines.Length && generatedLines[line] == builtLines[line])
                line++;
            var was = line < generatedLines.Length ? generatedLines[line] : "(end of contract)";
            var built = line < builtLines.Length ? builtLines[line] : "(end of contract)";
            return new ModelProblem(ContractRules.UnseenParts, location,
                $"Exporter {ExporterEmitter.ClassName(model)} and the built contract have different wire signatures. " +
                $"The first difference is '{was}' in the exporter and '{built}' in the built contract. " +
                "Regenerate after a source edit. If another generator changes the contract, move its declaration to project source or post-initialization output.",
                [location]);
        }

        // One union in two compilations: declared by each compilation's own assembly in both, or by one referenced assembly in
        // both. The own assemblies are not compared: another generator's assembly attribute can give the build's another
        // identity. A referenced assembly is the same metadata in both compilations.
        static bool SameDeclarer(INamedTypeSymbol? read, IAssemblySymbol? readOwn, INamedTypeSymbol? built, IAssemblySymbol builtOwn)
        {
            if (read is null || built is null)
                return false;
            var readIsOwn = SymbolEqualityComparer.Default.Equals(read.ContainingAssembly, readOwn);
            var builtIsOwn = SymbolEqualityComparer.Default.Equals(built.ContainingAssembly, builtOwn);
            return readIsOwn == builtIsOwn && (readIsOwn || read.ContainingAssembly.Identity.Equals(built.ContainingAssembly.Identity));
        }

        static (CaseModel[] Lost, CaseModel[] Gained) CaseDifference(NamedTypeModel read, NamedTypeModel built) => (
            read.Cases.Where(@case => !built.Cases.Any(other => other.Name == @case.Name)).ToArray(),
            built.Cases.Where(@case => !read.Cases.Any(other => other.Name == @case.Name)).ToArray());

        // Cases the built union has that the generator does not read: their base binds to the union only in the build. Each
        // message says what the generator does, so it is true of a current exporter and of one awaiting regeneration.
        string Gained(string union, CaseModel[] cases) =>
            $"Oahu's generator does not see {Cases(union, cases)} of union {union}, which the built contract has, and does not write " +
            $"{(cases.Length == 1 ? "it" : "them")} in exporter {ExporterEmitter.ClassName(model)}: " +
            $"{(cases.Length == 1 ? "its base does" : "their bases do")} not bind to the union in the sources the generator reads. " +
            "Regenerate the exporter after a source edit. If the case is still missing, name the union directly in the case's base " +
            "list, or supply the alias or qualifying type in source or in the other generator's post-initialization output so Oahu " +
            "can include the case and its tag.";

        // Cases the generator reads that the built union does not have: each nested record and what its base is now.
        string Lost(string union, INamedTypeSymbol? symbol, CaseModel[] cases) =>
            $"Oahu's generator reads {Cases(union, cases)} of union {union} and writes {(cases.Length == 1 ? "it" : "them")} in exporter " +
            $"{ExporterEmitter.ClassName(model)}, but the built contract does not have {(cases.Length == 1 ? "it" : "them")}: " + string.Join(", ", cases.Select(@case => symbol?.GetTypeMembers(@case.Name, 0).FirstOrDefault()?.BaseType is { } @base
                ? $"{union}.{@case.Name} now derives from {@base.ToDisplayString()}"
                : $"{union}.{@case.Name} is no longer a case")) +
            ". Another source generator's ordinary output changes the case's base in the build, and no generator sees that " +
            "output. Name the union directly in the case's base list, or have that generator write what it adds in its " +
            "post-initialization output, which every generator sees.";

        static string Cases(string union, CaseModel[] cases) =>
            (cases.Length == 1 ? "case " : "cases ") + string.Join(", ", cases.Select(@case => $"{union}.{@case.Name}"));
    }

    private static IEnumerable<ModelProblem> ExplainExporterOmissions(INamedTypeSymbol contract, INamedTypeSymbol exporter,
        ContractModel model, ImmutableArray<ContractModelBuilder.TypeUse> types, ContractValues values,
        ExporterSignature exporterSignature, AnalyzerConfigOptionsProvider options, ContractModel? original, string inputs, WireComparison comparison, CancellationToken cancellationToken)
    {
        ExporterSignature.CodecChange[] fieldErrors = [];
        var rowErrors = new Dictionary<ISymbol, ModelProblem>(SymbolEqualityComparer.Default);
        if (original is not null)
        {
            var sameSignature = ReferenceEquals(original, model);
            if (!sameSignature)
            {
                foreach (var problem in exporterSignature.ChangedRows(model, original, types, values, inputs))
                    rowErrors.Add(problem.Symbol, problem);
            }

            fieldErrors = exporterSignature.Changed(exporter, contract, model, original, types, values, inputs, sameSignature, cancellationToken).ToArray();
            foreach (var change in fieldErrors)
            {
                IEnumerable<WireComparison.Member> owners = change.Holder is { } holder
                    ? comparison.OwnersOf(holder) : [comparison.Members[change.WireUse]];
                foreach (var member in owners)
                {
                    if (change.Rule == ContractRules.ConvertedField)
                    {
                        yield return new ModelProblem(change.Rule, change.Declaration, change.Message, [member.Location]);
                        continue;
                    }
                    if (change.Holder is null && SymbolEqualityComparer.Default.Equals(change.Declaration, change.Use))
                        member.Alias = change;
                    member.ReportedUses.Add(change.WireUse);
                    member.HasSpecificDiagnostic = true;
                    yield return new ModelProblem(ContractRules.UnseenParts, change.Declaration, change.Message, [member.Location]);
                }
            }

            if (!sameSignature)
            {
                foreach (var problem in ReboundTypes(exporter, model, types, values, exporterSignature, inputs,
                    comparison, cancellationToken))
                    yield return problem;
            }
        }

        var parts = exporter.GetMembers(PartsRead.Constant).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue as string;
        if (parts is null && rowErrors.Count == 0)
            yield break;

        // Each type a contract with a model uses has a name of its own in it, as a rule says.
        var uses = types.ToDictionary(use => use.Type.Name, System.StringComparer.Ordinal);
        var read = parts is null ? null : PartsRead.Read(parts);
        if (read is null && rowErrors.Count == 0)
            yield break;

        var reportedFields = fieldErrors.ToLookup(change => change.Use.ContainingType, change => change.Use.Name, SymbolEqualityComparer.Default);
        var keyed = values.Keyed;

        foreach (var type in model.Types)
        {
            // A type is the one the generator read when it has the same name in C#: another of the same name on the wire
            // is a type the contract uses after an edit, which the generator has not read.
            if (read is null || !read.TryGetValue(type.QualifiedName, out var seen))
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

            // A row-identity difference means the generator's inputs still give the exporter's row identity, so something
            // it did not see made the type a row. The unseen parts are credited with IOahuKeyed only when a grown partial
            // interface makes it a row or one of the type's own unseen parts lists it. Otherwise an interface or alias
            // that another generator supplies did, and the row-identity diagnostic names that while this one names the rest.
            var rowChanged = rowErrors.ContainsKey(use.Type);
            var partsMadeRow = rowChanged && keyed is not null && !seen.IsKeyed && type.IsKeyed &&
                (through.Count > 0 || (own && exporterSignature.UnseenPartListsRow(exporter, use.Type, keyed, cancellationToken)));
            var compared = rowChanged && !partsMadeRow ? seen with { IsKeyed = type.IsKeyed } : seen;
            if (PartsRead.Unseen(compared, type, own, through.Count > 0, reportedFields[use.Type]) is not { } unseen)
                continue;

            if (partsMadeRow)
                rowErrors.Remove(use.Type);

            var kind = type.Kind == NamedKind.Union ? "Union" : "Record";
            var interfaces = PartsRead.List(through);
            var message = (own, through.Count) switch
            {
                (_, 0) => $"{kind} {type.Name} has a part another source generator writes.",
                (false, 1) => $"{kind} {type.Name} is a row through {interfaces}, which has a part another source generator writes.",
                (false, _) => $"{kind} {type.Name} is a row through {interfaces}, which have parts another source generator writes.",
                (true, 1) => $"{kind} {type.Name} has a part another source generator writes, and is a row through {interfaces}, which has one too.",
                (true, _) => $"{kind} {type.Name} has a part another source generator writes, and is a row through {interfaces}, which have parts too.",
            } +
                $" No generator sees what another writes in its ordinary output, so Oahu's generator read {type.Name} without it, and its exporter was " +
                $"written without {unseen}. Declare that part in source, or have that generator write it in its " +
                "post-initialization output, which every generator sees.";
            foreach (var member in comparison.OwnersOf(type.Name))
            {
                member.HasSpecificDiagnostic = true;
                yield return new ModelProblem(ContractRules.UnseenParts, use.Type, message, [member.Location]);
            }
        }

        foreach (var problem in rowErrors.Values)
        {
            foreach (var member in comparison.OwnersOf(problem.Symbol.Name))
            {
                member.HasSpecificDiagnostic = true;
                yield return problem with { Uses = [member.Location] };
            }
        }
    }

    // Each reachable record, union or enum needs a named writer or reader. A generated type can replace
    // the type Oahu saw, leaving a codec for a different type or no codec with the new type's name.
    private static IEnumerable<ModelProblem> ReboundTypes(
        INamedTypeSymbol exporter, ContractModel model,
        ImmutableArray<ContractModelBuilder.TypeUse> types, ContractValues values, ExporterSignature exporterSignature,
        string inputs, WireComparison comparison, CancellationToken cancellationToken)
    {
        // A marked compile item or a recorded input can change in the editor before generation runs again.
        var files = exporterSignature.InputFiles(inputs);
        var candidates = types.Where(use => values.Declares(use.Type) &&
            !use.Type.DeclaringSyntaxReferences.Any(part => exporterSignature.IsInput(part.SyntaxTree, files)))
            .ToDictionary(use => use.Type.Name, use => use.Type, System.StringComparer.Ordinal);
        if (candidates.Count == 0)
            yield break;

        var codecs = exporter.GetTypeMembers(ValueCode.Codecs).FirstOrDefault();
        var referenced = exporter.GetMembers(ExporterEmitter.ReferencedTypes).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue is string names
            ? new HashSet<string>(names.Split(','), System.StringComparer.Ordinal)
            : [];
        var rebound = new Dictionary<string, ITypeSymbol?>(System.StringComparer.Ordinal);
        foreach (var (type, _) in types)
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

        if (!candidates.Keys.Any(rebound.ContainsKey))
            yield break;

        var tokenOnly = ExporterSignature.RecordedSet(ExporterSignature.Recorded(exporter, ExporterSignature.TokenOnlyMethods));
        // A method that still takes the screen token may have gained a separate value parameter in an editor edit.
        tokenOnly.IntersectWith(model.Members.Where(member => member.Value is not null && !member.TakesToken).Select(member => member.Name));
        foreach (var (type, memberName, field) in ChangedWireUses(model, comparison, rebound, tokenOnly, candidates, cancellationToken))
        {
            var codecType = rebound[type.Name];
            var binding = codecType switch
            {
                _ when tokenOnly.Contains(memberName) && field is null => $"was written to pass the screen's cancellation token to {memberName}, but the built method takes {type.ToDisplayString()} as a wire value",
                _ when field is not null => $"was written for a different wire type at {field}, which now uses {type.ToDisplayString()}",
                null => $"has no codec for {type.ToDisplayString()}",
                _ when SymbolEqualityComparer.Default.Equals(codecType, type) => $"was written for {type.ToDisplayString()} from a referenced assembly, but the built contract uses the type of that name in this project",
                _ => $"uses {codecType.ToDisplayString()}, but the built contract uses {type.ToDisplayString()}",
            };
            var member = comparison.Members[memberName];
            member.HasSpecificDiagnostic = true;
            yield return new ModelProblem(ContractRules.UnseenParts, type,
                $"The exporter of {model.NativeName} {binding}. The wire definition at this use differs from the exporter's. " +
                "Declare the type in source, or have its generator write it in " +
                "post-initialization output so Oahu's generator sees it.", [member.Location]);
        }
    }

    // Compare each stream or parameter along fields its exporter actually visits. An added field is diagnosed on the
    // partial record. It cannot make its stream the location for a stale codec used on another stream.
    private static IEnumerable<(INamedTypeSymbol Type, string Member, string? Field)> ChangedWireUses(ContractModel model, WireComparison comparison,
        Dictionary<string, ITypeSymbol?> rebound, HashSet<string> tokenOnly, Dictionary<string, INamedTypeSymbol> candidates,
        CancellationToken cancellationToken)
    {
        var (direct, reachable) = ChangedDefinitions(model, comparison.Before, rebound, cancellationToken);
        foreach (var member in comparison.Members.Values)
        {
            if (member.Before.Streams.IsEmpty && member.Before.Members.FirstOrDefault()?.Value is null && !tokenOnly.Contains(member.Name))
                continue;

            var reportedTypes = new HashSet<string>(System.StringComparer.Ordinal);
            var changed = member.Alias is null ? reachable : direct;
            var aliasedType = member.Alias is null ? null : WireComparison.NamedItem(WireComparison.Root(member.After));
            foreach (var edge in comparison.Edges(member))
            {
                // A use that an alias or a generated base rebound already has that diagnostic.
                if (member.ReportedUses.Contains(edge.Field ?? member.Name) ||
                    WireComparison.NamedItem(edge.After) is not { } name || !candidates.TryGetValue(name, out var type) ||
                    !rebound.ContainsKey(name) || (edge.Before == edge.After && !changed.Contains(name)))
                    continue;

                var changedField = edge.Before != edge.After ? edge.Field : null;
                if (member.Alias is { } alias && changedField is null && (name == aliasedType || name == alias.Definition))
                    continue;

                if (reportedTypes.Add(name))
                    yield return (type, member.Name, changedField);
            }
        }
    }

    // A rebound type changes the wire if its own definition differs, or if a field with the same wire name reaches a
    // different type whose definition differs. Follow only rebound children so an independent change stays on its type.
    private static (HashSet<string> Direct, HashSet<string> Reachable) ChangedDefinitions(ContractModel model, Dictionary<string, NamedTypeModel> before,
        Dictionary<string, ITypeSymbol?> rebound, CancellationToken cancellationToken)
    {
        var changed = new HashSet<string>(System.StringComparer.Ordinal);
        var parents = new Dictionary<string, List<string>>(System.StringComparer.Ordinal);
        foreach (var type in model.Types)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!rebound.ContainsKey(type.Name) || !before.TryGetValue(type.Name, out var oldType))
                continue;

            if (ContractSignature.Line(type) != ContractSignature.Line(oldType))
            {
                changed.Add(type.Name);
                continue;
            }

            foreach (var (_, field) in WireComparison.Fields(type))
            {
                if (WireComparison.NamedItem(field.Type) is not { } child || !rebound.ContainsKey(child))
                    continue;

                if (!parents.TryGetValue(child, out var list))
                    parents.Add(child, list = []);
                list.Add(type.Name);
            }
        }

        var reachable = new HashSet<string>(changed, System.StringComparer.Ordinal);
        var pending = new Queue<string>(changed);
        while (pending.Count > 0)
        {
            if (parents.TryGetValue(pending.Dequeue(), out var list))
            {
                foreach (var parent in list)
                {
                    if (reachable.Add(parent))
                        pending.Enqueue(parent);
                }
            }
        }

        return (changed, reachable);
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

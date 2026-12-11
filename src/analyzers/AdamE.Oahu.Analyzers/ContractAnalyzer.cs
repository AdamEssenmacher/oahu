using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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

    private static readonly DiagnosticDescriptor ReferencedTypesRule = new(
        ContractRules.ReferencedTypes, "Every type a contract's rules read can be read", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor QualifiedNamesRule = new(
        ContractRules.QualifiedNames, "Generated C# can name each type a contract uses", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnseenPartsRule = new(
        ContractRules.UnseenParts, "Oahu's generator sees every part of a type a contract uses", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnseenCaseRule = new(
        ContractRules.UnseenCase, "The exporter includes every union case", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ZeroByteConstructionRule = new(
        ContractRules.ZeroByteConstruction, "A zero-byte record fits the construction budget", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor MinimumWireDepthRule = new(
        ContractRules.MinimumWireDepth, "A contract member has a value within the wire depth limit", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ConvertedFieldRule = new(
        ContractRules.ConvertedField, "A generated field writer applies a user-defined conversion", "{0}", "Contracts", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnseenContractRule = new(
        ContractRules.UnseenContract, "Oahu's generator sees the contract declaration and its attribute", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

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
        UnseenCaseRule,
        MinimumWireDepthRule,
        UnseenContractRule,
        ConvertedFieldRule,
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
            if (core.GetTypeByMetadataName(ExporterEmitter.BaseClass) is { } exporter &&
                core.GetTypeByMetadataName("AdamE.Oahu.Hosting.OahuExporterRegistrationAttribute`1") is { } registration)
            {
                start.RegisterSyntaxNodeAction(context => ExporterLookup.Check(context, exporter, registration), SyntaxKind.IdentifierName);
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
                if (!type.IsRecord && type.TypeKind != TypeKind.Enum && !values.IsContract(type))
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
        foreach (var contract in contracts)
        {
            var (model, problems, types, _, _) = ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: false, cancellationToken);
            read.Add((contract, types));
            foreach (var problem in problems)
                Add(contract, problem);
            if (model is not null)
            {
                foreach (var problem in ExporterOmissions(contract, model, types, values, exporterSignature, options, cancellationToken))
                    Add(contract, problem);
            }

            if (discovered is not null && discovered.Missed(contract, exporterSignature))
            {
                Add(contract, new ModelProblem(ContractRules.UnseenContract, contract,
                    $"Oahu's generator did not see contract {contract.ToDisplayString()}, so it did not write " +
                    $"{NoExporter.Exporter(ContractModelBuilder.NativeName(contract.Name))}. Declare the interface and its [OahuContract] attribute or alias in " +
                    "project source or in the other generator's post-initialization output.", [contract]));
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
            var (on, location, message) = problem.Rule is ContractRules.UnseenParts or ContractRules.UnseenCase or ContractRules.UnseenContract or ContractRules.ConvertedField
                ? PlaceExporterOmission(contract, problem, options)
                : problem.Shown(contract, compilation);
            var owner = Owner(on, contract);
            if (!reported.Add((problem.Rule, location, message)))
                return;

            if (!owned.TryGetValue(owner, out var diagnostics))
                owned.Add(owner, diagnostics = []);
            diagnostics.Add(Diagnostic.Create(Rules[problem.Rule], location, message));
        }
    }

    // A generator can disable every warning in its files. Place an exporter omission on a declaration of the type
    // in a file the package marks as the project's own, through MSBuild, or else on the contract's stream or
    // parameter that first reaches the type, in such a file. Roslyn's compilation has the generated declarations too,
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
    // The exporter is the class the generator writes, as it writes it: of the exporter's name in the contract's
    // namespace, not file-local, an OahuExporter, and marked as generated by Oahu. A class the project declares of that
    // name is another, which can be file-local, in a file of its own, beside the exporter.
    private static IEnumerable<ModelProblem> ExporterOmissions(
        INamedTypeSymbol contract, ContractModel model, ImmutableArray<ContractModelBuilder.TypeUse> types, ContractValues values,
        ExporterSignature exporterSignature, AnalyzerConfigOptionsProvider options, CancellationToken cancellationToken)
    {
        var exporter = contract.ContainingNamespace.GetTypeMembers(NoExporter.Exporter(model.NativeName), 0).FirstOrDefault(type =>
            !type.IsFileLocal &&
            type.BaseType?.ToDisplayString() == ExporterEmitter.BaseClass &&
            type.GetAttributes().Any(GeneratedByOahu));
        if (exporter is null)
            yield break;

        List<ModelProblem> fieldErrors = [];
        var rowErrors = new Dictionary<ISymbol, ModelProblem>(SymbolEqualityComparer.Default);
        if (ExporterSignature.Recorded(exporter, ExporterSignature.Signature) is { Length: > 0 } signature)
        {
            var sameSignature = signature == model.Signature;
            if ((sameSignature ? model : ContractSignature.Parse(signature).Model) is { } original)
            {
                var inputs = GeneratorInputs.Read(exporter);
                var aliasedMembers = new Dictionary<string, string?>(System.StringComparer.Ordinal);
                foreach (var (problem, definition) in exporterSignature.Changed(exporter, contract, model, original, types, values, inputs, sameSignature, cancellationToken))
                {
                    if (problem.Symbol is INamedTypeSymbol)
                    {
                        rowErrors[problem.Symbol] = problem;
                        continue;
                    }

                    fieldErrors.Add(problem);
                    if (SymbolEqualityComparer.Default.Equals(problem.Symbol.ContainingType, contract))
                    {
                        var member = problem.Symbol is IParameterSymbol parameter ? parameter.ContainingSymbol : problem.Symbol;
                        aliasedMembers.Add(member.Name, definition);
                    }
                    yield return problem;
                }
                if (!sameSignature)
                {
                    foreach (var problem in ReboundTypes(contract, exporter, model, original, types, values, exporterSignature, exporterSignature.InputFiles(inputs), aliasedMembers, cancellationToken))
                        yield return problem;
                }
            }
        }

        var entries = exporter.GetMembers(ExporterEmitter.CaseCandidates).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue as string;
        var parts = exporter.GetMembers(PartsRead.Constant).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue as string;
        if (entries is null && parts is null && rowErrors.Count == 0)
            yield break;

        // Each type a contract with a model uses has a name of its own in it, as a rule says.
        var uses = types.ToDictionary(use => use.Type.Name, System.StringComparer.Ordinal);
        if (entries is not null)
        {
            var candidates = new HashSet<string>(entries.Split('\n'), System.StringComparer.Ordinal);
            Compilation? inputs = null;
            foreach (var union in model.Types.Where(type => type.Kind == NamedKind.Union))
            {
                var use = uses[union.Name];
                if (!values.Declares(use.Type))
                    continue;

                foreach (var @case in ContractValues.UnionCases(use.Type))
                {
                    if (values.ReadCaseBase(union.QualifiedName, @case, cancellationToken) is not { } @base)
                        continue;

                    // An ordinary generator can add a global alias. It cannot edit an existing alias target
                    // or add a using directive to one of the project's own files.
                    var couldBeNewAlias = @base.Alias is { GlobalKeyword.RawKind: not 0 } alias && !GeneratorInputs.IsProjectSource(alias.SyntaxTree, options);
                    if (!candidates.Contains(@base.Entry) && !(couldBeNewAlias && candidates.Contains(@base.Declaration)))
                        continue;

                    // Rebind in the current project with only the other inputs the generator saw (including
                    // post-initialization sources). If source edits now make the case visible, regeneration
                    // will include it. A case that still needs ordinary generator output remains an error.
                    inputs ??= exporterSignature.InputsFor(GeneratorInputs.Read(exporter)).Compilation;
                    var rebound = inputs.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(@case));
                    if (rebound is not null && SymbolEqualityComparer.Default.Equals(rebound.BaseType, rebound.ContainingType))
                        continue;

                    yield return new ModelProblem(ContractRules.UnseenCase, use.Type,
                        $"Exporter {ExporterEmitter.ClassName(model)} omits union case {union.Name}.{@case.Name}. " +
                        "Its base did not bind to the union when Oahu generated the exporter. Regenerate the exporter after a source edit. " +
                        "If the case is still missing, name the union directly in the case's base list " +
                        "or make the base name available in source or generator post-initialization output.", [use.Use]);
                }
            }
        }

        var read = parts is null ? null : PartsRead.Read(parts);
        if (read is null && rowErrors.Count == 0)
            yield break;

        var reportedFields = fieldErrors.ToLookup(problem => problem.Symbol.ContainingType, problem => problem.Symbol.Name, SymbolEqualityComparer.Default);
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

        foreach (var problem in rowErrors.Values)
            yield return problem;
    }

    // Each reachable record, union or enum needs a named writer or reader. A generated type can replace
    // the type Oahu saw, leaving a codec for a different type or no codec with the new type's name.
    private static IEnumerable<ModelProblem> ReboundTypes(
        INamedTypeSymbol contract, INamedTypeSymbol exporter, ContractModel model, ContractModel original,
        ImmutableArray<ContractModelBuilder.TypeUse> types, ContractValues values, ExporterSignature exporterSignature,
        HashSet<string> inputs, Dictionary<string, string?> aliasedMembers, CancellationToken cancellationToken)
    {
        // A marked compile item or a recorded input can change in the editor before generation runs again.
        var candidates = types.Where(use => values.Declares(use.Type) &&
            !use.Type.DeclaringSyntaxReferences.Any(part => exporterSignature.IsInput(part.SyntaxTree, inputs))).ToArray();
        if (candidates.Length == 0)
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

        if (!candidates.Any(use => rebound.ContainsKey(use.Type.Name)))
            yield break;

        var tokenOnly = ExporterSignature.RecordedSet(ExporterSignature.Recorded(exporter, ExporterSignature.TokenOnlyMethods));
        // A method that still takes the screen token may have gained a separate value parameter in an editor edit.
        tokenOnly.IntersectWith(model.Members.Where(member => member.Value is not null && !member.TakesToken).Select(member => member.Name));
        var changed = ChangedWireUses(model, original, rebound, tokenOnly, aliasedMembers, cancellationToken);
        foreach (var use in candidates)
        {
            if (!changed.TryGetValue(use.Type.Name, out var at))
                continue;

            var codecType = rebound[use.Type.Name];
            var binding = codecType switch
            {
                _ when tokenOnly.Contains(at.Member) && at.Field is null => $"was written to pass the screen's cancellation token to {at.Member}, but the built method takes {use.Type.ToDisplayString()} as a wire value",
                _ when at.Field is not null => $"was written for a different wire type at {at.Field}, which now uses {use.Type.ToDisplayString()}",
                null => $"has no codec for {use.Type.ToDisplayString()}",
                _ when SymbolEqualityComparer.Default.Equals(codecType, use.Type) => $"was written for {use.Type.ToDisplayString()} from a referenced assembly, but the built contract uses the type of that name in this project",
                _ => $"uses {codecType.ToDisplayString()}, but the built contract uses {use.Type.ToDisplayString()}",
            };
            var member = contract.GetMembers(at.Member).Single(symbol => symbol is IPropertySymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary });
            var location = member is IMethodSymbol method ? method.Parameters[0] : member;
            yield return new ModelProblem(ContractRules.UnseenParts, use.Type,
                $"The exporter of {model.NativeName} {binding}. The wire definition at this use differs from the exporter's. " +
                "Declare the type in source, or have its generator write it in " +
                "post-initialization output so Oahu's generator sees it.", [location]);
        }
    }

    // Compare each stream or parameter along fields its exporter actually visits. An added field is diagnosed on the
    // partial record. It cannot make its stream the location for a stale codec used on another stream.
    private static Dictionary<string, (string Member, string? Field)> ChangedWireUses(ContractModel model, ContractModel original,
        Dictionary<string, ITypeSymbol?> rebound, HashSet<string> tokenOnly, Dictionary<string, string?> aliasedMembers, CancellationToken cancellationToken)
    {
        var before = original.Types.ToDictionary(type => type.Name);
        var after = model.Types.ToDictionary(type => type.Name);
        var (directChanges, reachableChanges) = ChangedDefinitions(model, before, rebound, cancellationToken);
        var locations = new Dictionary<string, (string Member, string? Field)>(System.StringComparer.Ordinal);
        var originalValues = Values(original).ToDictionary(item => item.Member, item => item.Type);
        var visited = new HashSet<string>(System.StringComparer.Ordinal);
        var pending = new Queue<(ValueTypeModel? Before, ValueTypeModel After, string? Field)>();
        // Give independent uses first choice of location before an aliased member visits the same fields.
        foreach (var (member, value) in Values(model).OrderBy(item => aliasedMembers.ContainsKey(item.Member)))
        {
            // A screen token has no wire value. If it rebound, the new payload still belongs to an existing parameter.
            if (!originalValues.TryGetValue(member, out var oldValue) && !tokenOnly.Contains(member))
                continue;

            var aliased = aliasedMembers.TryGetValue(member, out var reportedDefinition);
            var aliasedType = aliased ? NamedItem(value) : null;
            // An alias already explains why this member reaches a different codec. Only independent changes
            // to a field's wire type or a named definition need an additional diagnostic on that member.
            var changed = aliased ? directChanges : reachableChanges;
            pending.Enqueue((oldValue, value, null));
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var edge = pending.Dequeue();
                if (NamedItem(edge.After) is not { } name)
                    continue;

                var changedField = edge.Before != edge.After ? edge.Field : null;
                var alreadyReported = changedField is null && (name == aliasedType || name == reportedDefinition);
                if (!alreadyReported && rebound.ContainsKey(name) &&
                    (edge.Before != edge.After || changed.Contains(name)) && !locations.ContainsKey(name))
                    locations.Add(name, (member, changedField));

                // Where the wire names diverge, the old exporter follows a different codec from here on.
                if (NamedItem(edge.Before) != name || !visited.Add(name))
                    continue;

                var fields = WireFields(before[name]).ToDictionary(item => (item.Case, item.Field.Name), item => item.Field.Type);
                foreach (var (caseName, field) in WireFields(after[name]))
                {
                    if (fields.TryGetValue((caseName, field.Name), out var oldType))
                    {
                        var owner = caseName is null ? name : $"{name}.{caseName}";
                        pending.Enqueue((oldType, field.Type, $"{owner}.{field.Name}"));
                    }
                }
            }
        }

        return locations;

        static IEnumerable<(string Member, ValueTypeModel Type)> Values(ContractModel contract)
        {
            foreach (var stream in contract.Streams)
                yield return (stream.Name, stream.Type);
            foreach (var member in contract.Members)
            {
                if (member.Value is { } parameter)
                    yield return (member.Name, parameter.Type);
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

            foreach (var (_, field) in WireFields(type))
            {
                if (NamedItem(field.Type) is not { } child || !rebound.ContainsKey(child))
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

    private static string? NamedItem(ValueTypeModel? value)
    {
        while (value?.Kind == ValueKind.List)
            value = value.Item;
        return value?.Name;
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

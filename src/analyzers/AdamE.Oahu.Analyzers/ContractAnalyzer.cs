using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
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
        ContractRules.NotGeneric, "A contract is not generic", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor AccessibleRule = new(
        ContractRules.Accessible, "A contract is public or internal", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NoNestedTypesRule = new(
        ContractRules.NoNestedTypes, "A contract declares no nested type", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor OneDeclarationRule = new(
        ContractRules.OneDeclaration, "A contract is one declaration", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor StreamsAndMethodsOnlyRule = new(
        ContractRules.StreamsAndMethodsOnly, "A contract declares streams and methods only", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor StreamShapeRule = new(
        ContractRules.StreamShape, "A stream is a get-only property that is never null", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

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
        ContractRules.NotGenericValues, "A record, a union and a union's case are not generic", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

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
        ContractRules.Rows, "A row is keyed by its positional Key, and a keyed list's row is a row and never null", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NullableReferenceTypesRule = new(
        ContractRules.NullableReferenceTypes, "Nullable reference types are enabled where contracts and values are declared", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor AsciiNamesRule = new(
        ContractRules.AsciiNames, "A name in a contract is ASCII", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NameStartsRule = new(
        ContractRules.NameStarts, "A name in a contract starts with a letter", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor TypeNameCaseRule = new(
        ContractRules.TypeNameCase, "A type's name starts with an upper-case letter", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor CaseNamesRule = new(
        ContractRules.CaseNames, "A case's name is not its union's, a field's of its union or another case's", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NativeNamesRule = new(
        ContractRules.NativeNames, "No two contracts have one native name", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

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
                    owned ??= Index(compilation, values, cancellationToken);
                    return owned.TryGetValue(type, out var diagnostics) ? diagnostics : [];
                }
            }
        });
    }

    // Every problem of every contract in the compilation, as a diagnostic, by the type that owns it, each once. A
    // problem is on what breaks the rule, and is the record's, union's or enum's that is or has it, or else the
    // contract's. A diagnostic can only be on the compilation's own source, so a problem of something outside it, in a
    // referenced assembly or project, is on the nearest use of it in the compilation: the field of a record here, or
    // the contract's stream or parameter.
    private static Dictionary<ISymbol, List<Diagnostic>> Index(
        Compilation compilation, ContractValues values, CancellationToken cancellationToken)
    {
        var owned = new Dictionary<ISymbol, List<Diagnostic>>(SymbolEqualityComparer.Default);
        var reported = new HashSet<(string Rule, Location Location, string Message)>();
        var contracts = compilation.GetSymbolsWithName(static _ => true, SymbolFilter.Type, cancellationToken)
            .OfType<INamedTypeSymbol>().Where(values.IsContract).ToArray();

        // Every contract's native model lands in one generated module, so no two contracts of the compilation have one
        // native name. The model reads one contract, so the clash is found here, and each contract of it owns its
        // diagnostic. The native code generator compares the contracts of an app's assemblies.
        foreach (var group in contracts
            .GroupBy(contract => ContractNames.Key(ContractModelBuilder.NativeName(contract.Name)), System.StringComparer.Ordinal)
            .Where(group => group.Count() > 1))
        {
            var clashing = group.OrderBy(contract => contract.ToDisplayString(), System.StringComparer.Ordinal).ToArray();
            foreach (var contract in clashing)
            {
                var others = string.Join(", ", clashing.Where(other => !SymbolEqualityComparer.Default.Equals(other, contract))
                    .Select(other => other.ToDisplayString()));
                if (!owned.TryGetValue(contract, out var diagnostics))
                    owned.Add(contract, diagnostics = []);
                diagnostics.Add(Diagnostic.Create(NativeNamesRule, contract.Locations.First(location => location.IsInSource),
                    $"Contract {contract.ToDisplayString()} has the native name {ContractModelBuilder.NativeName(contract.Name)}, " +
                    $"and so does {others}, compared ignoring letter case and underscores. Every contract's native model " +
                    "is in one generated module: rename one of the interfaces."));
            }
        }

        foreach (var contract in contracts)
        {
            var (_, problems) = ContractModelBuilder.Build(contract, values, cancellationToken);
            foreach (var problem in problems)
            {
                var (on, location) = problem.Uses.Prepend(problem.Symbol).Append(contract)
                    .Select(symbol => (symbol, Location: symbol.Locations.FirstOrDefault(candidate =>
                        candidate.SourceTree is { } tree && compilation.ContainsSyntaxTree(tree))))
                    .First(candidate => candidate.Location is not null);
                var owner = Owner(on, contract);
                if (!reported.Add((problem.Rule, location!, problem.Message)))
                    continue;

                if (!owned.TryGetValue(owner, out var diagnostics))
                    owned.Add(owner, diagnostics = []);
                diagnostics.Add(Diagnostic.Create(Rules[problem.Rule], location!, problem.Message));
            }
        }

        return owned;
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

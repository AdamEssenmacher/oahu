using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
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
        ContractRules.DerivedRecords, "A contract record derives from no record, except a case from its union, whose parameters it passes on", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor OnePrimaryConstructorRule = new(
        ContractRules.OnePrimaryConstructor, "A contract record has one primary constructor", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NoRequiredMembersRule = new(
        ContractRules.NoRequiredMembers, "A contract record has no required members", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnionsRule = new(
        ContractRules.Unions, "A union is an abstract record with sealed cases declared directly inside it", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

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
        ContractRules.Rows, "A keyed list's row is keyed by its positional Key", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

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
        ContractRules.NativeNames, "No two contracts have one native name", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly ImmutableDictionary<string, DiagnosticDescriptor> Rules = new[]
    {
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

            // A type that several contracts use is checked for each, and its problems are reported once.
            var reported = new ConcurrentDictionary<(string Rule, Location Location, string Message), byte>();
            var contracts = new ConcurrentBag<INamedTypeSymbol>();

            start.RegisterSymbolAction(symbolContext =>
            {
                var type = (INamedTypeSymbol)symbolContext.Symbol;
                if (!values.IsContract(type))
                    return;

                contracts.Add(type);

                var (_, problems) = ContractModelBuilder.Build(type, values, symbolContext.CancellationToken);
                foreach (var problem in problems)
                {
                    // On what breaks the rule; on the contract when that is in a referenced assembly.
                    var location = problem.Symbol.Locations.FirstOrDefault(candidate => candidate.IsInSource) ??
                        type.Locations.First(candidate => candidate.IsInSource);
                    if (reported.TryAdd((problem.Rule, location, problem.Message), 0))
                        symbolContext.ReportDiagnostic(Diagnostic.Create(Rules[problem.Rule], location, problem.Message));
                }
            }, SymbolKind.NamedType);

            // Every contract's native model lands in one generated module. The analyzer compares the contracts of one
            // assembly, and the native code generator those of an app's assemblies.
            start.RegisterCompilationEndAction(end =>
            {
                foreach (var group in contracts
                    .GroupBy(contract => ContractNames.Key(ContractModelBuilder.NativeName(contract.Name)), System.StringComparer.Ordinal)
                    .Where(group => group.Count() > 1))
                {
                    var clashing = group.OrderBy(contract => contract.ToDisplayString(), System.StringComparer.Ordinal).ToArray();
                    foreach (var contract in clashing)
                    {
                        var others = string.Join(", ", clashing.Where(other => !SymbolEqualityComparer.Default.Equals(other, contract))
                            .Select(other => other.ToDisplayString()));
                        end.ReportDiagnostic(Diagnostic.Create(NativeNamesRule, contract.Locations.First(location => location.IsInSource),
                            $"Contract {contract.ToDisplayString()} has the native name {ContractModelBuilder.NativeName(contract.Name)}, " +
                            $"and so does {others}, compared ignoring letter case and underscores. Every contract's native model " +
                            "is in one generated module: rename one of the interfaces."));
                    }
                }
            });
        });
    }
}

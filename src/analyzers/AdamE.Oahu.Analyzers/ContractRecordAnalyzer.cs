using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers;

/// <summary>Checks the accessors and readonly requirement on records reachable from Oahu contracts.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ContractRecordAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor NoSetter = new(
        "OAHU001", "Contract record properties cannot have a setter",
        "Remove the instance setter from contract record property '{0}'",
        "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NoDeclaredInit = new(
        "OAHU002", "Only compiler-generated positional properties can have an init accessor",
        "Remove the declared init accessor from contract record property '{0}'",
        "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ReadonlyRecordStruct = new(
        "OAHU003", "Contract record structs must be readonly",
        "Declare contract record struct '{0}' as readonly",
        "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(NoSetter, NoDeclaredInit, ReadonlyRecordStruct);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(RegisterSymbolAnalysis);
    }

    private static void RegisterSymbolAnalysis(CompilationStartAnalysisContext context)
    {
        var compilation = context.Compilation;
        var values = ContractValues.Create(compilation);
        if (values is null)
            return;

        var gate = new object();
        HashSet<INamedTypeSymbol>? reachableSourceRecords = null;

        context.RegisterSymbolAction(symbolContext =>
        {
            var type = (INamedTypeSymbol)symbolContext.Symbol;
            var cancellationToken = symbolContext.CancellationToken;
            if (type.IsRecord && !type.IsGenericType)
            {
                // Report from the record so document analysis can underline its own members.
                bool? isReachable = null;
                foreach (var (rule, member) in GetViolations(type, cancellationToken))
                {
                    isReachable ??= IsReachable(type, cancellationToken);
                    if (!isReachable.Value)
                        return;

                    var location = member.Locations.First(candidate => candidate.IsInSource);
                    symbolContext.ReportDiagnostic(Diagnostic.Create(rule, location, member.ToDisplayString()));
                }
            }
            else if (values.IsContract(type))
            {
                ReportReferencedRecordViolations(symbolContext, type, values);
            }
        }, SymbolKind.NamedType);

        bool IsReachable(INamedTypeSymbol record, CancellationToken cancellationToken)
        {
            // Build the index only if a source record has a violation. A canceled walk
            // leaves the cache empty so a subsequent analysis can retry.
            lock (gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                reachableSourceRecords ??= FindReachableSourceRecords(compilation, values, cancellationToken);
                return reachableSourceRecords.Contains(record);
            }
        }
    }

    private static void ReportReferencedRecordViolations(SymbolAnalysisContext context, INamedTypeSymbol contract, ContractValues values)
    {
        var members = contract.GetMembers();
        var declarations = contract.DeclaringSyntaxReferences;
        if (declarations.Length == 1)
        {
            ReportFromMembers(members);
            return;
        }

        foreach (var declaration in declarations)
        {
            ReportFromMembers(members.Where(member => member.Locations.Any(location => IsInPart(location, declaration)))
                .ToImmutableArray(), declaration);
        }

        void ReportFromMembers(ImmutableArray<ISymbol> partMembers, SyntaxReference? declaration = null)
        {
            foreach (var (record, consumer) in values.ReachableFrom(partMembers, context.CancellationToken))
            {
                // A record whose fields cannot be read is refused by the contract analyzer, which says why. Its
                // properties cannot be told apart here.
                if (IsDeclaredInCompilation(record, context.Compilation) || ContractValues.Unreadable(record) is not null)
                    continue;

                var location = declaration is null
                    ? contract.Locations.First(candidate => candidate.IsInSource)
                    : consumer.Locations.First(candidate => IsInPart(candidate, declaration));
                foreach (var (rule, member) in GetViolations(record, context.CancellationToken))
                {
                    var messageArgument = member.ToDisplayString();
                    var diagnostic = Diagnostic.Create(rule, location, messageArgument);
                    if (declaration is not null && partMembers.Length > 1 && !IsEffective(diagnostic))
                    {
                        // The shared walk picks one consumer. A pragma at that location can
                        // suppress this rule while another member in the same part still needs it.
                        foreach (var candidate in partMembers)
                        {
                            context.CancellationToken.ThrowIfCancellationRequested();
                            if (SymbolEqualityComparer.Default.Equals(candidate, consumer))
                                continue;

                            var candidateLocation = candidate.Locations.First(memberLocation => IsInPart(memberLocation, declaration));
                            var alternative = Diagnostic.Create(rule, candidateLocation, messageArgument);
                            if (IsEffective(alternative) &&
                                values.ReachableFrom([candidate], context.CancellationToken).Any(item =>
                                    SymbolEqualityComparer.Default.Equals(item.Record, record)))
                            {
                                diagnostic = alternative;
                                break;
                            }
                        }
                    }

                    context.ReportDiagnostic(diagnostic);
                }
            }
        }

        bool IsEffective(Diagnostic diagnostic) =>
            CompilationWithAnalyzers.GetEffectiveDiagnostics(ImmutableArray.Create(diagnostic), context.Compilation)
                .Any(effective => !effective.IsSuppressed);

        static bool IsInPart(Location location, SyntaxReference declaration) =>
            location.SourceTree == declaration.SyntaxTree && declaration.Span.Contains(location.SourceSpan);
    }

    private static HashSet<INamedTypeSymbol> FindReachableSourceRecords(
        Compilation compilation, ContractValues values, CancellationToken cancellationToken)
    {
        var records = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var contracts = compilation.GetSymbolsWithName(static _ => true, SymbolFilter.Type, cancellationToken)
            .OfType<INamedTypeSymbol>().Where(values.IsContract);
        foreach (var contract in contracts)
        {
            foreach (var (record, _) in values.ReachableFrom(contract.GetMembers(), cancellationToken))
            {
                if (IsDeclaredInCompilation(record, compilation))
                    records.Add(record);
            }
        }

        return records;
    }

    private static bool IsDeclaredInCompilation(INamedTypeSymbol record, Compilation compilation) =>
        record.Locations.Any(location => location.SourceTree is { } tree && compilation.ContainsSyntaxTree(tree));

    private static IEnumerable<(DiagnosticDescriptor Rule, ISymbol Member)> GetViolations(
        INamedTypeSymbol record, CancellationToken cancellationToken)
    {
        bool positionalAccessorsAreInitOnly = record.TypeKind != TypeKind.Struct || record.IsReadOnly;
        if (!positionalAccessorsAreInitOnly)
            yield return (ReadonlyRecordStruct, record);

        ImmutableArray<IParameterSymbol> metadataParameters = default;
        foreach (var member in record.GetMembers())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (member is not IPropertySymbol { IsStatic: false, SetMethod: { } setter } property)
                continue;

            // The compiler generates set on a mutable record struct and init on other records.
            // OAHU003 already covers a mutable struct's synthesized setters.
            if (setter.IsInitOnly == positionalAccessorsAreInitOnly &&
                IsPositionalProperty(property, ref metadataParameters, cancellationToken))
                continue;

            yield return (setter.IsInitOnly ? NoDeclaredInit : NoSetter, property);
        }
    }

    private static bool IsPositionalProperty(IPropertySymbol property,
        ref ImmutableArray<IParameterSymbol> metadataParameters, CancellationToken cancellationToken)
    {
        if (!property.DeclaringSyntaxReferences.IsEmpty)
            return property.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken) is ParameterSyntax;

        if (!ContractValues.HasPositionalPropertyShape(property))
            return false;

        // A derived record reuses an inherited concrete positional property. A separate
        // property on the case that hides it must have been declared in the record body.
        for (var parent = property.ContainingType.BaseType; parent is { IsRecord: true }; parent = parent.BaseType)
        {
            if (parent.GetMembers(property.Name).OfType<IPropertySymbol>().FirstOrDefault(inherited =>
                !inherited.IsStatic && inherited.DeclaredAccessibility == Accessibility.Public) is { } inheritedProperty)
            {
                if (!inheritedProperty.IsAbstract || !property.IsOverride)
                    return false;
                break;
            }
        }

        if (metadataParameters.IsDefault)
            metadataParameters = ContractValues.PositionalParameters(property.ContainingType, cancellationToken);

        return metadataParameters.Any(parameter => parameter.Name == property.Name &&
            SymbolEqualityComparer.IncludeNullability.Equals(parameter.Type, property.Type));
    }
}

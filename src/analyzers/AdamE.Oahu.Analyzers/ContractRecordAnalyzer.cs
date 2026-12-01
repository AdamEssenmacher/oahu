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
        context.RegisterCompilationAction(Analyze);
    }

    private static void Analyze(CompilationAnalysisContext context)
    {
        var values = ContractValues.Create(context.Compilation);
        if (values is null)
            return;

        var checkedSource = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        // GetSymbolsWithName enumerates source declarations only, including generated declarations.
        var types = context.Compilation.GetSymbolsWithName(static _ => true, SymbolFilter.Type, context.CancellationToken);
        foreach (var symbol in types)
        {
            if (symbol is not INamedTypeSymbol contract || !values.IsContract(contract))
                continue;

            foreach (var record in values.ReachableFrom(contract, context.CancellationToken))
            {
                // Underline a shared source declaration once. For an external declaration,
                // each consuming contract needs a diagnostic at a location in this compilation.
                Location? externalLocation = null;
                if (record.Locations.Any(location => location.SourceTree is { } tree && context.Compilation.ContainsSyntaxTree(tree)))
                {
                    if (!checkedSource.Add(record))
                        continue;
                }
                else
                {
                    externalLocation = contract.Locations.First(location => location.IsInSource);
                }

                CheckRecord(record, externalLocation, context);
            }
        }
    }

    private static void CheckRecord(INamedTypeSymbol record, Location? externalLocation, CompilationAnalysisContext context)
    {
        if (record.TypeKind == TypeKind.Struct && !record.IsReadOnly)
        {
            // Making the struct readonly also removes its synthesized positional setters.
            Report(ReadonlyRecordStruct, record, externalLocation, context);
            return;
        }

        ImmutableArray<IParameterSymbol> metadataParameters = default;
        foreach (var member in record.GetMembers())
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (member is not IPropertySymbol { IsStatic: false, SetMethod: { } setter } property)
                continue;

            if (!setter.IsInitOnly)
                Report(NoSetter, property, externalLocation, context);
            else if (!IsPositionalProperty(property, ref metadataParameters, context.CancellationToken))
                Report(NoDeclaredInit, property, externalLocation, context);
        }
    }

    private static bool IsPositionalProperty(IPropertySymbol property,
        ref ImmutableArray<IParameterSymbol> metadataParameters, CancellationToken cancellationToken)
    {
        if (!property.DeclaringSyntaxReferences.IsEmpty)
            return property.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken) is ParameterSyntax;

        // A positional auto-property explicitly redeclared with public get/init and its
        // parameter's type is indistinguishable from the generated property in metadata.
        if (property.IsIndexer || !IsPublicGeneratedAccessor(property.GetMethod) ||
            !IsPublicGeneratedAccessor(property.SetMethod))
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

    private static bool IsPublicGeneratedAccessor(IMethodSymbol? accessor) =>
        accessor is { DeclaredAccessibility: Accessibility.Public } && ContractValues.IsCompilerGenerated(accessor);

    private static void Report(DiagnosticDescriptor rule, ISymbol member, Location? externalLocation, CompilationAnalysisContext context)
    {
        var location = externalLocation ?? member.Locations.First(candidate => candidate.IsInSource);
        context.ReportDiagnostic(Diagnostic.Create(rule, location, member.ToDisplayString()));
    }
}

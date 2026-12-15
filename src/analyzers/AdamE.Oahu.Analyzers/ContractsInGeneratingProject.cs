using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers;

/// <summary>
/// A contract declared in a project that generates native code itself: the generator reads the contracts of the
/// assemblies the project references, before the project compiles, so it writes no native model for a contract of the
/// project's own, and that contract's screen fails when it is opened. The rule is the project's, not the contract's, so
/// it does not change whether the contract has a model or an exporter, and a contract that breaks other rules reports
/// them too.
/// </summary>
/// <remarks>
/// AdamE.Oahu.Build's targets say whether the project generates, as the compiler-visible property
/// <c>OahuGeneratesNative</c>, in each build that compiles, a design-time build's too, and in each target framework's
/// build for that framework. A project that does not import those targets has no such property, and generates nothing.
/// What is a contract is what the rest of the analyzer takes for one; each is reported once, on its name in its first
/// declaration in the compilation, a partial one too.
/// </remarks>
internal static class ContractsInGeneratingProject
{
    internal static readonly DiagnosticDescriptor Rule = new(
        "OAHU055", "A project that generates native code declares no contract", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private const string Option = "build_property.OahuGeneratesNative";

    /// <summary>Whether the project being compiled generates native code, as AdamE.Oahu.Build's targets say.</summary>
    internal static bool Generates(AnalyzerConfigOptionsProvider options) =>
        options.GlobalOptions.TryGetValue(Option, out var value) && bool.TryParse(value, out var generates) && generates;

    internal static void Check(ContractValues values, SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (!values.IsContract(type) ||
            type.Locations.FirstOrDefault(location => location.SourceTree is { } tree && context.Compilation.ContainsSyntaxTree(tree)) is not { } location)
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, location,
            $"Contract {type.ToDisplayString()} is declared in a project that generates native code. The generator reads the contracts of the " +
            "assemblies the project references, before the project compiles, so it writes no native model for this one, and its screen fails " +
            "when it is opened. Move the contract to a library that the project references."));
    }
}

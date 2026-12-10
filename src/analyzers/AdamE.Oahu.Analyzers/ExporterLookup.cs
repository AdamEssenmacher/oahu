using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers;

internal static class ExporterLookup
{
    internal static readonly DiagnosticDescriptor Rule = new(
        "OAHU100", "Select the registered contract interface",
        "OahuExporter.Create infers the class '{0}', which has no exporter registration. Specify the contract interface as the type argument.",
        "Hosting", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static void Check(SyntaxNodeAnalysisContext context, INamedTypeSymbol exporter, INamedTypeSymbol registration)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        var name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name as IdentifierNameSyntax,
            IdentifierNameSyntax identifier => identifier,
            _ => null,
        };
        if (name?.Identifier.ValueText != "Create")
            return;

        if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is IMethodSymbol
            { IsStatic: true, Arity: 1, Parameters.Length: 1 } method &&
            method.TypeArguments[0] is INamedTypeSymbol { TypeKind: TypeKind.Class } inferred &&
            SymbolEqualityComparer.Default.Equals(method.ContainingType, exporter) &&
            !HasRegistration(inferred, registration))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, name.GetLocation(), inferred.ToDisplayString()));
        }
    }

    // The public registration attribute also permits a manually registered class.
    private static bool HasRegistration(INamedTypeSymbol inferred, INamedTypeSymbol registration)
    {
        var expected = registration.Construct(inferred);
        foreach (var attribute in inferred.ContainingAssembly.GetAttributes())
        {
            for (var type = attribute.AttributeClass; type is not null; type = type.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(type, expected))
                    return true;
            }
        }

        return false;
    }
}

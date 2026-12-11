using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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
        // An inferred Create is an identifier in both an invocation and a method-group conversion.
        // An explicit Create<TContract> is a GenericName instead.
        var name = (IdentifierNameSyntax)context.Node;
        if (name.Identifier.ValueText != "Create")
            return;

        if (context.SemanticModel.GetSymbolInfo(name, context.CancellationToken).Symbol is IMethodSymbol
            { IsStatic: true, Arity: 1, Parameters.Length: 1 } method &&
            method.TypeArguments[0] is INamedTypeSymbol { TypeKind: TypeKind.Class } inferred &&
            SymbolEqualityComparer.Default.Equals(method.ContainingType, exporter) &&
            !IsOpen(inferred) &&
            !HasRegistration(inferred, registration, context.Compilation, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, name.GetLocation(), inferred.ToDisplayString()));
        }
    }

    private static bool HasRegistration(INamedTypeSymbol inferred, INamedTypeSymbol registration, Compilation compilation,
        CancellationToken cancellationToken)
    {
        foreach (var attribute in inferred.ContainingAssembly.GetAttributes())
        {
            for (var type = attribute.AttributeClass; type is not null; type = type.BaseType)
            {
                // The runtime looks up the exact type. A C# identity conversion also accounts for dynamic/object
                // and tuple element names, which are one type at run time.
                if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, registration) &&
                    compilation.ClassifyCommonConversion(inferred, type.TypeArguments[0]).IsIdentity &&
                    IsEmitted(attribute, cancellationToken))
                    return true;
            }
        }

        return false;
    }

    // A class that names a type parameter of the calling code is known only at run time, as a bare T is.
    private static bool IsOpen(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => true,
        IArrayTypeSymbol array => IsOpen(array.ElementType),
        IPointerTypeSymbol pointer => IsOpen(pointer.PointedAtType),
        IFunctionPointerTypeSymbol function => IsOpen(function.Signature.ReturnType) ||
            function.Signature.Parameters.Any(parameter => IsOpen(parameter.Type)),
        INamedTypeSymbol named => named.TypeArguments.Any(IsOpen) || (named.ContainingType is { } containing && IsOpen(containing)),
        _ => false,
    };

    private static bool IsEmitted(AttributeData attribute, CancellationToken cancellationToken)
    {
        // Metadata only contains attributes that were emitted. In source, any active condition on the attribute
        // class or its bases includes the application, using the symbols in the file that applies it.
        if (attribute.ApplicationSyntaxReference?.SyntaxTree is not { Options: CSharpParseOptions options } tree)
            return true;

        var conditional = false;
        for (var type = attribute.AttributeClass; type is not null; type = type.BaseType)
        {
            foreach (var condition in type.GetAttributes())
            {
                if (condition.AttributeClass?.ToDisplayString() != "System.Diagnostics.ConditionalAttribute" ||
                    condition.ConstructorArguments.Length != 1 || condition.ConstructorArguments[0].Value is not string symbol)
                    continue;

                conditional = true;
                if (IsDefined(tree, options, symbol, cancellationToken))
                    return true;
            }
        }
        return !conditional;
    }

    private static bool IsDefined(SyntaxTree tree, CSharpParseOptions options, string symbol, CancellationToken cancellationToken)
    {
        var defined = options.PreprocessorSymbolNames.Contains(symbol);
        // C# permits #define and #undef only before the first token in a file.
        foreach (var trivia in tree.GetRoot(cancellationToken).GetLeadingTrivia())
        {
            if (trivia.GetStructure() is DefineDirectiveTriviaSyntax { IsActive: true } define && define.Name.ValueText == symbol)
                defined = true;
            else if (trivia.GetStructure() is UndefDirectiveTriviaSyntax { IsActive: true } undef && undef.Name.ValueText == symbol)
                defined = false;
        }
        return defined;
    }
}

using System.Collections.Immutable;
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
        "{0} infers the class '{1}', which has no exporter registration. Specify the contract interface as the type argument.",
        "Hosting", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    // The methods that look up the exporter registered for their type argument, of those the compilation references:
    // OahuExporter.Create, and the test loop's Mount, which calls it.
    internal static ImmutableArray<IMethodSymbol> Methods(Compilation compilation, INamedTypeSymbol exporter)
    {
        var methods = ImmutableArray.CreateBuilder<IMethodSymbol>();
        methods.AddRange(exporter.GetMembers("Create").OfType<IMethodSymbol>()
            .Where(method => method is { IsStatic: true, Arity: 1, Parameters.Length: 1 }));
        if (compilation.GetTypeByMetadataName("AdamE.Oahu.Testing.OahuTestLoop") is { } testLoop)
            methods.AddRange(testLoop.GetMembers("Mount").OfType<IMethodSymbol>().Where(method => method.Arity == 1));
        return methods.ToImmutable();
    }

    internal static void Check(SyntaxNodeAnalysisContext context, ImmutableArray<IMethodSymbol> methods, INamedTypeSymbol registration)
    {
        // An inferred call is an identifier in both an invocation and a method-group conversion. An explicit type
        // argument, as in Create<TContract>, is a GenericName instead.
        var name = (IdentifierNameSyntax)context.Node;
        if (!methods.Any(method => method.Name == name.Identifier.ValueText))
            return;

        if (context.SemanticModel.GetSymbolInfo(name, context.CancellationToken).Symbol is IMethodSymbol { Arity: 1 } method &&
            methods.Contains(method.OriginalDefinition, SymbolEqualityComparer.Default) &&
            method.TypeArguments[0] is INamedTypeSymbol { TypeKind: TypeKind.Class } inferred &&
            !IsOpen(inferred) &&
            !HasRegistration(inferred, registration, context.Compilation, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, name.GetLocation(),
                method.ContainingType.Name + "." + method.Name, inferred.ToDisplayString()));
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

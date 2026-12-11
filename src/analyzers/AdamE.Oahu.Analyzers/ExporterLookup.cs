using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace AdamE.Oahu.Analyzers;

internal static class ExporterLookup
{
    internal static readonly DiagnosticDescriptor Rule = new(
        "OAHU100", "Select the registered contract interface",
        "{0} infers the class '{1}', which has no exporter registration. Specify the contract interface as the type argument.",
        "Hosting", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    // A lookup is a generic method with a type parameter marked as the contract it looks up, by the core's
    // OahuContractLookupAttribute: OahuExporter.Create, the test loop's Mount, and a host's own methods that wrap them.
    // A same-named attribute declared elsewhere is not the marker, and one on a type's type parameter is not read.
    // Each call and each method-group conversion is read from its operation, which holds the method with its type
    // arguments, inferred or written. A method that is not generic is left at that. Which type parameters of a generic
    // method are marked is read once for its definition in the compilation.
    internal sealed class Lookups(INamedTypeSymbol marker, INamedTypeSymbol registration)
    {
        private readonly ConcurrentDictionary<IMethodSymbol, ImmutableArray<int>> _marked = new(SymbolEqualityComparer.Default);

        // A call or method group of an extension method on a receiver holds the method as declared, with every type
        // argument, the one inferred from the receiver included.
        internal void CheckInvocation(OperationAnalysisContext context)
        {
            var invocation = (IInvocationOperation)context.Operation;
            if (invocation.TargetMethod.IsGenericMethod && invocation.Syntax is InvocationExpressionSyntax syntax)
                Check(context, invocation.TargetMethod, syntax.Expression);
        }

        internal void CheckReference(OperationAnalysisContext context)
        {
            var reference = (IMethodReferenceOperation)context.Operation;
            if (reference.Method.IsGenericMethod)
                Check(context, reference.Method, reference.Syntax);
        }

        private void Check(OperationAnalysisContext context, IMethodSymbol method, SyntaxNode expression)
        {
            // An inferred type argument is written as a plain name, Create or OahuExporter.Create; one that is written
            // is a GenericName, as in Create<TContract>.
            if (Name(expression) is not IdentifierNameSyntax name)
                return;

            foreach (var ordinal in Marked(method.OriginalDefinition))
            {
                if (method.TypeArguments[ordinal] is INamedTypeSymbol { TypeKind: TypeKind.Class } inferred &&
                    !IsOpen(inferred) &&
                    !HasRegistration(inferred, registration, context.Compilation, context.CancellationToken))
                {
                    // The method is named by the type that declares it and its own name: for an extension method, its
                    // static class; for a local function, the type it is in; for a member of a generic or nested type,
                    // that type's own name, without type arguments or the types that contain it.
                    context.ReportDiagnostic(Diagnostic.Create(Rule, name.GetLocation(),
                        method.ContainingType.Name + "." + method.Name, inferred.ToDisplayString()));
                }
            }
        }

        private static SimpleNameSyntax? Name(SyntaxNode expression) => expression switch
        {
            SimpleNameSyntax name => name,
            MemberAccessExpressionSyntax access => access.Name,
            MemberBindingExpressionSyntax binding => binding.Name,
            _ => null,
        };

        // A type parameter is marked on the method itself, or on the same ordinal of a method it overrides or an
        // interface method it implements, since C# does not carry the attributes of a type parameter to an override or
        // an implementation. A call or method group never names an explicit implementation, only the interface's
        // method. The compiler merges the attributes of a partial method's two parts.
        private ImmutableArray<int> Marked(IMethodSymbol definition) => _marked.GetOrAdd(definition, ReadMarked);

        private ImmutableArray<int> ReadMarked(IMethodSymbol method)
        {
            var marked = new bool[method.Arity];
            foreach (var source in Declarations(method))
            {
                foreach (var parameter in source.OriginalDefinition.TypeParameters)
                {
                    if (parameter.GetAttributes().Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, marker)))
                        marked[parameter.Ordinal] = true;
                }
            }
            return [.. Enumerable.Range(0, marked.Length).Where(ordinal => marked[ordinal])];
        }

        private static IEnumerable<IMethodSymbol> Declarations(IMethodSymbol method)
        {
            for (var current = method; current is not null; current = current.OverriddenMethod)
            {
                yield return current;
                foreach (var contract in current.ContainingType.AllInterfaces)
                {
                    foreach (var member in contract.GetMembers(current.Name))
                    {
                        if (member is IMethodSymbol candidate && candidate.Arity == current.Arity &&
                            SymbolEqualityComparer.Default.Equals(
                                current.ContainingType.FindImplementationForInterfaceMember(candidate)?.OriginalDefinition,
                                current.OriginalDefinition))
                            yield return candidate;
                    }
                }
            }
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

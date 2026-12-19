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
    // method are marked is read once for its definition in the compilation, and, for each of the receiver's types that
    // is another class or struct than the one that declares the method, once for that type and the definition.
    internal sealed class Lookups(INamedTypeSymbol marker, INamedTypeSymbol registration)
    {
        private readonly ConcurrentDictionary<IMethodSymbol, ImmutableArray<int>> _marked = new(SymbolEqualityComparer.Default);

        private readonly ConcurrentDictionary<(INamedTypeSymbol Receiver, IMethodSymbol Method), ImmutableArray<int>> _markedThrough =
            new(new ReceiverComparer());

        // A call or method group of an extension method on a receiver holds the method as declared, with every type
        // argument, the one inferred from the receiver included. Only a written call is read: an operation that is not
        // implicit, whose syntax is an invocation expression. A call that C# makes for the code, such as a collection
        // initializer's Add, a query clause's method or an interpolated string handler's AppendFormatted, is not.
        internal void CheckInvocation(OperationAnalysisContext context)
        {
            var invocation = (IInvocationOperation)context.Operation;
            if (invocation is { IsImplicit: false, TargetMethod.IsGenericMethod: true, Syntax: InvocationExpressionSyntax syntax } &&
                Inferred(syntax.Expression) is { } name)
                Check(context, invocation.TargetMethod, invocation.Instance?.Type, name.GetLocation());
        }

        internal void CheckReference(OperationAnalysisContext context)
        {
            var reference = (IMethodReferenceOperation)context.Operation;
            if (reference.Method.IsGenericMethod && Inferred(reference.Syntax) is { } name)
                Check(context, reference.Method, reference.Instance?.Type, name.GetLocation());
        }

        // An inferred type argument is written as a plain name, Create or OahuExporter.Create; one that is written is a
        // GenericName, as in Create<TContract>.
        private static IdentifierNameSyntax? Inferred(SyntaxNode expression) => expression switch
        {
            IdentifierNameSyntax name => name,
            MemberAccessExpressionSyntax { Name: IdentifierNameSyntax name } => name,
            MemberBindingExpressionSyntax { Name: IdentifierNameSyntax name } => name,
            _ => null,
        };

        private void Check(OperationAnalysisContext context, IMethodSymbol method, ITypeSymbol? receiver, Location location)
        {
            var definition = method.OriginalDefinition;
            var marked = Marked(definition);
            for (var ordinal = 0; ordinal < method.Arity; ordinal++)
            {
                if (method.TypeArguments[ordinal] is not INamedTypeSymbol { TypeKind: TypeKind.Class } inferred)
                    continue;
                // The receiver's types are read only for a class it infers that the method's own declarations leave
                // unmarked, and only those that are another class or struct than the one that declares the method.
                if (!marked.Contains(ordinal) && !MarkedThroughReceiver(receiver, definition, ordinal))
                    continue;

                if (!IsOpen(inferred) && !HasRegistration(inferred, registration, context.Compilation, context.CancellationToken))
                {
                    // The method is named by the type that declares it and its own name: for an extension method, its
                    // static class, also for a method of an extension block, whose own type has no name; for a local
                    // function, the type it is in; for a member of a generic or nested type, that type's own name,
                    // without type arguments or the types that contain it.
                    var declaring = method.ContainingType is { IsExtension: true, ContainingType: { } container }
                        ? container
                        : method.ContainingType;
                    context.ReportDiagnostic(Diagnostic.Create(Rule, location,
                        declaring.Name + "." + method.Name, inferred.ToDisplayString()));
                }
            }
        }

        // A type parameter is marked on the method itself, or on the same ordinal of a method it overrides or an
        // interface method it implements, since C# does not carry the attributes of a type parameter to an override or
        // an implementation. A call or method group never names an explicit implementation, only the interface's
        // method. The compiler merges the attributes of a partial method's two parts.
        private ImmutableArray<int> Marked(IMethodSymbol definition) => _marked.GetOrAdd(definition, ReadMarked);

        // A method also implements an interface that only a type derived from the one declaring it declares, as with
        // class D : B, IHost, where B's Mount implements IHost's for D. That is read through the receiver's type, once
        // for each receiver type and method definition.
        private ImmutableArray<int> MarkedThrough(INamedTypeSymbol receiver, IMethodSymbol definition) =>
            _markedThrough.GetOrAdd((receiver, definition), key => ReadMarked(key.Method, Implemented(key.Receiver, key.Method)));

        // A receiver is an instance of its type when that is a class or struct. One typed as a type parameter is an
        // instance of every class reached through its constraints, also through a type parameter it is constrained to,
        // and the method's ordinal is marked for it when any of those classes marks it. Each type parameter is read once.
        // The set of those read is made only for a receiver typed as a type parameter. An interface constraint is not
        // read, on purpose: whether the method would implement that interface's method for a class derived from the
        // constraint's class cannot be asked of a type parameter, and signatures are not matched by hand.
        private bool MarkedThroughReceiver(ITypeSymbol? receiver, IMethodSymbol definition, int ordinal,
            HashSet<ITypeParameterSymbol>? visited = null)
        {
            if (receiver is INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct } type)
                return !SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, definition.ContainingType) &&
                    MarkedThrough(type.OriginalDefinition, definition).Contains(ordinal);

            if (receiver is ITypeParameterSymbol parameter &&
                (visited ??= new HashSet<ITypeParameterSymbol>(SymbolEqualityComparer.Default)).Add(parameter))
            {
                foreach (var constraint in parameter.ConstraintTypes)
                {
                    if (MarkedThroughReceiver(constraint, definition, ordinal, visited))
                        return true;
                }
            }
            return false;
        }

        private ImmutableArray<int> ReadMarked(IMethodSymbol method) => ReadMarked(method, Declarations(method));

        private ImmutableArray<int> ReadMarked(IMethodSymbol method, IEnumerable<IMethodSymbol> declarations)
        {
            var marked = new bool[method.Arity];
            var block = BlockArity(method);
            foreach (var source in declarations)
            {
                foreach (var parameter in source.OriginalDefinition.TypeParameters)
                {
                    if (parameter.Ordinal >= block &&
                        parameter.GetAttributes().Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, marker)))
                        marked[parameter.Ordinal] = true;
                }
            }
            return [.. Enumerable.Range(0, marked.Length).Where(ordinal => marked[ordinal])];
        }

        // A method of a C# 14 extension block, called in its static form, is the static method that implements it, in
        // the class that declares the block. It takes the block's type parameters first, with their attributes, and a
        // marker is not read on them. That method is found as the AssociatedExtensionImplementation of a method of one
        // of the class's extension blocks. In the instance form, the method is the block's own, with only its own type
        // parameters.
        private static int BlockArity(IMethodSymbol method)
        {
            if (method is not { IsStatic: true, ContainingType: { IsStatic: true, IsExtension: false } container })
                return 0;

            foreach (var block in container.GetTypeMembers())
            {
                if (!block.IsExtension)
                    continue;
                foreach (var member in block.GetMembers(method.Name))
                {
                    if (member is IMethodSymbol extension &&
                        SymbolEqualityComparer.Default.Equals(extension.AssociatedExtensionImplementation?.OriginalDefinition, method.OriginalDefinition))
                        return block.Arity;
                }
            }
            return 0;
        }

        private static IEnumerable<IMethodSymbol> Declarations(IMethodSymbol method)
        {
            for (var current = method; current is not null; current = current.OverriddenMethod)
            {
                yield return current;
                foreach (var implemented in Implemented(current.ContainingType, current))
                    yield return implemented;
            }
        }

        // The interface methods for which the type's implementation is the method or a method it overrides. A call binds
        // to the most derived override the receiver's type sees, while the interface maps to the virtual method that
        // implements it, as for class Final : Derived, where Derived : Base, IHost takes Base's Mount and Final overrides
        // it. A method declared with new overrides nothing, and is not that slot.
        private static IEnumerable<IMethodSymbol> Implemented(INamedTypeSymbol type, IMethodSymbol method)
        {
            foreach (var contract in type.AllInterfaces)
            {
                foreach (var member in contract.GetMembers(method.Name))
                {
                    if (member is IMethodSymbol candidate && candidate.Arity == method.Arity &&
                        type.FindImplementationForInterfaceMember(candidate) is IMethodSymbol implementation &&
                        Overrides(method, implementation))
                        yield return candidate;
                }
            }
        }

        private static bool Overrides(IMethodSymbol method, IMethodSymbol implementation)
        {
            for (var current = method; current is not null; current = current.OverriddenMethod)
            {
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, implementation.OriginalDefinition))
                    return true;
            }
            return false;
        }

        private sealed class ReceiverComparer : IEqualityComparer<(INamedTypeSymbol Receiver, IMethodSymbol Method)>
        {
            public bool Equals((INamedTypeSymbol Receiver, IMethodSymbol Method) x, (INamedTypeSymbol Receiver, IMethodSymbol Method) y) =>
                SymbolEqualityComparer.Default.Equals(x.Receiver, y.Receiver) && SymbolEqualityComparer.Default.Equals(x.Method, y.Method);

            public int GetHashCode((INamedTypeSymbol Receiver, IMethodSymbol Method) key) =>
                (SymbolEqualityComparer.Default.GetHashCode(key.Receiver) * 31) + SymbolEqualityComparer.Default.GetHashCode(key.Method);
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

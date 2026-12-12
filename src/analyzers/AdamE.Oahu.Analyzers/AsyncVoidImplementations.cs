using System.Collections.Concurrent;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers;

/// <summary>
/// A view model's method that implements a contract's method as <c>async void</c>: its work goes on after the call has
/// returned, and what it throws after its first <c>await</c> is no failure Oahu sees. The rule is the implementation's,
/// not the contract's, so it does not change whether the contract has a model or an exporter.
/// </summary>
internal sealed class AsyncVoidImplementations(ContractValues values)
{
    internal static readonly DiagnosticDescriptor Rule = new(
        "OAHU054", "A contract's method is not implemented as async void", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    // A method that implements the methods of several contracts, or of one contract for several classes that derive
    // from the class that declares it, is reported once.
    private readonly ConcurrentDictionary<IMethodSymbol, bool> _reported = new(SymbolEqualityComparer.Default);

    // The compiler says which method implements each of the contract's methods for the class or struct: one the type
    // declares, implicitly or explicitly, or one it inherits. A call through the contract runs the most derived override
    // of that method the type has, so that override is the one read. Only a method in source says whether it is async, so a
    // type with no async void method of its own or of a base class in source has none to report, and is not read further.
    internal void Check(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct) || !HasAsyncVoid(type))
            return;

        foreach (var contract in type.AllInterfaces.Where(values.IsContract))
        {
            foreach (var member in contract.GetMembers().OfType<IMethodSymbol>())
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                if (member.MethodKind != MethodKind.Ordinary || !member.ReturnsVoid ||
                    type.FindImplementationForInterfaceMember(member) is not IMethodSymbol found)
                    continue;

                // A partial method is async in the part with its body.
                var implementation = Called(type, found).OriginalDefinition;
                implementation = implementation.PartialImplementationPart ?? implementation;
                // An implementation of a void method returns void.
                if (!implementation.IsAsync ||
                    implementation.Locations.FirstOrDefault(location => location.SourceTree is { } tree && context.Compilation.ContainsSyntaxTree(tree))
                        is not { } location || !_reported.TryAdd(implementation, true))
                    continue;

                context.ReportDiagnostic(Diagnostic.Create(Rule, location,
                    $"Method {member.Name} of {implementation.ContainingType.ToDisplayString()} implements contract method " +
                    $"{contract.ToDisplayString()}.{member.Name} as async void. Its work goes on after the call returns, and what it " +
                    "throws after its first await is not a failure Oahu sees. Declare the contract's method Task, or do the work without await."));
            }
        }
    }

    // The method of the type or a base class that overrides the implementation, nearest the type, or the implementation
    // itself. A method declared with new overrides nothing, and is not the one a call through the contract runs.
    private static IMethodSymbol Called(INamedTypeSymbol type, IMethodSymbol implementation)
    {
        if (!implementation.IsVirtual && !implementation.IsAbstract && !implementation.IsOverride)
            return implementation;

        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var method in current.GetMembers(implementation.Name).OfType<IMethodSymbol>())
            {
                for (var overridden = method; overridden is not null; overridden = overridden.OverriddenMethod)
                {
                    if (SymbolEqualityComparer.Default.Equals(overridden.OriginalDefinition, implementation.OriginalDefinition))
                        return method;
                }
            }
        }
        return implementation;
    }

    private static bool HasAsyncVoid(INamedTypeSymbol type)
    {
        // A type of a referenced assembly does not say whether its methods are async, and its base types are such types too.
        for (var current = type; current is { DeclaringSyntaxReferences.Length: > 0 }; current = current.BaseType)
        {
            if (current.GetMembers().OfType<IMethodSymbol>().Any(method => (method.PartialImplementationPart ?? method) is { IsAsync: true, ReturnsVoid: true }))
                return true;
        }
        return false;
    }
}

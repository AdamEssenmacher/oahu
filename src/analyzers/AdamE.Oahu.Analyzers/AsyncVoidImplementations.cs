using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers;

/// <summary>
/// A view model's method that implements a contract's method as <c>async void</c>: its work goes on after the call has
/// returned, and what it throws after its first <c>await</c> is no failure Oahu sees. The rule is the implementation's,
/// not the contract's, so it does not change whether the contract has a model or an exporter.
/// </summary>
/// <remarks>
/// Each diagnostic is the type's whose action reports it, and is in that type's own declaration, so the analysis of a
/// document, which an editor runs while it is open, reports what is in that document, whichever type is read first. For
/// a class, struct or interface T and each void method M of a contract T implements, the method a call through M runs
/// on T is declared by a type D:
/// <list type="number">
/// <item>D is T: reported on the method's name.</item>
/// <item>D, or T's base class, is another type that runs the same method for M: nothing here, as that type reports it.
/// A class that lists the contract again, taking the method its base class already runs for it, reports nothing.</item>
/// <item>Neither does, as for a class that takes the method from a base class that does not implement the contract:
/// reported on T's name, where the method becomes the contract's implementation, once for each class that so takes it,
/// and not for the classes that derive from it.</item>
/// </list>
/// Only a method declared in the project being built is examined: one of a referenced assembly or project is not, as
/// its own project reports it where it implements the contract there.
/// </remarks>
internal sealed class AsyncVoidImplementations(ContractValues values)
{
    internal static readonly DiagnosticDescriptor Rule = new(
        "OAHU054", "A contract's method is not implemented as async void", "{0}", "Contracts", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private const string Consequence =
        " Its work goes on after the call returns, and what it throws after its first await is not a failure Oahu sees. " +
        "Declare the contract's method Task, or do the work without await.";

    internal void Check(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var assembly = context.Compilation.Assembly;
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct or TypeKind.Interface) || !HasAsyncVoid(type, assembly))
            return;

        // A method that implements the methods of several contracts is reported once, naming the first of them by the
        // contract's full name and then the method's name, so that each build names the same one.
        var found = new Dictionary<IMethodSymbol, (string Contract, string Member, bool Here)>(SymbolEqualityComparer.Default);
        foreach (var contract in type.AllInterfaces.Where(values.IsContract))
        {
            var contractName = contract.ToDisplayString();
            foreach (var member in contract.GetMembers().OfType<IMethodSymbol>())
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                if (member.MethodKind != MethodKind.Ordinary || !member.ReturnsVoid ||
                    Runs(type, member) is not { IsAsync: true } method ||
                    !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, assembly))
                    continue;

                var declaring = method.ContainingType;
                var here = SymbolEqualityComparer.Default.Equals(declaring, type.OriginalDefinition);
                // A type that the method comes from, its base class or the interface that declares it, and that runs it
                // for the contract's method already, reports it, so this type does not.
                if ((!here && SymbolEqualityComparer.Default.Equals(Runs(declaring, member), method)) ||
                    (type.BaseType is { } baseType && SymbolEqualityComparer.Default.Equals(Runs(baseType, member), method)))
                    continue;

                if (!found.TryGetValue(method, out var first) ||
                    (System.StringComparer.Ordinal.Compare(contractName, first.Contract) is var order &&
                     (order < 0 || (order == 0 && System.StringComparer.Ordinal.Compare(member.Name, first.Member) < 0))))
                    found[method] = (contractName, member.Name, here);
            }
        }

        foreach (var pair in found)
        {
            var (method, (contract, member, here)) = (pair.Key, pair.Value);
            context.ReportDiagnostic(here
                ? Diagnostic.Create(Rule, method.Locations[0],
                    $"Method {member} of {type.ToDisplayString()} implements contract method {contract}.{member} as async void." + Consequence)
                : Diagnostic.Create(Rule, FirstDeclaration(type, context.Compilation),
                    $"{Kind(type)} {type.ToDisplayString()} implements contract method {contract}.{member} with " +
                    $"{method.ContainingType.ToDisplayString()}.{method.Name}, which is async void." + Consequence));
        }
    }

    // The method a call through the contract's method runs on the type, as its definition, in the part with its body for
    // a partial method: the implementation the compiler finds, or the type's most derived override of it.
    private static IMethodSymbol? Runs(INamedTypeSymbol type, IMethodSymbol member)
    {
        if (type.FindImplementationForInterfaceMember(member) is not IMethodSymbol implementation)
            return null;
        var method = Called(type, implementation).OriginalDefinition;
        return method.PartialImplementationPart ?? method;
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

    // Whether the type or a base class, declared in the project being built, has an async void method. A method the type
    // reports is one of these: its own, or a base class's that it takes for a contract. A method of an interface it
    // implements is the interface's to report, as the interface runs it for the contract too.
    private static bool HasAsyncVoid(INamedTypeSymbol type, IAssemblySymbol assembly) =>
        Bases(type).Any(current =>
            SymbolEqualityComparer.Default.Equals(current.ContainingAssembly, assembly) &&
            current.GetMembers().OfType<IMethodSymbol>().Any(method => (method.PartialImplementationPart ?? method) is { IsAsync: true, ReturnsVoid: true }));

    private static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            yield return current;
    }

    // The name in the type's first declaration in the compilation's order of files.
    private static Location FirstDeclaration(INamedTypeSymbol type, Compilation compilation)
    {
        var trees = compilation.SyntaxTrees.Select((tree, index) => (tree, index)).ToDictionary(pair => pair.tree, pair => pair.index);
        return type.Locations
            .Where(location => location.SourceTree is { } tree && trees.ContainsKey(tree))
            .OrderBy(location => trees[location.SourceTree!]).ThenBy(location => location.SourceSpan.Start)
            .First();
    }

    private static string Kind(INamedTypeSymbol type) => type.TypeKind switch
    {
        TypeKind.Struct => "Struct",
        TypeKind.Interface => "Interface",
        _ => "Class",
    };
}

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// A contract's closure, read before its rules are: every type named in every position the rules read, on every
/// declaration they reach from the contract. A contract whose closure holds a type that cannot be found is unknown: it
/// has no model, and no rule reads it.
/// </summary>
internal sealed partial class ContractModelBuilder
{
    /// <summary>
    /// A type of a contract's closure that cannot be found, the symbol whose declaration writes it, and how the contract
    /// reaches that symbol: the nearest use first, and the contract's own stream or parameter last.
    /// </summary>
    private readonly record struct Unfound(ITypeSymbol Type, ISymbol Where, IEnumerable<ISymbol> Uses);

    /// <summary>
    /// Walks a contract's closure once, and gives each type in it that cannot be found, where it is first written. The
    /// positions are those the rules read:
    /// <list type="bullet">
    /// <item>the contract's streams, its methods' return types and parameters, and the interfaces it extends;</item>
    /// <item>of each record, union and case reached: what it derives from and implements, and what those derive from and
    /// implement in turn; the parameters of each of its constructors, its fields among them; and of a union, the type
    /// each of its nested types derives from, and each case;</item>
    /// <item>inside each of those types, its type arguments, its containing types, and an array's or pointer's element.</item>
    /// </list>
    /// A declaration is walked once, however many uses reach it, so each type that cannot be found is given once for
    /// each declaration that writes it. A type parameter is no type that cannot be found: OAHU004, OAHU017 or OAHU023
    /// refuses what declares it.
    /// </summary>
    private sealed class ClosureWalk
    {
        private readonly ContractValues _values;
        private readonly CancellationToken _cancellationToken;
        private readonly List<Unfound> _unfound = [];

        // Each declaration walked, with the symbol it was first reached through and the declaration that symbol is in,
        // or null for the contract's own. The contract is not one of them.
        private readonly Dictionary<INamedTypeSymbol, (ISymbol Through, INamedTypeSymbol? From)> _reached =
            new(SymbolEqualityComparer.Default);

        // The declarations reached and not yet walked, in the order they were reached.
        private readonly Queue<INamedTypeSymbol> _waiting = new();

        private ClosureWalk(ContractValues values, CancellationToken cancellationToken)
        {
            _values = values;
            _cancellationToken = cancellationToken;
        }

        internal static List<Unfound> Of(INamedTypeSymbol contract, ContractValues values, CancellationToken cancellationToken)
        {
            var closure = new ClosureWalk(values, cancellationToken);
            closure.Walk(contract);
            return closure._unfound;
        }

        private void Walk(INamedTypeSymbol contract)
        {
            foreach (var extended in contract.Interfaces)
                Use(extended, contract, null);

            foreach (var member in contract.GetMembers())
            {
                switch (member)
                {
                    // An indexer, and a property with no getter, is refused for that alone, and its type is not read.
                    case IPropertySymbol { IsIndexer: false, GetMethod: not null } property:
                        Use(property.Type, property, null);
                        break;
                    case IMethodSymbol { MethodKind: MethodKind.Ordinary } method:
                        Use(method.ReturnType, method, null);
                        foreach (var parameter in method.Parameters)
                            Use(parameter.Type, parameter, null);
                        break;
                }
            }

            while (_waiting.Count > 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                Declaration(_waiting.Dequeue());
            }
        }

        // A record, a union, a case or an interface one of them implements, which writes the types it is made of.
        private void Declaration(INamedTypeSymbol type)
        {
            if (type.TypeKind != TypeKind.Interface && type.BaseType is { } baseType)
                Shape(baseType, type);

            foreach (var implemented in type.Interfaces)
                Shape(implemented, type);

            if (type.TypeKind == TypeKind.Interface)
                return;

            // A record's fields are the parameters of one of its constructors, which a compiled assembly shows too.
            foreach (var constructor in type.InstanceConstructors)
            {
                foreach (var parameter in constructor.Parameters)
                    Use(parameter.Type, parameter, type);
            }

            if (!type.IsAbstract)
                return;

            // A union's nested type is its case when it derives from it, and may be one when what it derives from cannot
            // be found.
            foreach (var nested in type.GetTypeMembers())
            {
                if (SymbolEqualityComparer.Default.Equals(nested.BaseType, type))
                    Reach(nested, type, type);
                else if (nested.BaseType is { TypeKind: TypeKind.Error } unfound)
                    Use(unfound, nested, type);
            }
        }

        // What a declaration derives from or implements: a type inside it, and, when it is an interface or a record, a
        // declaration of its own. A record derives from a record, or from object or ValueType, whose shape no rule reads.
        private void Shape(INamedTypeSymbol shape, INamedTypeSymbol declaration)
        {
            Use(shape, declaration, declaration);
            if (shape.TypeKind == TypeKind.Interface)
                Reach(shape, declaration, declaration);
        }

        // A type in a position of a declaration: written by where, in from, or in the contract itself when from is null.
        private void Use(ITypeSymbol type, ISymbol where, INamedTypeSymbol? from)
        {
            switch (type)
            {
                case IArrayTypeSymbol array:
                    Use(array.ElementType, where, from);
                    break;
                case IPointerTypeSymbol pointer:
                    Use(pointer.PointedAtType, where, from);
                    break;
                case IFunctionPointerTypeSymbol function:
                    Use(function.Signature.ReturnType, where, from);
                    foreach (var parameter in function.Signature.Parameters)
                        Use(parameter.Type, where, from);
                    break;
                case INamedTypeSymbol named:
                    if (named.TypeKind == TypeKind.Error)
                        _unfound.Add(new Unfound(named, where, Way(from)));

                    foreach (var argument in named.TypeArguments)
                        Use(argument, where, from);
                    if (named.ContainingType is { } outer)
                        Use(outer, where, from);

                    if (named.TypeKind != TypeKind.Error && _values.IsRecord(named, _cancellationToken))
                        Reach(named, where, from);
                    break;
            }
        }

        private void Reach(INamedTypeSymbol type, ISymbol through, INamedTypeSymbol? from)
        {
            if (_reached.ContainsKey(type))
                return;

            _reached.Add(type, (through, from));
            _waiting.Enqueue(type);
        }

        // How the contract reaches a declaration: what it was first reached through, then what reached the declaration
        // that is in, and so on to the contract's own stream or parameter. Found when it is asked for.
        private IEnumerable<ISymbol> Way(INamedTypeSymbol? type)
        {
            while (type is not null)
            {
                (var through, type) = _reached[type];
                yield return through;
            }
        }
    }

    // A contract whose closure holds a type that cannot be found has no model, and no rule reads it: what it would
    // conclude of that type is not known. A type written in the compilation's own source is the compiler's to report.
    // One written in a referenced assembly or project is not, as a field of a record there whose type is in an assembly
    // the compilation does not reference: the compiler reports nothing of it here, so it is OAHU045, once for each such
    // type, at the contract's first use of it. Gives those problems, and the names of the types the compiler reports.
    private static (ImmutableArray<ModelProblem> Problems, ImmutableArray<string> Unfound) Unknown(
        List<Unfound> unfound, ContractValues values)
    {
        var problems = ImmutableArray.CreateBuilder<ModelProblem>();
        var names = new List<string>();
        var given = new HashSet<(string, string?)>();
        foreach (var (type, where, uses) in unfound)
        {
            var shown = type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
            var declaring = type.ContainingAssembly;
            if (values.Declares(where))
            {
                if (!names.Contains(shown))
                    names.Add(shown);
                continue;
            }

            if (!given.Add((shown, declaring?.Identity.ToString())))
                continue;

            // The type may not be found in the source of the project that uses it, which then does not compile, or the
            // assembly it is expected in may be missing, or referenced in a version that does not declare it.
            problems.Add(new ModelProblem(ContractRules.ReferencedTypes, where,
                declaring is not null && SymbolEqualityComparer.Default.Equals(declaring, where.ContainingAssembly)
                    ? $"{shown} cannot be found in the project {declaring.Name}, which uses it, so what it is cannot be " +
                      $"read. {declaring.Name} does not compile, and its own errors say why: the type may be a value once " +
                      "it can be read."
                    : declaring is not null && values.References(declaring)
                        ? $"{shown} is not in the assembly {declaring.Name} that the compilation references, so what it is " +
                          $"cannot be read. Reference a version of {declaring.Name} that declares it, as the assembly that " +
                          "uses it was built against: the type may be a value once it can be read."
                        : $"{shown} is declared in {(declaring is not null ? $"the assembly {declaring.Name}" : "an assembly")}, " +
                          "which the compilation does not reference, so what it is cannot be read. Reference that assembly " +
                          "from the contract's project: the type may be a value once it can be read.",
                uses));
        }

        return (problems.ToImmutable(), names.ToImmutableArray());
    }

    // Whether a type cannot be found, or has inside it one that cannot be: the rules never read such a type, as the
    // closure leaves no contract with one. Each place the rules read a type asks here (Meet), so that a position the
    // closure misses leaves the contract with no model rather than a rule's conclusion about the type, and a test finds it.
    private static bool HasUnfound(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => HasUnfound(array.ElementType),
        IPointerTypeSymbol pointer => HasUnfound(pointer.PointedAtType),
        IFunctionPointerTypeSymbol function => HasUnfound(function.Signature.ReturnType) ||
            function.Signature.Parameters.Any(parameter => HasUnfound(parameter.Type)),
        INamedTypeSymbol named => named.TypeKind == TypeKind.Error || named.TypeArguments.Any(HasUnfound) ||
            (named.ContainingType is { } outer && HasUnfound(outer)),
        _ => false,
    };
}

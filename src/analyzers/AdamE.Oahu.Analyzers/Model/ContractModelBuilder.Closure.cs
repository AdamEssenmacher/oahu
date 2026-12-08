using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// What the rules met that cannot be found. Each place a rule reads a type, it reads it through Meet: a contract whose
/// rules met a type that cannot be found has no model, and none of its other problems is reported, since what a rule
/// concluded may depend on what that type would have been.
/// </summary>
internal sealed partial class ContractModelBuilder
{
    /// <summary>
    /// A type that cannot be found, the symbol whose rule read it, and the symbol whose declaration names the type: the
    /// same one for a type written on it, as a stream's, a parameter's, a field's or a base's, and another for what a
    /// type inherits, as a base's base or an interface an interface extends.
    /// </summary>
    private readonly record struct Unfound(ITypeSymbol Type, ISymbol Where, ISymbol Writer);

    // A contract whose rules met a type that cannot be found has no model: what they would conclude of it is not known.
    // One written by a declaration the compilation declares is the compiler's to report: the compiler binds the name,
    // and says why it cannot, as it does for one behind an extern alias that nothing defines, which Roslyn puts in an
    // assembly of its own. No rule reads where the compilation's own type reaches a referenced declaration, as a generic
    // record's fields or an interface's type arguments, so a type in the compilation's own assembly is always written
    // by one it declares. Any other is written by a referenced assembly or project, as a field of a record there whose
    // type is in an assembly the compilation does not reference: the compiler reports nothing of it here, so it is
    // OAHU045, once for each such type, at the contract's first use of it, in words about what writes it. Gives those
    // problems, and the names of the types the compiler reports.
    private (ImmutableArray<ModelProblem> Problems, ImmutableArray<string> Unfound) Unknown(ContractValues values)
    {
        var problems = ImmutableArray.CreateBuilder<ModelProblem>();
        var names = new List<string>();
        var given = new HashSet<(string, string?)>();
        foreach (var (type, where, writer) in _unfound)
        {
            var shown = type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
            var declaring = type.ContainingAssembly;
            if (values.Declares(writer))
            {
                if (!names.Contains(shown))
                    names.Add(shown);
                continue;
            }

            if (!given.Add((shown, declaring?.Identity.ToString())))
                continue;

            // The type may not be found in the source of the project that writes it, which then does not compile, or the
            // assembly it is expected in may be missing, or referenced in a version that does not declare it.
            var project = writer.ContainingAssembly;
            problems.Add(new ModelProblem(ContractRules.ReferencedTypes, where,
                declaring is not null && NotCompiled(declaring, writer)
                    ? $"{shown} cannot be found in the project {project.Name}, which uses it, so what it is cannot be " +
                      $"read. {project.Name} does not compile, and its own errors say why: the type may be a value once " +
                      "it can be read."
                    : declaring is not null && values.References(declaring)
                        ? $"{shown} is not in the assembly {declaring.Name} that the compilation references, so what it is " +
                          $"cannot be read. Reference a version of {declaring.Name} that declares it, as the assembly that " +
                          "uses it was built against: the type may be a value once it can be read."
                        : $"{shown} is declared in {(declaring is not null ? $"the assembly {declaring.Name}" : "an assembly")}, " +
                          "which the compilation does not reference, so what it is cannot be read. Reference that assembly " +
                          "from the contract's project: the type may be a value once it can be read.",
                Uses(where)));
        }

        return (problems.ToImmutable(), names.ToImmutableArray());
    }

    // Whether the project that writes a type could not bind it in its own source. A type its own source cannot find is
    // in its own assembly. A project expects any other type in an assembly it references, so one in an assembly of a
    // name it does not reference was never one it expected: Roslyn puts a type behind an extern alias that nothing
    // defines in an assembly of its own, with a new name each time. Only a project's own source is asked: a compiled
    // assembly's type forwarded to an assembly it does not reference is still that assembly's.
    private static bool NotCompiled(IAssemblySymbol declaring, ISymbol writer) =>
        SymbolEqualityComparer.Default.Equals(declaring, writer.ContainingAssembly) ||
        (!writer.DeclaringSyntaxReferences.IsEmpty && writer.ContainingAssembly is { } project &&
            !project.Modules.Any(module => module.ReferencedAssemblies.Any(identity => identity.Name == declaring.Name)));

    // The types that cannot be found that a type is or has inside it: as an array's or a pointer's element, in a function
    // pointer's signature, as a type argument, or in a type it is nested in. Of a type that cannot be found, nothing more
    // is read: what it is said to be nested in is only where it was looked for, and its type arguments are named once
    // it is found. A type parameter is none: OAHU004, OAHU017 or OAHU023 refuses what declares it.
    private static IEnumerable<ITypeSymbol> UnfoundIn(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => UnfoundIn(array.ElementType),
        IPointerTypeSymbol pointer => UnfoundIn(pointer.PointedAtType),
        IFunctionPointerTypeSymbol function => UnfoundIn(function.Signature.ReturnType)
            .Concat(function.Signature.Parameters.SelectMany(parameter => UnfoundIn(parameter.Type))),
        INamedTypeSymbol { TypeKind: TypeKind.Error } unfound => [unfound],
        INamedTypeSymbol named => named.TypeArguments.SelectMany(UnfoundIn)
            .Concat(named.ContainingType is { } outer ? UnfoundIn(outer) : []),
        _ => [],
    };
}

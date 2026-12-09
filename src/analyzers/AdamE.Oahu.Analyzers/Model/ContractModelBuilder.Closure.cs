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
    // One written by a declaration in the compilation's source is the compiler's to report: the compiler binds the name,
    // and says why it cannot, as it does for one behind an extern alias that nothing defines, which Roslyn puts in an
    // assembly of its own. No rule reads where the compilation's own type reaches a referenced declaration, as a generic
    // record's fields or an interface's type arguments, so a type in the compilation's own assembly is always written
    // by one it declares. Any other is written by a referenced assembly or project, or by a module linked into the
    // compilation's assembly, which was compiled on its own, as a field of a record there whose type is in an assembly
    // the compilation does not reference: the compiler reports nothing of it here, so it is OAHU045, once for each such
    // type, at the contract's first use of it, naming what writes it: the assembly, or a linked module, which the
    // compilation's assembly would not name. Gives those problems, the names of the types the compiler reports, and
    // the declarations that write them, where the compiler reports them.
    private (ImmutableArray<ModelProblem> Problems, ImmutableArray<string> Unfound, ImmutableArray<ISymbol> Writers) Unknown(ContractValues values)
    {
        var problems = ImmutableArray.CreateBuilder<ModelProblem>();
        var names = new List<string>();
        var writers = ImmutableArray.CreateBuilder<ISymbol>();
        var given = new HashSet<(string, string?, bool)>();
        foreach (var (type, where, writer) in _unfound)
        {
            var shown = type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
            var declaring = type.ContainingAssembly;
            if (values.Compiles(writer))
            {
                writers.Add(writer);
                if (!IsOmitted(type) && !names.Contains(shown))
                    names.Add(shown);
                continue;
            }

            // An omitted type argument stands for its type parameter's name and has no assembly: what tells one from
            // another is the declaration that omits it, each its own fix.
            if (!given.Add((shown, IsOmitted(type) ? $"{writer.ContainingAssembly?.Identity} {writer.ToDisplayString()}" : declaring?.Identity.ToString(), IsOmitted(type))))
                continue;

            // The message gives what the compiler gives, and no guess at the cause: the type, the assembly that uses it,
            // and where the compiler looked for it, or that it found it ambiguous or inaccessible there, which is that
            // assembly's own error. Then every fix that can apply, as CS0012 names the assembly to reference.
            var user = values.Declares(writer) ? writer.ContainingModule.Name : writer.ContainingAssembly?.Name ?? "the assembly that uses it";
            if (IsOmitted(type))
            {
                // What stands for an omitted type argument is no type to reference: the declaration that omits it is
                // the error of the assembly that uses it, which is reported there.
                problems.Add(new ModelProblem(ContractRules.ReferencedTypes, where,
                    $"{user} leaves out a type argument here, for the type parameter {shown}, so the type cannot be read, " +
                    $"and {user} does not compile. Supply the type argument in {user}: the type may be a value once it " +
                    "can be read.",
                    Uses(where)));
                continue;
            }

            var why = type is IErrorTypeSymbol { CandidateReason: CandidateReason.Ambiguous } ? $"it is ambiguous in {user}"
                : type is IErrorTypeSymbol { CandidateReason: CandidateReason.Inaccessible } ? $"it is inaccessible in {user}"
                : null;
            problems.Add(new ModelProblem(ContractRules.ReferencedTypes, where,
                why is not null
                    ? $"{shown}, which {user} uses here, cannot be read: {why}. Fix the errors of {user}: the type may be a " +
                      "value once it can be read."
                    : $"{shown}, which {user} uses here, cannot be read: " +
                      (declaring is not null
                          ? $"the compiler looked for it in the assembly {declaring.Name}. Reference that assembly from "
                          : "the compiler found no assembly for it. Reference its assembly from ") +
                      $"the contract's project, in a version that declares the type, as {user} was built against, or fix the " +
                      $"errors of {user} if it does not compile: the type may be a value once it can be read.",
                Uses(where)));
        }

        return (problems.ToImmutable(), names.ToImmutableArray(), writers.ToImmutable());
    }

    // Whether a type is what the compiler puts where a type argument is omitted, as in IOahuState<>, which is CS7003
    // where it is written, and named as the type parameter it stands for: it is no type, and no other generator can
    // write it, so it is the compiler's alone and its name is not one of a type that could not be read. Of the types
    // that cannot be found, it alone is in no namespace or type.
    private static bool IsOmitted(ITypeSymbol type) => type is IErrorTypeSymbol { ContainingSymbol: null };

    // The types that cannot be found that a type is or has inside it: as an array's or a pointer's element, in a function
    // pointer's signature, as a type argument, or in a type it is nested in. Of a type that cannot be found, nothing more
    // is read: what it is said to be nested in is only where it was looked for, and its type arguments are named once
    // it is found. A type parameter is none: OAHU004, OAHU017 or OAHU023 refuses what declares it.
    internal static IEnumerable<ITypeSymbol> UnfoundIn(ITypeSymbol type) => type switch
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

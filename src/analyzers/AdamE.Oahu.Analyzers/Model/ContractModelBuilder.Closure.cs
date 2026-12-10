using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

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
        var given = new HashSet<object>();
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

            if (!given.Add(Cause(type, writer, values)))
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

            var why = (type as IErrorTypeSymbol)?.CandidateReason switch
            {
                null or CandidateReason.None => null,
                CandidateReason.Ambiguous => $"it is ambiguous in {user}",
                CandidateReason.Inaccessible => $"it is inaccessible in {user}",
                CandidateReason.WrongArity => $"{user} gives it a number of type arguments it does not take",
                CandidateReason.NotATypeOrNamespace => $"what {user} names there is not a type",
                _ => $"{user} names something there that is not a type it can use",
            };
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

    // What tells one cause from another, where the contract's compilation does not check it. A type that cannot be found
    // is one cause in each assembly it is looked for in: one fix, a reference or a declaration, gives it to every
    // declaration that uses it. A type the referenced assembly's own compiler refused where it is written, as an omitted
    // type argument, or a name that is ambiguous, inaccessible, of another arity or no type, is that compiler's error
    // there, each its own fix. In a referenced project that is where the declaration writes the type, or the alias it
    // writes it through, which is one error however many declarations use it. A compiled assembly holds no such error:
    // it would not have compiled.
    private object Cause(ITypeSymbol type, ISymbol writer, ContractValues values)
    {
        var shown = type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
        if (!IsOmitted(type) && type is not IErrorTypeSymbol { CandidateReason: not CandidateReason.None })
            return (shown, type.ContainingAssembly?.Identity);

        if (values.ProjectOf(writer) is not { } project || Written(writer) is not { } written)
            return (shown, writer.ContainingAssembly?.Identity, writer.ToDisplayString());

        // Roslyn gives no alias for a name whose alias's own target is the error, as an ambiguous one, so a name that is
        // not a member of another is also looked up where it is written.
        var model = project.GetSemanticModel(written.SyntaxTree);
        foreach (var name in written.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
            .Where(name => name.Parent is not QualifiedNameSyntax { Right: var right } || right != name))
        {
            var alias = model.GetAliasInfo(name, _cancellationToken) ??
                model.LookupNamespacesAndTypes(name.SpanStart, name: name.Identifier.ValueText).OfType<IAliasSymbol>().FirstOrDefault();
            if (alias is { Target: ITypeSymbol target } &&
                UnfoundIn(target).Any(each => each.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString() == shown))
                return alias.Locations.First();
        }

        return (shown, written.GetLocation());
    }

    // The syntax in a referenced project that writes the type a declaration has: a parameter's, a property's or a
    // field's type, what a method returns, or a type's base list. A record's Deconstruct, which its fields are read
    // from, has no syntax of its own: its parameters are the record's positional parameters, in their order.
    private SyntaxNode? Written(ISymbol writer)
    {
        if (writer is IParameterSymbol { DeclaringSyntaxReferences.IsEmpty: true, ContainingSymbol: IMethodSymbol { Name: "Deconstruct" } deconstruct } read &&
            deconstruct.ContainingType.InstanceConstructors.FirstOrDefault(constructor =>
                constructor.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_cancellationToken) is TypeDeclarationSyntax) is { } primary &&
            read.Ordinal < primary.Parameters.Length)
            writer = primary.Parameters[read.Ordinal];

        var declarations = writer.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(_cancellationToken));
        return writer is INamedTypeSymbol
            ? declarations.OfType<BaseTypeDeclarationSyntax>().Select(declaration => declaration.BaseList).FirstOrDefault(list => list is not null)
            : declarations.FirstOrDefault() switch
            {
                ParameterSyntax parameter => parameter.Type,
                BasePropertyDeclarationSyntax property => property.Type,
                MethodDeclarationSyntax method => method.ReturnType,
                VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax field } => field.Type,
                var other => other,
            };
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

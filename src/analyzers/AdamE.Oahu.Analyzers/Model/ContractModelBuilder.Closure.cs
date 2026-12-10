using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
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
    private enum BaseUse { None, Record, KeyedRow }

    /// <summary>
    /// A type that cannot be found, the symbol whose rule read it, and the symbol whose declaration names the type: the
    /// same one for a type written on it, as a stream's, a parameter's, a field's or a base's, and another for what a
    /// type inherits, as a base's base or an interface an interface extends. Or, with Call, the compiler's error in the
    /// exporter's call that builds the record Type, which names the type itself.
    /// </summary>
    private readonly record struct Unfound(ITypeSymbol Type, ISymbol Where, ISymbol Writer,
        ImmutableStack<int>? Path = null, int? InterfaceIndex = null, BoundValue? Reader = null, BaseUse Base = BaseUse.None,
        Diagnostic? Call = null);

    // A contract whose rules met a type that cannot be found has no model: what they would conclude of it is not known.
    // One written by a declaration in the compilation's source is the compiler's to report: the compiler binds the name,
    // and says why it cannot, as it does for one behind an extern alias that nothing defines, which Roslyn puts in an
    // assembly of its own. No rule reads where the compilation's own type reaches a referenced declaration, as a generic
    // record's fields or an interface's type arguments, so a type in the compilation's own assembly is always written
    // by one it declares. Any other is written by a referenced assembly or project, or by a module linked into the
    // compilation's assembly, which was compiled on its own: the compiler reports nothing of it here, so it is OAHU045,
    // once for each cause, at the contract's first use of it (Cause). Gives those problems, the names of the types the
    // compiler reports, and the declarations that write them, where the compiler reports them.
    private (ImmutableArray<ModelProblem> Problems, ImmutableArray<string> Unfound, ImmutableArray<ISymbol> Writers) Unknown(ContractValues values)
    {
        var problems = ImmutableArray.CreateBuilder<ModelProblem>();
        var names = new List<string>();
        var writers = ImmutableArray.CreateBuilder<ISymbol>();
        var given = new HashSet<(string?, string?, string?)>();
        // A reader's constructor signatures are checked after all declarations. Put those causes just after the
        // declarations read for that use. The stable ordering keeps field causes first on a tie.
        var inUseOrder = _unfound.Select((cause, index) => (Cause: cause, Order: cause.Reader?.UnfoundCount ?? index + 1))
            .OrderBy(entry => entry.Order).Select(entry => entry.Cause);
        foreach (var (type, where, writer, path, interfaceIndex, reader, baseUse, call) in inUseOrder)
        {
            // The compiler's own words name the type and where it looked for it. One type two calls need is one cause.
            if (call is not null)
            {
                var said = call.GetMessage(CultureInfo.InvariantCulture);
                if (!given.Add(CallCause(writer, said) ?? (call.Id, said, null)))
                    continue;

                // CS0012 names the assembly to reference. Otherwise the type is missing from the version referenced, or
                // the project that declares the record does not compile.
                var from = writer.ContainingAssembly?.Name ?? "the assembly that declares it";
                problems.Add(new ModelProblem(ContractRules.ReferencedTypes, where,
                    $"The generated call that constructs {writer.ToDisplayString()} does not compile here: {call.Id}: {said}" +
                    (said.EndsWith(".", StringComparison.Ordinal) || said.EndsWith(")", StringComparison.Ordinal) ? "" : ".") +
                    (call.Id == "CS0012" ? "" : values.InProjectThatDoesNotCompile(writer, _cancellationToken)
                        ? $" Fix the errors that {from}'s own build reports, each where it reports it: the types {from} declares may be values once they can be read."
                        : " Reference the assembly the compiler names from the contract's project, in a version that declares the type."),
                    [reader!.Use]));
                continue;
            }

            var shown = type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
            var declaring = type.ContainingAssembly;
            if (values.Compiles(writer))
            {
                writers.Add(writer);
                if (!IsOmitted(type) && !names.Contains(shown))
                    names.Add(shown);
                continue;
            }

            // The message gives what the compiler gives, and no guess at the cause. What uses the type is named as the
            // compiler names it: the assembly, or a linked module, which the compilation's assembly would not name.
            var user = values.Declares(writer) ? writer.ContainingModule.Name : writer.ContainingAssembly?.Name ?? "the assembly that uses it";
            var original = values.TypeInDeclaringProject(writer, type, interfaceIndex, _cancellationToken);
            if (path is not null)
            {
                foreach (var index in path)
                {
                    if (original is null)
                        break;
                    original = TypeParts(original).ElementAtOrDefault(index);
                }
            }

            var cause = original is IErrorTypeSymbol
                ? (writer.ContainingAssembly?.Identity.ToString(), writer.ContainingModule.Name, null)
                : Definition(type);
            if (!given.Add(cause))
                continue;

            if (original is IErrorTypeSymbol error)
            {
                shown = error.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
                var what = IsOmitted(error)
                    ? $"{user} leaves out a type argument here, for the type parameter {shown}"
                    : $"{Role(shown, writer, baseUse, user, values)}, " + (error.CandidateReason switch
                    {
                        CandidateReason.None => $"cannot be found in {user}",
                        CandidateReason.Ambiguous => $"is ambiguous in {user}",
                        CandidateReason.Inaccessible => $"is inaccessible in {user}",
                        CandidateReason.WrongArity => $"is given a number of type arguments it does not take",
                        CandidateReason.NotATypeOrNamespace => "is not a type",
                        _ => "is not a type it can use there",
                    });
                problems.Add(new ModelProblem(ContractRules.ReferencedTypes, where,
                    $"{what}, so the type cannot be read, and {user} does not compile. Fix the errors that {user}'s own build " +
                    $"reports, each where it reports it: the types {user} declares may be values once they can be read.",
                    reader is null ? Uses(where) : [reader.Use]));
                continue;
            }

            // A compiled declaration can lose a type when the consumer binds its references, including a forwarder.
            problems.Add(new ModelProblem(ContractRules.ReferencedTypes, where,
                $"{Role(shown, writer, baseUse, user, values)}, cannot be read: " +
                (declaring is not null
                    ? $"the compiler looked for it in the assembly {declaring.Name}. Reference that assembly from "
                    : "the compiler found no assembly for it. Reference its assembly from ") +
                "the contract's project, in a version that declares the type." + Why(writer, where, baseUse, values),
                reader is null ? Uses(where) : [reader.Use]));
        }

        return (problems.ToImmutable(), names.ToImmutableArray(), writers.ToImmutable());
    }

    // The type, and what in the declaration that writes it holds it: a referenced record's constructor's parameter, or
    // the base, which each matter for a reason of their own (Why); anything else is where the declaration uses it. A
    // linked module's record shows its fields only as its constructors' parameters, so those are where it uses the type.
    private static string Role(string shown, ISymbol writer, BaseUse baseUse, string user, ContractValues values) => writer switch
    {
        INamedTypeSymbol type when baseUse == BaseUse.KeyedRow => $"{shown}, which {type.Name} in {user} names in its base list",
        INamedTypeSymbol type when baseUse == BaseUse.Record => $"{shown}, which {type.Name} in {user} derives from",
        _ => $"{shown}, which {user} uses here",
    };

    private static string Why(ISymbol writer, ISymbol where, BaseUse baseUse, ContractValues values) => writer switch
    {
        INamedTypeSymbol when baseUse == BaseUse.KeyedRow =>
            $" The base may provide {where.Name}'s implementation of IOahuKeyed, which the keyed list requires.",
        INamedTypeSymbol type when baseUse == BaseUse.Record =>
            $" A record derives from no record, except a union's case from its union, and {type.Name} may hold the base's state.",
        _ => "",
    };

    // The type a call's error names, so that a type a field and a call both need is one cause: the compiler names it as C#
    // displays it, and it is one that a constructor of the record takes, or an interface of one of their types. With
    // none of those named, as for a type a forwarder sends elsewhere, the error is its own cause.
    private static (string?, string?, string?)? CallCause(ISymbol record, string said) =>
        record is INamedTypeSymbol named && named.InstanceConstructors.SelectMany(constructor => constructor.Parameters)
            .SelectMany(parameter => UnfoundIn(parameter.Type).Concat(
                (parameter.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                    ? nullable.TypeArguments[0] : parameter.Type).AllInterfaces.Where(each => each.TypeKind == TypeKind.Error)))
            .FirstOrDefault(type => said.Contains($"'{type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString()}'"))
            is { } type ? Definition(type) : null;

    // Aligning a reference supplies the same missing definition to every declaration that uses it, whatever its arguments.
    private static (string?, string?, string?) Definition(ITypeSymbol type) =>
        (type.OriginalDefinition.ContainingSymbol?.ToDisplayString(), type.MetadataName, type.ContainingAssembly?.Identity.ToString());

    // Whether a type is what the compiler puts where a type argument is omitted, as in IOahuState<>, which is CS7003
    // where it is written, and named as the type parameter it stands for: it is no type, and no other generator can
    // write it, so it is the compiler's alone and its name is not one of a type that could not be read. Of the types
    // that cannot be found, it alone is in no namespace or type.
    private static bool IsOmitted(ITypeSymbol type) => type is IErrorTypeSymbol { ContainingSymbol: null };

    // The types that cannot be found that a type is or has inside it: as an array's or a pointer's element, in a function
    // pointer's signature, as a type argument, or in a type it is nested in. Of a type that cannot be found, nothing more
    // is read: what it is said to be nested in is only where it was looked for, and its type arguments are named once
    // it is found. A type parameter is none: OAHU004, OAHU017 or OAHU023 refuses what declares it.
    internal static IEnumerable<ITypeSymbol> UnfoundIn(ITypeSymbol type) => UnfoundParts(type).Select(part => part.Type);

    // Keep each unreadable part's position so we can check that same part in a project's original signature.
    // A value can wrap its item in lists and nullable types. Its ninth list has already failed the depth rule.
    private static IEnumerable<(ITypeSymbol Type, ImmutableStack<int> Path)> UnfoundParts(ITypeSymbol type, INamedTypeSymbol? list = null)
    {
        var pending = new Stack<(ITypeSymbol Type, ImmutableStack<int> Indices, int Lists)>();
        pending.Push((type, ImmutableStack<int>.Empty, 0));
        while (pending.Count > 0)
        {
            var (current, indices, lists) = pending.Pop();
            if (current.TypeKind == TypeKind.Error)
            {
                yield return (current, ImmutableStack.CreateRange(indices));
                continue;
            }

            // A negative count disables the wire-list limit inside other signatures and type arguments.
            if (lists >= 0 && Is(current, list))
            {
                if (++lists > ValueTypeModel.MaxLists)
                    continue;
            }
            else if (current.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
            {
                lists = -1;
            }

            var parts = TypeParts(current).ToArray();
            for (var index = parts.Length - 1; index >= 0; index--)
                pending.Push((parts[index], indices.Push(index), lists));
        }
    }

    private static IEnumerable<ITypeSymbol> TypeParts(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => [array.ElementType],
        IPointerTypeSymbol pointer => [pointer.PointedAtType],
        IFunctionPointerTypeSymbol function => function.Signature.Parameters.Select(parameter => parameter.Type).Prepend(function.Signature.ReturnType),
        INamedTypeSymbol named => named.ContainingType is { } outer ? named.TypeArguments.Append(outer) : named.TypeArguments,
        _ => [],
    };
}

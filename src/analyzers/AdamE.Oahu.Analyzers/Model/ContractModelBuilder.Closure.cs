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
    /// exporter's call that builds the record Where, which is then Type and Writer too, and, for a record the
    /// compilation declares, Lost: the types its call passes that the compiler could not find.
    /// </summary>
    private readonly record struct Unfound(ITypeSymbol Type, ISymbol Where, ISymbol Writer,
        ImmutableStack<int>? Path = null, int? InterfaceIndex = null, BoundValue? Reader = null, BaseUse Base = BaseUse.None,
        Diagnostic? Call = null, string? Lost = null);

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
        foreach (var entry in inUseOrder)
        {
            var (type, where, writer, _, _, reader, baseUse, call, _) = entry;
            var shown = type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
            var declaring = type.ContainingAssembly;
            // A call's error is in the generated file, never in the project's source, whoever declares the record.
            if (call is null && values.Compiles(writer))
            {
                writers.Add(writer);
                if (!IsOmitted(type) && !names.Contains(shown))
                    names.Add(shown);
                continue;
            }

            // The message gives what the compiler gives, and no guess at the cause. What uses the type is named as the
            // compiler names it: the assembly, or a linked module, which the compilation's assembly would not name.
            var user = values.Declares(writer) ? writer.ContainingModule.Name : writer.ContainingAssembly?.Name ?? "the assembly that uses it";
            var original = type is IErrorTypeSymbol ? OriginalType(entry) : null;
            var broken = call?.Id == "CS0246" ? Saying(values.Compilation, call, writer) : [];
            if (!given.Add(CauseKey(entry, original, broken)))
                continue;

            if (call is not null)
            {
                var said = call.GetMessage(CultureInfo.InvariantCulture);
                var stop = said.EndsWith(".", StringComparison.Ordinal) || said.EndsWith(")", StringComparison.Ordinal) ? "" : ".";
                // CS0246 comes only of a referenced project that does not compile, named where its own build says the
                // same, and the compiler's hint is about the contract's project. CS7068 names no assembly: its "this
                // assembly" is the one the type was built in, which for a record the project declares is that of an
                // argument's type, not the record's.
                var own = values.Compiles(where);
                var advice = call.Id switch
                {
                    "CS0246" when broken.Length == 1 => $" {broken[0].AssemblyName} does not compile, and the call reads a type it could not find. Fix the errors that {broken[0].AssemblyName}'s own build reports, each where it reports it.",
                    "CS0246" when broken.Length > 1 => $" {Listed(broken.Select(project => project.AssemblyName!))} do not compile, and each could not find the type the call reads. Fix the errors that their own builds report, each where it reports it.",
                    "CS0246" => " A referenced project does not compile, and the call reads a type it could not find. Fix the errors that project's own build reports, each where it reports it.",
                    "CS7068" when own => " What a referenced assembly was built against declared the type, and what the contract's project has in its place does not. Use a version of that which declares the type, or a version of the referenced assembly that does not need it.",
                    "CS7068" => $" What {user} was built against declared the type, and what the contract's project has in its place does not. Use a version of that which declares the type, or a version of {user} that does not need it.",
                    "CS7069" => " Reference the assembly the compiler names from the contract's project, in a version that declares the type.",
                    _ => "",
                };
                // A record the project declares compiles as it is: the call is the contract's, so the problem is on
                // the use that decodes the record, as a referenced record's is.
                problems.Add(new ModelProblem(ContractRules.ReferencedTypes, own ? reader!.Use : where,
                    $"The generated call that constructs {where.ToDisplayString()} does not compile here: {call.Id}: {said}{stop}{advice}", [reader!.Use]));
                continue;
            }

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
        IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } constructor } when !values.Declares(writer) =>
            $"{shown}, which the constructor {constructor.ToDisplayString()} in {user} takes",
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

    // Follow the same path through the declaring project's original symbol, before consumer retargeting.
    private ITypeSymbol? OriginalType(Unfound cause)
    {
        var original = _values.TypeInDeclaringProject(cause.Writer, cause.Type, cause.InterfaceIndex, _cancellationToken);
        if (cause.Path is not null)
            foreach (var index in cause.Path)
            {
                if (original is null)
                    break;
                original = TypeParts(original).ElementAtOrDefault(index);
            }
        return original;
    }

    // A type that failed to bind in its declaring project is that project's cause, and so is a call's CS0246, which
    // only such a project gives: one cause for a project, whatever the contract meets of it. A call's CS0246 is the
    // cause of the project whose own build says it, the record's own first, and only where none says it the record's
    // project's. Any other error of a call is a cause by the compiler's words, which name the assembly to fix, except
    // CS7068's, which name none: there the record's assembly tells two apart, as what it was built against is what lost
    // the type. A record the compilation declares was built against nothing, and there the types the compiler could not
    // find among those its call passes tell two apart: one cause for each such type, which one dependency's fix supplies.
    private static (string?, string?, string?) CauseKey(Unfound entry, ITypeSymbol? original, Compilation[] broken) =>
        entry.Call?.Id == "CS0246" && broken.Length > 0
            ? (broken[0].Assembly.Identity.ToString(), broken[0].SourceModule.Name, null)
            : entry is { Lost: { } lost, Call.Id: "CS7068" }
            ? (entry.Call.Id, entry.Call.GetMessage(CultureInfo.InvariantCulture), lost)
            : original is IErrorTypeSymbol || entry.Call?.Id == "CS0246"
            ? (entry.Writer.ContainingAssembly?.Identity.ToString(), entry.Writer.ContainingModule.Name, null)
            : entry.Call is { } call
                ? (call.Id, call.GetMessage(CultureInfo.InvariantCulture), call.Id == "CS7068" ? entry.Writer.ContainingAssembly?.Identity.ToString() : null)
                : Definition(entry.Type);

    // The projects the compilation references whose own build gives a call's CS0246 in the same words: the compiler
    // gives a call that error only of a type such a project could not find, and says it as that project's build does. A
    // project the compilation does not reference gives the call no CS0246: its types are CS0012's, which name it. The
    // record's own project is put first, so that the call's error stays that project's one cause where it is one of
    // them.
    private Compilation[] Saying(Compilation compilation, Diagnostic call, ISymbol writer)
    {
        var said = call.GetMessage(CultureInfo.InvariantCulture);
        return [.. compilation.References.OfType<CompilationReference>().Select(reference => reference.Compilation)
            .Where(project => project.GetDeclarationDiagnostics(_cancellationToken).Any(error => error.Severity == DiagnosticSeverity.Error &&
                error.Id == call.Id && error.GetMessage(CultureInfo.InvariantCulture) == said))
            .OrderBy(project => project.Assembly.Identity.Equals(writer.ContainingAssembly?.Identity) ? 0 : 1)];
    }

    // Names as a sentence lists them: A, B and C.
    private static string Listed(IEnumerable<string> names)
    {
        var all = names.ToArray();
        return all.Length == 1 ? all[0] : string.Join(", ", all.Take(all.Length - 1)) + " and " + all[all.Length - 1];
    }

    // The types the compiler could not find among those a call passes for the parameters given, each by its definition:
    // what the call's CS7068 is of, though the compiler's words do not say which. The walk reads each type's parts, its
    // base and its interfaces, through the project's own types too, as the compiler reads them to convert an argument.
    // With none found, the compiler met what the symbols do not show, and the record stands for the cause: a cause
    // reported twice is better than one not reported.
    private static string Lost(INamedTypeSymbol record, IEnumerable<IParameterSymbol> parameters)
    {
        var lost = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<ITypeSymbol>(parameters.Select(parameter => parameter.Type));
        while (pending.Count > 0)
        {
            var type = pending.Pop();
            if (!seen.Add(type))
                continue;
            if (type is IErrorTypeSymbol)
            {
                lost.Add(Definition(type).ToString());
                continue;
            }

            foreach (var part in TypeParts(type).Concat(type.Interfaces))
                pending.Push(part);
            if (type.BaseType is { } baseType)
                pending.Push(baseType);
        }

        return lost.Count > 0 ? string.Join("; ", lost) : "record " + Definition(record);
    }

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

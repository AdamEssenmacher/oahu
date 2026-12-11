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
    /// exporter's call that builds the record Where, which is then Type and Writer too.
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
        foreach (var entry in inUseOrder)
        {
            var (type, where, writer, _, _, reader, baseUse, call) = entry;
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
            var saying = call is not null && NameNotFound(call.Id) ? Saying(values.Compilation, call.GetMessage(CultureInfo.InvariantCulture)) : [];
            var others = saying.Any(project => project.Identity.Equals(writer.ContainingAssembly?.Identity)) ? [] : saying;
            if (!given.Add(CauseKey(entry, original, others.Length > 0)))
                continue;

            if (call is not null)
            {
                var said = call.GetMessage(CultureInfo.InvariantCulture);
                var stop = said.EndsWith(".", StringComparison.Ordinal) || said.EndsWith(")", StringComparison.Ordinal) ? "" : ".";
                // An error that says a name could not be found comes only of a referenced project that does not
                // compile, and the compiler's hint is about the contract's project. Where other projects' builds give the same words, they are named as saying
                // them, which is all the words show: not that the call reads a type of theirs. CS7068 names no assembly:
                // its "this assembly" is the one the type was built in, and the assembly whose reference claims it can be
                // the record's or that of any type the call reads, as an argument's or its base's. The advice says what
                // is known and names none.
                var own = values.Compiles(where);
                var advice = call.Id switch
                {
                    var id when NameNotFound(id) && others.Length == 1 => $" The same error is reported by the build of {others[0].Name}; fix it there.",
                    var id when NameNotFound(id) && others.Length > 1 => $" The same error is reported by the build of each of {Listed(others.Select(project => project.Name))}; fix it there.",
                    var id when NameNotFound(id) => " A referenced project does not compile, and the call reads a type it could not find. Fix the errors that project's own build reports, each where it reports it.",
                    "CS7068" => " An assembly the call reads was built against something that declared the type, and what the contract's project has in its place does not. Rebuild that assembly against what the contract's project uses, or use a version of it that was built so or that does not need the type, or, where the type comes from a reference, use a version of that reference that declares it.",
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

    // A type that failed to bind in its declaring project is that project's cause, and so is a call's error that says a
    // name could not be found, which only such a project gives: one cause for a project, whatever the contract meets
    // of it. Where the build of the record's own project gives the same words, or no project's does, that error is the
    // record's project's cause.
    // Where only other projects' builds give them, the words alone do not say that the call reads a type of theirs: the
    // error is a cause of its own, of the record's assembly's calls and the words, which no project's cause can take:
    // a project's key has no third part, and this one has the code there. A call's CS7068 names no assembly and only
    // the short name of the type it could not find, and the assembly whose reference claims the type can be that of
    // any type the call reads: the record is the cause, referenced or declared, one for each record whose call cannot
    // bind, whatever the compiler's words, so no failing call goes unreported. Any other error of a call is a cause by
    // the compiler's words, which name the assembly to fix.
    private static (string?, string?, string?) CauseKey(Unfound entry, ITypeSymbol? original, bool saidElsewhere) =>
        entry.Call is { } said && NameNotFound(said.Id) && saidElsewhere
            ? (entry.Writer.ContainingAssembly?.Identity.ToString(), entry.Call.GetMessage(CultureInfo.InvariantCulture), entry.Call.Id)
            : entry.Call?.Id == "CS7068"
            ? (entry.Call.Id, null, "record " + Definition(entry.Type))
            : original is IErrorTypeSymbol || entry.Call is { } found && NameNotFound(found.Id)
            ? (entry.Writer.ContainingAssembly?.Identity.ToString(), entry.Writer.ContainingModule.Name, null)
            : entry.Call is { } call
                ? (call.Id, call.GetMessage(CultureInfo.InvariantCulture), null)
                : Definition(entry.Type);

    // A call's errors that say a name could not be found: a type or namespace (CS0246), one in a namespace (CS0234), and
    // one in the global namespace (CS0400). The call names every type by its full name, so only a referenced project
    // that does not compile, and has lost what a name names, gives them.
    private static bool NameNotFound(string id) => id is "CS0246" or "CS0234" or "CS0400";

    // The projects the compilation references whose own build gives such an error in the words given, in the order of
    // the references. Each project's words are read once, the first time a call gives such an error, and a project two
    // references name, as one global and one through an extern alias, once, where it is first referenced. A project
    // the compilation does not reference gives a call none of them: its types are CS0012's, which name it.
    private IAssemblySymbol[] Saying(Compilation compilation, string said)
    {
        if (_saying is null)
        {
            _saying = [];
            var read = new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);
            foreach (var project in compilation.References.OfType<CompilationReference>().Select(reference => reference.Compilation))
            {
                if (!read.Add(project.Assembly))
                    continue;

                foreach (var words in project.GetDeclarationDiagnostics(_cancellationToken)
                    .Where(error => error.Severity == DiagnosticSeverity.Error && NameNotFound(error.Id))
                    .Select(error => error.GetMessage(CultureInfo.InvariantCulture)).Distinct())
                {
                    if (!_saying.TryGetValue(words, out var projects))
                        _saying[words] = projects = [];
                    projects.Add(project.Assembly);
                }
            }
        }

        return _saying.TryGetValue(said, out var found) ? [.. found] : [];
    }

    // Names as a sentence lists them: A, B and C.
    private static string Listed(IEnumerable<string> names)
    {
        var all = names.ToArray();
        return all.Length == 1 ? all[0] : string.Join(", ", all.Take(all.Length - 1)) + " and " + all[all.Length - 1];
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

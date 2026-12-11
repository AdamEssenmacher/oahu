using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// The rules of names: every name that reaches generated native code is ASCII and starts with a letter, a type's name
/// starts with an upper-case letter, and a union's cases have names of their own. A name is the identifier as the
/// compiler knows it, without a leading @ and with its escapes resolved.
/// </summary>
internal sealed partial class ContractModelBuilder
{
    /// <summary>An enum, record or union a contract uses, with the contract's own stream or parameter that reaches it.</summary>
    internal readonly record struct TypeUse(INamedTypeSymbol Type, ISymbol Use);

    /// <summary>
    /// The problems of the contracts of a compilation with each other. Every contract's native model is in one generated
    /// module, with the enums, records and unions the contracts use, so a name there is one thing, compared ignoring
    /// letter case and underscores. Within one contract that is OAHU022. Across the contracts it is this rule: no two
    /// contracts have one native name, no type a contract uses has another contract's native name, and no two types
    /// that two contracts use have one name unless they are one type. The model reads one contract, so no contract's
    /// own problems have these: what reads the contracts of a compilation asks here, with each contract and the types
    /// <see cref="BuildWithTypes"/> gave for it. Each problem is given with the contract whose it is. Two types a problem
    /// names that read alike, of one full name in two assemblies, are each named with its assembly, as
    /// <see cref="AssemblyLabels"/> says.
    /// </summary>
    internal static IEnumerable<(INamedTypeSymbol Contract, ModelProblem Problem)> NativeNameClashes(
        IEnumerable<(INamedTypeSymbol Contract, ImmutableArray<TypeUse> Types)> contracts)
    {
        // In order of the contracts' names, so that what a problem names first is the same in every build.
        var ordered = contracts
            .Select(contract => (contract.Contract, Name: contract.Contract.ToDisplayString(), contract.Types))
            .OrderBy(contract => contract.Name, StringComparer.Ordinal).ToArray();
        var natives = ContractNames.Group(ordered, contract => NativeName(contract.Contract.Name))
            .SelectMany(group => group.Select(contract => (group.Key, contract)))
            .ToLookup(each => each.Key, each => each.contract, StringComparer.Ordinal);

        // The types of each name, each once with the first contract that uses it, in order of the types' names and then
        // of that contract's. Grouped and ordered once here, so that each use only skips the types of its own contract.
        // A type with its own contract's native name is OAHU022 there, and that use is not compared again, on either
        // side: the type is still compared through any other contract that uses it.
        var used = ordered
            .SelectMany(contract => contract.Types.Where(type => !OwnNative(contract.Contract, type.Type))
                .Select(type => (Type: type.Type, Contract: contract.Name)))
            .GroupBy(use => use.Type, SymbolEqualityComparer.Default)
            .Select(uses => (Type: (INamedTypeSymbol)uses.Key!, Display: uses.Key!.ToDisplayString(), uses.First().Contract));
        var named = ContractNames.Group(used, type => type.Type.Name)
            .ToDictionary(
                types => types.Key,
                types => types.OrderBy(type => type.Display, StringComparer.Ordinal).ThenBy(type => type.Contract, StringComparer.Ordinal).ToArray(),
                StringComparer.Ordinal);

        foreach (var (contract, name, types) in ordered)
        {
            var native = NativeName(contract.Name);
            var ownKey = ContractNames.Key(native);

            // Each problem names one other contract or type, the first of the rest in order, and counts the others, so
            // that its message is the same size however many clash.
            // The contract is one of its own native name's.
            var sameNative = ownKey is null ? [] : natives[ownKey];
            var sameCount = sameNative.Count() - 1;
            if (sameCount > 0)
            {
                var first = sameNative.First(other => !Is(other.Contract, contract));
                yield return (contract, new ModelProblem(
                    ContractRules.NativeNames,
                    contract,
                    $"Contract {name} has the native name {native}, and so " +
                    (sameCount == 1
                        ? $"does {first.Name}"
                        : $"do {first.Name} and {Count(sameCount - 1, "other contract")}") +
                    ", compared ignoring letter case and underscores. Every contract's native model is in one generated " +
                    "module: rename all but one of the interfaces.",
                    []));
            }

            var mine = new HashSet<INamedTypeSymbol>(types.Select(type => type.Type), SymbolEqualityComparer.Default);
            var mineOfName = ContractNames.Group(mine, type => type.Name)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            foreach (var (type, use) in types)
            {
                // A type with the contract's own native name is OAHU022, of the contract alone. Every clash it has with
                // another contract's native name or types follows from that one and the contracts' own clash.
                if (ContractNames.Key(type.Name) is not { } key || key == ownKey)
                    continue;

                var ofNative = natives[key];
                var namedAsCount = ofNative.Count();
                if (namedAsCount > 0)
                {
                    // A type of a referenced assembly can have a contract's full name: each is then named with its assembly.
                    var first = ofNative.First(other => !Is(other.Contract, contract));
                    var labels = new AssemblyLabels([type, first.Contract], each => each.ToDisplayString(), contract.ContainingAssembly);
                    var shown = labels.Named(first.Name, first.Contract);
                    yield return (contract, new ModelProblem(
                        ContractRules.NativeNames,
                        use,
                        $"Contract {name} uses the type {labels.Named(type.ToDisplayString(), type)}, whose name is the native name of " +
                        (namedAsCount == 1
                            ? $"contract {shown}"
                            : $"contract {shown}{(labels.Has(first.Contract) ? "," : "")} and {Count(namedAsCount - 1, "other contract")}") +
                        ", compared ignoring letter case and underscores. Every contract's native model and the types the " +
                        "contracts use are in one generated module: rename the type or the interface.",
                        []));
                }

                // Two types of one name that this contract uses are OAHU022, of this contract alone; so is a type of this
                // contract's own. A type that other contracts use counts once. The others are counted without saying whose
                // they are: the contract named first may use them too.
                var ofName = named[key];
                var othersCount = ofName.Length - mineOfName[key];
                if (othersCount > 0)
                {
                    var first = ofName.First(other => !mine.Contains(other.Type));
                    var labels = new AssemblyLabels([type, first.Type], each => each.ToDisplayString(), contract.ContainingAssembly);
                    yield return (contract, new ModelProblem(
                        ContractRules.NativeNames,
                        use,
                        $"Contract {name} uses the type {labels.Named(type.ToDisplayString(), type)}, and contract " +
                        $"{first.Contract} uses the type {labels.Named(first.Display, first.Type)}" +
                        (othersCount == 1 ? "" : $", and contracts use {Count(othersCount - 1, "other type")} of that name") +
                        ", whose names are equal compared ignoring letter case and underscores. Native code names a type by " +
                        "its name alone, and every contract's types are in one generated module: rename one.",
                        []));
                }
            }
        }

        static bool Is(INamedTypeSymbol one, INamedTypeSymbol other) => SymbolEqualityComparer.Default.Equals(one, other);

        static bool OwnNative(INamedTypeSymbol contract, INamedTypeSymbol type) =>
            ContractNames.SameKey(type.Name, NativeName(contract.Name));

        static string Count(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
    }

    // The first of the rules a name breaks: ASCII, then how it starts, then, for a type, its first letter's case.
    // The signature leans on the last one: it writes a built-in value by a word that starts with a lower-case letter
    // and a type by its name, so a type named unit or @int would be written as the built-in value.
    private void CheckName(ISymbol symbol, string what, bool isType = false)
    {
        // A name the compiler could not read, as of `void Save(int);`, is the compiler's to report where it checks it.
        // Anywhere else, as in a referenced project that does not compile, it is a name that does not start with a
        // letter.
        var name = symbol.Name;
        if (name.Length == 0)
        {
            if (!LeaveToCompiler(symbol))
            {
                Problem(ContractRules.NameStarts, symbol,
                    $"{what} has no name. A name in a contract starts with a letter.");
            }

            return;
        }

        var at = 0;
        while (at < name.Length && name[at] is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_')
            at++;

        if (at < name.Length)
        {
            // A character past U+FFFF, such as a mathematical letter C# accepts in a name, is two UTF-16 units.
            var other = char.IsSurrogatePair(name, at) ? char.ConvertToUtf32(name, at) : name[at];
            Problem(ContractRules.AsciiNames, symbol,
                $"{what} {name} has the character U+{other.ToString("X4", CultureInfo.InvariantCulture)}. A name in a contract is ASCII: the letters A to Z and " +
                "a to z, the digits 0 to 9 and the underscore, which every native language accepts and compares alike.");
        }
        else if (name[0] is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z'))
        {
            Problem(ContractRules.NameStarts, symbol,
                $"{what} {name} does not start with a letter. A name in a contract starts with a letter: Swift makes " +
                "members of its own whose names start with an underscore.");
        }
        else if (isType && name[0] is not (>= 'A' and <= 'Z'))
        {
            Problem(ContractRules.TypeNameCase, symbol,
                $"{what} {name} starts with a lower-case letter. A type's name starts with an upper-case letter: generated " +
                "native code names members, parameters and values in lower camel case, and a member hides a type of the " +
                "same name.");
        }
    }

    // A case's name is not its union's, not a field of its union's, and not another case's, compared ignoring letter case
    // and underscores: native code writes them all in its own casing. Exactly equal, the compiler refuses them too, and
    // they are reported beside its error.
    private void CheckCaseNames(INamedTypeSymbol union, INamedTypeSymbol[] cases)
    {
        var positional = _values.PositionalParameters(union, _cancellationToken);
        var fields = new HashSet<string>(ContractNames.Group(positional, field => field.Name).Select(group => group.Key), StringComparer.Ordinal);
        var named = new Dictionary<string, INamedTypeSymbol>(StringComparer.Ordinal);
        foreach (var @case in cases)
        {
            if (ContractNames.Key(@case.Name) is not { } key)
                continue;

            if (key == ContractNames.Key(union.Name))
            {
                Problem(ContractRules.CaseNames, @case,
                    $"Case {union.Name}.{@case.Name} has its union's name, compared ignoring letter case and underscores. " +
                    "Native code writes both in its own casing: rename the case.");
            }

            if (fields.Contains(key))
            {
                Problem(ContractRules.CaseNames, @case,
                    $"Case {union.Name}.{@case.Name} has the name of a field of {union.Name}, compared ignoring letter case " +
                    "and underscores. Native code writes both in its own casing: rename the case.");
            }

            if (named.TryGetValue(key, out var first))
            {
                Problem(ContractRules.CaseNames, @case,
                    $"Case {union.Name}.{@case.Name} has the name of the case {first.Name}, compared ignoring letter case " +
                    "and underscores. Native code could not tell them apart: rename one.");
            }
            else
            {
                named.Add(key, @case);
            }
        }
    }
}

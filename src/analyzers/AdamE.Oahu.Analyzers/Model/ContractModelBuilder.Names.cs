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
    /// <see cref="BuildWithTypes"/> gave for it. Each problem is given with the contract whose it is. The problems name
    /// every contract and type in full, through <see cref="ShownMessages{T}"/>, which names any two that the problems
    /// show alike with their assemblies.
    /// </summary>
    internal static IEnumerable<(INamedTypeSymbol Contract, ModelProblem Problem)> NativeNameClashes(
        IEnumerable<(INamedTypeSymbol Contract, ImmutableArray<TypeUse> Types)> contracts)
    {
        // ContractChecks.NativeNames decides the clashes, with each type as an index by its identity, and the contracts
        // ordered by their names, so that what a problem names first is the same in every build. A type with its own
        // contract's native name is OAHU022 there, and that use is not compared again, on either side.
        var given = contracts.ToArray();
        var typeIndexes = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        var typeSymbols = new List<INamedTypeSymbol>();
        int TypeIndex(INamedTypeSymbol type)
        {
            if (!typeIndexes.TryGetValue(type, out var index))
            {
                typeIndexes.Add(type, index = typeSymbols.Count);
                typeSymbols.Add(type);
            }

            return index;
        }

        var across = given.Select(contract => new ContractChecks.AcrossContract(contract.Contract.ToDisplayString(),
            NativeName(contract.Contract.Name), [.. contract.Types.Select(type => TypeIndex(type.Type))])).ToArray();
        var findings = ContractChecks.NativeNames(across,
            [.. typeSymbols.Select(type => new ContractChecks.AcrossType(type.Name, type.ToDisplayString()))]);

        // Every message is written once all are known, so that a contract or type is named alike in each. Each problem
        // names one other contract or type, the first of the rest in order, and counts the others, so that its message is
        // the same size however many clash.
        var messages = new ShownMessages<(INamedTypeSymbol Contract, ISymbol On)>();
        foreach (var finding in findings)
        {
            var (contract, types) = given[finding.Contract];
            var native = NativeName(contract.Name);
            switch (finding.Problem)
            {
                case ContractChecks.AcrossProblem.SameNativeName:
                    var sameCount = finding.Count;
                    messages.Add((contract, contract), [contract, given[finding.OtherContract].Contract], shown =>
                        $"Contract {shown[0].Closed} has the native name {native}, and so " +
                        (sameCount == 1
                            ? $"does {shown[1].Name}"
                            : $"do {shown[1].Closed} and {Count(sameCount - 1, "other contract")}") +
                        ", compared ignoring letter case and underscores. Every contract's native model is in one generated " +
                        "module: rename all but one of the interfaces.");
                    break;
                case ContractChecks.AcrossProblem.OthersNativeName:
                    var namedAsCount = finding.Count;
                    var (type, use) = types[finding.Use];
                    messages.Add((contract, use), [contract, type, given[finding.OtherContract].Contract], shown =>
                        $"Contract {shown[0].Closed} uses the type {shown[1].Name}, whose name is the native name of " +
                        (namedAsCount == 1
                            ? $"contract {shown[2].Name}"
                            : $"contract {shown[2].Closed} and {Count(namedAsCount - 1, "other contract")}") +
                        ", compared ignoring letter case and underscores. Every contract's native model and the types the " +
                        "contracts use are in one generated module: rename the type or the interface.");
                    break;
                case ContractChecks.AcrossProblem.OthersTypeName:
                    var othersCount = finding.Count;
                    (type, use) = types[finding.Use];
                    messages.Add((contract, use), [contract, type, given[finding.OtherContract].Contract, typeSymbols[finding.OtherType]], shown =>
                        $"Contract {shown[0].Closed} uses the type {shown[1].Name}, and contract {shown[2].Closed} uses the " +
                        $"type {shown[3].Name}" +
                        (othersCount == 1 ? "" : $", and contracts use {Count(othersCount - 1, "other type")} of that name") +
                        ", whose names are equal compared ignoring letter case and underscores. Native code names a type by " +
                        "its name alone, and every contract's types are in one generated module: rename one.");
                    break;
                default:
                    throw new InvalidOperationException($"No message is written for {finding.Problem}.");
            }
        }

        // The contracts are of the compilation, so each has its assembly.
        if (given.Length == 0)
            yield break;

        foreach (var ((contract, on), message) in messages.Written(given[0].Contract.ContainingAssembly))
            yield return (contract, new ModelProblem(ContractRules.NativeNames, on, message, []));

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
        foreach (var finding in ContractChecks.CaseNames(
            union.Name, [.. positional.Select(field => field.Name)], [.. cases.Select(@case => @case.Name)]))
        {
            var @case = cases[finding.At];
            Problem(ContractRules.CaseNames, @case, finding.Problem switch
            {
                ContractChecks.NameProblem.UnionsName =>
                    $"Case {union.Name}.{@case.Name} has its union's name, compared ignoring letter case and underscores. " +
                    "Native code writes both in its own casing: rename the case.",
                ContractChecks.NameProblem.UnionsFieldName =>
                    $"Case {union.Name}.{@case.Name} has the name of a field of {union.Name}, compared ignoring letter case " +
                    "and underscores. Native code writes both in its own casing: rename the case.",
                ContractChecks.NameProblem.SameName =>
                    $"Case {union.Name}.{@case.Name} has the name of the case {cases[finding.First].Name}, compared ignoring letter case " +
                    "and underscores. Native code could not tell them apart: rename one.",
                _ => throw new InvalidOperationException($"No message is written for {finding.Problem} of a case."),
            });
        }
    }
}

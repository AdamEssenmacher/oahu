using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// The rules of the names generated native code puts side by side: no two types a contract uses have one name, and none
/// has the contract's native name (OAHU022); a union's case has a name of its own (OAHU042); and across the contracts
/// of an app, every contract's native model and the types they use are named apart (OAHU043). The checks are given
/// names and indexes, hold no symbol and write no message: the caller, who knows what each index stands for, names it.
/// </summary>
/// <remarks>
/// Names are compared as values, through <see cref="ContractNames"/> alone. A type is known to the cross-contract check
/// by an index the caller gives: the C# builder gives one to each type by its identity, so two types of one name, as
/// two assemblies' under extern aliases, are two types; the contract set gives one to each type by its name and its
/// signature line.
/// </remarks>
internal static partial class ContractChecks
{
    /// <summary>What a <see cref="NameFinding"/> says is wrong.</summary>
    internal enum NameProblem
    {
        /// <summary>A name is the name of one before it, compared ignoring letter case and underscores.</summary>
        SameName,

        /// <summary>A type has the contract's native name.</summary>
        ContractsNativeName,

        /// <summary>A case has its union's name.</summary>
        UnionsName,

        /// <summary>A case has the name of a field of its union.</summary>
        UnionsFieldName,
    }

    /// <summary>A rule one contract's or one union's names break.</summary>
    /// <param name="Rule">The rule's ID, one of <see cref="ContractRules"/>.</param>
    /// <param name="Problem">What is wrong.</param>
    /// <param name="At">The index of the type or case the rule is broken at.</param>
    /// <param name="First">For a name that is another's, the index of the first with that name.</param>
    internal sealed record NameFinding(string Rule, NameProblem Problem, int At, int First = Nothing);

    /// <summary>
    /// OAHU022: the types a contract uses whose names are one, and the type with the contract's native name. By name, in
    /// the order each name first appears: the first of a name, when it is the contract's native name; then each other
    /// type of that name, with the first of it. A name with no key is compared with none.
    /// </summary>
    /// <param name="nativeName">The contract's native name.</param>
    /// <param name="typeNames">The names of the enums, records and unions the contract uses, in the order they are reached.</param>
    internal static ImmutableArray<NameFinding> TypeNames(string nativeName, IReadOnlyList<string> typeNames)
    {
        var findings = ImmutableArray.CreateBuilder<NameFinding>();
        var nativeKey = ContractNames.Key(nativeName);
        foreach (var group in ContractNames.Group(Enumerable.Range(0, typeNames.Count), index => typeNames[index]))
        {
            var first = group.First();
            if (group.Key == nativeKey)
                findings.Add(new NameFinding(ContractRules.TypeNames, NameProblem.ContractsNativeName, first));
            foreach (var other in group.Skip(1))
                findings.Add(new NameFinding(ContractRules.TypeNames, NameProblem.SameName, other, first));
        }

        return findings.ToImmutable();
    }

    /// <summary>
    /// OAHU042: each case of a union, in order, whose name is its union's, then whose name is a field of its union's,
    /// then whose name is an earlier case's, with the first of it. A name with no key is compared with none.
    /// </summary>
    /// <param name="unionName">The union's name.</param>
    /// <param name="unionFieldNames">The names of the union's own fields.</param>
    /// <param name="caseNames">The names of the union's cases that are read, in order.</param>
    internal static ImmutableArray<NameFinding> CaseNames(
        string unionName, IReadOnlyList<string> unionFieldNames, IReadOnlyList<string> caseNames)
    {
        var findings = ImmutableArray.CreateBuilder<NameFinding>();
        var unionKey = ContractNames.Key(unionName);
        var fields = new HashSet<string>(ContractNames.Group(unionFieldNames, name => name).Select(group => group.Key), StringComparer.Ordinal);
        var named = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var @case = 0; @case < caseNames.Count; @case++)
        {
            if (ContractNames.Key(caseNames[@case]) is not { } key)
                continue;

            if (key == unionKey)
                findings.Add(new NameFinding(ContractRules.CaseNames, NameProblem.UnionsName, @case));
            if (fields.Contains(key))
                findings.Add(new NameFinding(ContractRules.CaseNames, NameProblem.UnionsFieldName, @case));
            if (named.TryGetValue(key, out var first))
                findings.Add(new NameFinding(ContractRules.CaseNames, NameProblem.SameName, @case, first));
            else
                named.Add(key, @case);
        }

        return findings.ToImmutable();
    }

    /// <summary>A contract, as the cross-contract check reads it.</summary>
    /// <param name="Key">
    /// What orders the contracts, ordinal: the C# builder's is the contract's full name, and the contract set's its
    /// assembly's name and full name. Contracts of one key are taken in the order given.
    /// </param>
    /// <param name="NativeName">The contract's native name.</param>
    /// <param name="Types">The types the contract uses, each an index in the types given beside it, in the order reached.</param>
    internal sealed record AcrossContract(string Key, string NativeName, ImmutableArray<int> Types);

    /// <summary>A type a contract uses, as the cross-contract check reads it.</summary>
    /// <param name="Name">The type's name alone.</param>
    /// <param name="Key">What orders the types of one name, ordinal: the type's name in full.</param>
    internal sealed record AcrossType(string Name, string Key);

    /// <summary>What a <see cref="AcrossFinding"/> says is wrong.</summary>
    internal enum AcrossProblem
    {
        /// <summary>The contract's native name is another contract's.</summary>
        SameNativeName,

        /// <summary>A type the contract uses has another contract's native name.</summary>
        OthersNativeName,

        /// <summary>A type the contract uses has the name of another type another contract uses.</summary>
        OthersTypeName,
    }

    /// <summary>A rule of OAHU043 a contract breaks with the others.</summary>
    /// <param name="Problem">What is wrong.</param>
    /// <param name="Contract">The contract, as its index in the contracts given.</param>
    /// <param name="Use">For a type, its index in the contract's <see cref="AcrossContract.Types"/>.</param>
    /// <param name="OtherContract">The other contract named: the first of the rest, in order.</param>
    /// <param name="OtherType">For a type's name, the other type named, as its index in the types given.</param>
    /// <param name="Count">
    /// How many others there are: the contracts of the native name, the contract itself left out; the contracts of a
    /// type's native name; or the types of the name the contract does not use.
    /// </param>
    internal sealed record AcrossFinding(
        AcrossProblem Problem, int Contract, int Use = Nothing, int OtherContract = Nothing, int OtherType = Nothing, int Count = 0);

    /// <summary>
    /// OAHU043: no two contracts have one native name, no type a contract uses has another contract's native name, and
    /// no two types that two contracts use have one name unless they are one type, compared ignoring letter case and
    /// underscores. A type with its own contract's native name is OAHU022 there, and that use is compared with nothing
    /// here, on either side. The findings are by contract, in order of their keys: its native name first, then each type
    /// in its order, another contract's native name before another type's name. Each names the first other contract,
    /// or type, in order, and counts the rest: the types of a name are ordered by their keys, then by the key of the
    /// first contract that uses them.
    /// </summary>
    /// <param name="contracts">The contracts, in any order: the findings do not depend on it when no two keys are equal.</param>
    /// <param name="types">The types the contracts use, each once.</param>
    /// <param name="cancellationToken">Cancels the check: it is checked before each contract's findings.</param>
    internal static ImmutableArray<AcrossFinding> NativeNames(
        IReadOnlyList<AcrossContract> contracts, IReadOnlyList<AcrossType> types, CancellationToken cancellationToken = default)
    {
        var findings = ImmutableArray.CreateBuilder<AcrossFinding>();
        var ordered = Enumerable.Range(0, contracts.Count).OrderBy(contract => contracts[contract].Key, StringComparer.Ordinal).ToArray();
        var natives = ContractNames.Group(ordered, contract => contracts[contract].NativeName)
            .SelectMany(group => group.Select(contract => (group.Key, Contract: contract)))
            .ToLookup(each => each.Key, each => each.Contract, StringComparer.Ordinal);

        // The types of each name, each once with the first contract that uses it, in order of the types' keys and then of
        // that contract's. Grouped and ordered once here, so that each use only skips the types of its own contract. A
        // type with its own contract's native name is not compared through that contract, but is through any other.
        bool OwnNative(int contract, int type) => ContractNames.SameKey(types[type].Name, contracts[contract].NativeName);
        var used = ordered
            .SelectMany(contract => contracts[contract].Types.Where(type => !OwnNative(contract, type)).Select(type => (Type: type, User: contract)))
            .GroupBy(use => use.Type)
            .Select(uses => (Type: uses.Key, uses.First().User));
        var named = ContractNames.Group(used, use => types[use.Type].Name)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(use => types[use.Type].Key, StringComparer.Ordinal)
                    .ThenBy(use => contracts[use.User].Key, StringComparer.Ordinal).ToArray(),
                StringComparer.Ordinal);

        foreach (var contract in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ownKey = ContractNames.Key(contracts[contract].NativeName);
            var sameNative = ownKey is null ? [] : natives[ownKey];
            var sameCount = sameNative.Count() - 1;
            if (sameCount > 0)
            {
                findings.Add(new AcrossFinding(AcrossProblem.SameNativeName, contract,
                    OtherContract: sameNative.First(other => other != contract), Count: sameCount));
            }

            var uses = contracts[contract].Types;
            var mine = new HashSet<int>(uses);
            var mineOfName = ContractNames.Group(mine, type => types[type].Name)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            for (var use = 0; use < uses.Length; use++)
            {
                // A type with the contract's own native name is OAHU022, of the contract alone. Every clash it has with
                // another contract's native name or types follows from that one and the contracts' own clash.
                var type = uses[use];
                if (ContractNames.Key(types[type].Name) is not { } key || key == ownKey)
                    continue;

                var ofNative = natives[key];
                var namedAsCount = ofNative.Count();
                if (namedAsCount > 0)
                {
                    findings.Add(new AcrossFinding(AcrossProblem.OthersNativeName, contract, use,
                        OtherContract: ofNative.First(other => other != contract), Count: namedAsCount));
                }

                var ofName = named[key];
                var othersCount = ofName.Length - mineOfName[key];
                if (othersCount > 0)
                {
                    var first = ofName.First(other => !mine.Contains(other.Type));
                    findings.Add(new AcrossFinding(AcrossProblem.OthersTypeName, contract, use,
                        OtherContract: first.User, OtherType: first.Type, Count: othersCount));
                }
            }
        }

        return findings.ToImmutable();
    }
}

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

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
}

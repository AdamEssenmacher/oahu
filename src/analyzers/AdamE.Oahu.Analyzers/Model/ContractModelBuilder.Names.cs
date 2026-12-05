using System.Collections.Generic;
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
    /// <summary>
    /// The problem of each contract that has the native name of another, compared ignoring letter case and underscores,
    /// on that contract. The model reads one contract, so no contract's own problems have it: what reads the contracts
    /// of a compilation asks here, with all of them.
    /// </summary>
    internal static IEnumerable<ModelProblem> NativeNameClashes(IEnumerable<INamedTypeSymbol> contracts)
    {
        foreach (var group in contracts
            .GroupBy(contract => ContractNames.Key(NativeName(contract.Name)), System.StringComparer.Ordinal)
            .Where(group => group.Count() > 1))
        {
            // Each problem names one other contract, the first of the rest in order, and counts the others, so that its
            // message is the same size however many contracts clash.
            var clashing = group.Select(contract => (Contract: contract, Name: contract.ToDisplayString()))
                .OrderBy(contract => contract.Name, System.StringComparer.Ordinal).ToArray();
            for (var i = 0; i < clashing.Length; i++)
            {
                var (contract, name) = clashing[i];
                var other = clashing[i == 0 ? 1 : 0].Name;
                var more = clashing.Length - 2;
                yield return new ModelProblem(
                    ContractRules.NativeNames,
                    contract,
                    $"Contract {name} has the native name {NativeName(contract.Name)}, and so " +
                    (more == 0 ? $"does {other}" : $"do {other} and {more} other contract{(more == 1 ? "" : "s")}") +
                    ", compared ignoring letter case and underscores. Every contract's native model is in one generated " +
                    "module: rename all but one of the interfaces.",
                    []);
            }
        }
    }

    // The first of the rules a name breaks: ASCII, then how it starts, then, for a type, its first letter's case.
    // The signature leans on the last one: it writes a built-in value by a word that starts with a lower-case letter
    // and a type by its name, so a type named unit or @int would be written as the built-in value.
    private void CheckName(ISymbol symbol, string what, bool isType = false)
    {
        var name = symbol.Name;
        if (name.Any(c => c is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_')))
        {
            var other = name.First(c => c is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_'));
            Problem(ContractRules.AsciiNames, symbol,
                $"{what} {name} has the character U+{(int)other:X4}. A name in a contract is ASCII: the letters A to Z and " +
                "a to z, the digits 0 to 9 and the underscore, which every native language accepts and compares alike.");
        }
        else if (name.Length == 0 || name[0] is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z'))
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
    // and underscores: native code writes them all in its own casing.
    private void CheckCaseNames(INamedTypeSymbol union, INamedTypeSymbol[] cases)
    {
        var fields = new HashSet<string>(
            _values.PositionalParameters(union, _cancellationToken).Select(field => ContractNames.Key(field.Name)));
        var named = new Dictionary<string, INamedTypeSymbol>();
        foreach (var @case in cases)
        {
            var key = ContractNames.Key(@case.Name);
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

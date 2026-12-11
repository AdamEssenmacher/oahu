using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// The rules of a contract's shape that one list of names, one value or one row says alone: no two members, fields or
/// enum members have one name, an enum has a member and a union a case, OahuUnit is only the whole of an events
/// stream's value, a keyed list's row is a row that is never null, and a row has a positional string Key and no field
/// named Id. The checks are given names, counts and facts, and hold no symbol: they say which rule is broken and at
/// which index, and the caller, who knows what each index stands for, names it and writes the message.
/// </summary>
/// <remarks>
/// Names are compared as values, never by what they name: two names are one as <see cref="ContractNames"/> compares
/// them, and only it. The C# builder gives the names of its symbols, and a signature's reader the names it has; the
/// checks see the same strings either way.
/// </remarks>
internal static partial class ContractChecks
{
    /// <summary>What a <see cref="ShapeFinding"/> says is wrong.</summary>
    internal enum ShapeProblem
    {
        /// <summary>A name is the name of one before it, compared ignoring letter case and underscores.</summary>
        SameName,

        /// <summary>An enum has no member.</summary>
        EmptyEnum,

        /// <summary>A union has no case.</summary>
        EmptyUnion,

        /// <summary>OahuUnit is in a value other than as the whole of an events stream's.</summary>
        UnitOutsideEvents,

        /// <summary>A keyed list's row is nullable.</summary>
        NullableRow,

        /// <summary>A keyed list's row is not a row.</summary>
        NotARow,

        /// <summary>A row has no positional parameter Key.</summary>
        NoKey,

        /// <summary>A row's Key is not a string that is never null.</summary>
        KeyNotString,

        /// <summary>A row has a field named Id.</summary>
        IdField,
    }

    /// <summary>A rule a contract's shape breaks.</summary>
    /// <param name="Rule">The rule's ID, one of <see cref="ContractRules"/>.</param>
    /// <param name="Problem">What is wrong.</param>
    /// <param name="Part">For a row, the part the field is in: 0 for the row's own fields, and a case's index plus 1.</param>
    /// <param name="At">The index of the name or field the rule is broken at, or <see cref="Nothing"/>.</param>
    /// <param name="First">For a name that is another's, the index of the first with that name.</param>
    internal sealed record ShapeFinding(string Rule, ShapeProblem Problem, int Part = Nothing, int At = Nothing, int First = Nothing);

    /// <summary>A row's field, as <see cref="Row"/> reads it.</summary>
    /// <param name="Name">The field's name.</param>
    /// <param name="IsString">Whether its type is a string that is not nullable: what a row's Key is.</param>
    internal sealed record RowField(string Name, bool IsString);

    /// <summary>
    /// OAHU018: each stream or method whose name is the name of one before it, compared ignoring letter case and
    /// underscores, with the first of that name. A name with no key is compared with none.
    /// </summary>
    /// <param name="names">The names of the streams and methods, in declaration order; an editable and its edit are one name.</param>
    /// <returns>
    /// The findings by name, in the order each name first appears, and within one name in the order of the names: of
    /// <c>a, b, A, B, a_</c>, the A and the a_, each at the first a, and then the B.
    /// </returns>
    internal static ImmutableArray<ShapeFinding> MemberNames(IReadOnlyList<string> names) =>
        SameNames(ContractRules.MemberNames, names);

    /// <summary>OAHU033: each field of one record or case whose name is the name of one before it, as <see cref="MemberNames"/> says.</summary>
    /// <param name="names">The names of the record's or case's fields, in order.</param>
    internal static ImmutableArray<ShapeFinding> FieldNames(IReadOnlyList<string> names) =>
        SameNames(ContractRules.FieldNames, names);

    /// <summary>
    /// OAHU032, as far as names say it: an enum with no member, first, and then each member whose name is the name of
    /// one before it, as <see cref="MemberNames"/> says.
    /// </summary>
    /// <param name="names">The names of the enum's members, in declaration order.</param>
    internal static ImmutableArray<ShapeFinding> EnumMembers(IReadOnlyList<string> names) =>
        names.Count == 0
            ? [new ShapeFinding(ContractRules.Enums, ShapeProblem.EmptyEnum)]
            : SameNames(ContractRules.Enums, names);

    /// <summary>OAHU030, as far as a count says it: a union with no case.</summary>
    /// <param name="casesKnown">
    /// How many cases the union may have, known or meant: its cases, a generic one included, and each type declared in it
    /// that derives from it and is no record, which its author meant for a case. This is the one notion the graph has
    /// too, where each such case is a part, and a meant one a part with no field.
    /// </param>
    internal static ImmutableArray<ShapeFinding> UnionCases(int casesKnown) =>
        casesKnown == 0 ? [new ShapeFinding(ContractRules.Unions, ShapeProblem.EmptyUnion)] : [];

    /// <summary>
    /// OAHU021: OahuUnit anywhere in a value, as a list's item, inside lists or nullable, except as the whole of an
    /// events stream's value. A record's, union's or enum's own fields are values of their own, and not looked into.
    /// </summary>
    /// <param name="value">The value's type.</param>
    /// <param name="wholeOfEvents">Whether the value is the whole of an events stream's value.</param>
    internal static ImmutableArray<ShapeFinding> UnitOutsideEvents(ValueTypeModel value, bool wholeOfEvents)
    {
        if (value is { Kind: ValueKind.Unit, IsNullable: false } && wholeOfEvents)
            return [];

        for (ValueTypeModel? at = value; at is not null; at = at.Item)
        {
            if (at.Kind == ValueKind.Unit)
                return [new ShapeFinding(ContractRules.NoValueOutsideEvents, ShapeProblem.UnitOutsideEvents)];
        }

        return [];
    }

    /// <summary>
    /// OAHU009, a keyed list's row that is nullable, and then OAHU037, a row that is read and is not a row: a record or
    /// a union that implements IOahuKeyed. A row is asked whether it is one without its <c>?</c>.
    /// </summary>
    /// <param name="rowNullable">Whether the row's type is nullable.</param>
    /// <param name="rowRead">Whether the row is a value: one that is not is refused on its own, and not asked whether it is a row.</param>
    /// <param name="rowIsRow">Whether the row, without its <c>?</c>, is a record or a union that implements IOahuKeyed.</param>
    internal static ImmutableArray<ShapeFinding> KeyedListRow(bool rowNullable, bool rowRead, bool rowIsRow)
    {
        var findings = ImmutableArray.CreateBuilder<ShapeFinding>();
        if (rowNullable)
            findings.Add(new ShapeFinding(ContractRules.StreamShape, ShapeProblem.NullableRow));
        if (rowRead && !rowIsRow)
            findings.Add(new ShapeFinding(ContractRules.Rows, ShapeProblem.NotARow));
        return findings.ToImmutable();
    }

    /// <summary>
    /// OAHU037, as far as a row's fields say it: its own fields have a Key, which is a string that is not nullable, and
    /// no field of the row is named Id, compared ignoring letter case and underscores. First the Key, at part 0: none,
    /// or the first field named Key, compared as C# binds names; then each field named Id, by part and then by field.
    /// </summary>
    /// <param name="parts">
    /// The row's own fields, as part 0, and for a union that is a row, each of its cases' fields after, in order. A case's
    /// field with the name of one of the union's own, compared as C# binds names, is the union's, and is not read again.
    /// </param>
    internal static ImmutableArray<ShapeFinding> Row(IReadOnlyList<IReadOnlyList<RowField>> parts)
    {
        var findings = ImmutableArray.CreateBuilder<ShapeFinding>();
        IReadOnlyList<RowField> own = parts.Count > 0 ? parts[0] : [];
        var key = Nothing;
        for (var field = 0; field < own.Count && key == Nothing; field++)
        {
            if (ContractNames.Same(own[field].Name, "Key"))
                key = field;
        }

        if (key == Nothing)
            findings.Add(new ShapeFinding(ContractRules.Rows, ShapeProblem.NoKey, Part: 0));
        else if (!own[key].IsString)
            findings.Add(new ShapeFinding(ContractRules.Rows, ShapeProblem.KeyNotString, Part: 0, At: key));

        for (var part = 0; part < parts.Count; part++)
        {
            for (var field = 0; field < parts[part].Count; field++)
            {
                var name = parts[part][field].Name;
                // A case's copy of its union's field is told by ContractNames.Same, where the builder told it by ordinal
                // equality: the two differ only for an empty name, and only a name whose key is "id" reaches the
                // comparison, which is never empty.
                if (ContractNames.Key(name) == "id" && (part == 0 || !own.Any(inherited => ContractNames.Same(inherited.Name, name))))
                    findings.Add(new ShapeFinding(ContractRules.Rows, ShapeProblem.IdField, Part: part, At: field));
            }
        }

        return findings.ToImmutable();
    }

    // Each name that is the name of one before it, with the first of that name: by name, in the order each first
    // appears, and in the order of the names within one, as ContractNames.Group gives them.
    private static ImmutableArray<ShapeFinding> SameNames(string rule, IReadOnlyList<string> names)
    {
        var findings = ImmutableArray.CreateBuilder<ShapeFinding>();
        foreach (var group in ContractNames.Group(Enumerable.Range(0, names.Count), index => names[index]))
        {
            var first = group.First();
            foreach (var other in group.Skip(1))
                findings.Add(new ShapeFinding(rule, ShapeProblem.SameName, At: other, First: first));
        }

        return findings.ToImmutable();
    }
}

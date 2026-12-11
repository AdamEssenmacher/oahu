using AdamE.Oahu.Analyzers.Model;
using Xunit;
using static AdamE.Oahu.Analyzers.Model.ContractChecks;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The rules of a contract's shape, checked on names, counts and facts written by hand: a finding says which rule is
/// broken and at which index, and nothing of the message.
/// </summary>
public sealed class ShapeCheckTests
{
    private const int No = Nothing;

    // Two names are one ignoring ASCII letter case and underscores, and a name a contract may not have is compared with
    // none.
    [Fact]
    public void Names_are_compared_ignoring_letter_case_and_underscores_and_a_name_with_no_key_with_none()
    {
        Assert.Equal([new ShapeFinding(ContractRules.MemberNames, ShapeProblem.SameName, At: 1, First: 0)],
            MemberNames(["Save", "S_AVE"]));
        Assert.Empty(MemberNames(["_Save", "Save", "_Save", "", "", "Sävé", "Sävé"]));
    }

    // The findings go by name, in the order each first appears, and each name's in order: not in the order of the names.
    [Fact]
    public void Clashes_are_given_by_name_in_the_order_each_first_appears()
    {
        string[] names = ["a", "b", "A", "B", "a_", "c"];
        ShapeFinding[] expected =
        [
            new(ContractRules.FieldNames, ShapeProblem.SameName, At: 2, First: 0),
            new(ContractRules.FieldNames, ShapeProblem.SameName, At: 4, First: 0),
            new(ContractRules.FieldNames, ShapeProblem.SameName, At: 3, First: 1),
        ];

        Assert.Equal(expected, FieldNames(names));
        Assert.Equal(expected.Select(finding => finding with { Rule = ContractRules.MemberNames }), MemberNames(names));
        Assert.Equal(expected.Select(finding => finding with { Rule = ContractRules.Enums }), EnumMembers(names));
    }

    [Fact]
    public void No_names_have_no_clash_but_an_enum_with_no_member_is_empty()
    {
        Assert.Empty(MemberNames([]));
        Assert.Empty(FieldNames([]));
        Assert.Equal([new ShapeFinding(ContractRules.Enums, ShapeProblem.EmptyEnum)], EnumMembers([]));
        Assert.Empty(EnumMembers(["Calm", "Busy"]));
    }

    // A case the union may have, known or meant, is a case.
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(3, false)]
    public void A_union_with_no_case_known_or_meant_is_empty(int casesKnown, bool empty) =>
        Assert.Equal(empty ? [new ShapeFinding(ContractRules.Unions, ShapeProblem.EmptyUnion)] : [], UnionCases(casesKnown));

    // OahuUnit is refused in every position but the whole of an events stream's value, and found inside lists however
    // deep and however nullable. A value is written as a signature writes it.
    [Theory]
    [InlineData("bare, as the whole of an events stream's value", "unit", true, false)]
    [InlineData("bare, as any other value", "unit", false, true)]
    [InlineData("nullable, as the whole of an events stream's value", "unit?", true, true)]
    [InlineData("nullable, as any other value", "unit?", false, true)]
    [InlineData("a list's item, as an events stream's value", "list<unit>", true, true)]
    [InlineData("a list's item, as any other value", "list<unit>", false, true)]
    [InlineData("a nullable item of a nullable list", "list<unit?>?", false, true)]
    [InlineData("the item of a list inside a list", "list<list<unit>>", true, true)]
    [InlineData("the item of lists as deep as they go", "list<list<list<list<list<list<list<list<unit>>>>>>>>", false, true)]
    [InlineData("no unit: a string", "string", false, false)]
    [InlineData("no unit: a list of lists of a record named Unit", "list<list<Unit>>", true, false)]
    public void Unit_is_refused_everywhere_but_as_the_whole_of_an_events_stream(string what, string value, bool wholeOfEvents, bool refused)
    {
        Assert.NotEmpty(what);
        Assert.Equal(refused ? [new ShapeFinding(ContractRules.NoValueOutsideEvents, ShapeProblem.UnitOutsideEvents)] : [],
            UnitOutsideEvents(Value(value), wholeOfEvents));
    }

    // A nullable row is the stream's shape, and a row that is not read is not asked whether it is a row.
    [Theory]
    [InlineData(false, true, true, "")]
    [InlineData(true, true, true, "NullableRow")]
    [InlineData(false, true, false, "NotARow")]
    [InlineData(true, true, false, "NullableRow NotARow")]
    [InlineData(false, false, false, "")]
    [InlineData(true, false, false, "NullableRow")]
    public void A_keyed_lists_row_is_never_null_and_is_a_row(bool rowNullable, bool rowRead, bool rowIsRow, string problems)
    {
        var findings = KeyedListRow(rowNullable, rowRead, rowIsRow);

        Assert.Equal(problems, string.Join(" ", findings.Select(finding => finding.Problem)));
        Assert.All(findings, finding => Assert.Equal(
            finding.Problem == ShapeProblem.NullableRow ? ContractRules.StreamShape : ContractRules.Rows, finding.Rule));
    }

    [Fact]
    public void A_row_with_a_string_key_and_no_id_is_a_row() =>
        Assert.Empty(Row([[Field("Key"), Field("Title")]]));

    [Fact]
    public void A_row_with_no_key_is_reported_at_its_own_fields()
    {
        Assert.Equal([new ShapeFinding(ContractRules.Rows, ShapeProblem.NoKey, Part: 0)], Row([[Field("Title")]]));
        Assert.Equal([new ShapeFinding(ContractRules.Rows, ShapeProblem.NoKey, Part: 0)], Row([[]]));
        Assert.Equal([new ShapeFinding(ContractRules.Rows, ShapeProblem.NoKey, Part: 0)], Row([]));
    }

    // Key is compared as C# binds it: a field named like it otherwise is not it, and a case's Key is not the union's.
    [Fact]
    public void The_key_is_the_first_field_named_Key_exactly_of_the_rows_own_fields()
    {
        Assert.Equal([ShapeProblem.NoKey], Row([[Field("K_EY"), Field("key")]]).Select(finding => finding.Problem));
        Assert.Equal([ShapeProblem.NoKey], Row([[Field("Title")], [Field("Key")]]).Select(finding => finding.Problem));
        Assert.Equal([new ShapeFinding(ContractRules.Rows, ShapeProblem.KeyNotString, Part: 0, At: 1)],
            Row([[Field("Title"), Field("Key", isString: false), Field("Key")]]));
    }

    // A key that is nullable or not a string is not a string, never null, which IsString says.
    [Fact]
    public void A_key_that_is_not_a_string_never_null_is_reported_at_the_key() =>
        Assert.Equal([new ShapeFinding(ContractRules.Rows, ShapeProblem.KeyNotString, Part: 0, At: 0)], Row([[Field("Key", isString: false)]]));

    // A field named Id is compared ignoring letter case and underscores, in each part. A case's field with the name of
    // one of the row's own, compared as C# binds it, is the row's, reported there once.
    [Fact]
    public void Each_field_named_Id_is_reported_by_part_and_field_and_a_cases_copy_of_its_unions_is_not()
    {
        var findings = Row(
        [
            [Field("Key"), Field("Id")],
            [Field("Key"), Field("Id"), Field("I_D")],
            [Field("id"), Field("Key")],
        ]);

        Assert.Equal(
        [
            new ShapeFinding(ContractRules.Rows, ShapeProblem.IdField, Part: 0, At: 1),
            new ShapeFinding(ContractRules.Rows, ShapeProblem.IdField, Part: 1, At: 2),
            new ShapeFinding(ContractRules.Rows, ShapeProblem.IdField, Part: 2, At: 0),
        ], findings);
    }

    // The key's finding comes first, then each Id.
    [Fact]
    public void The_keys_finding_comes_before_the_ids() =>
        Assert.Equal([ShapeProblem.NoKey, ShapeProblem.IdField, ShapeProblem.IdField],
            Row([[Field("ID")], [Field("i_d")]]).Select(finding => finding.Problem));

    // Every finding names a rule of the contracts page, and the problem's place is only where the problem says.
    [Fact]
    public void A_finding_has_no_index_it_does_not_need()
    {
        Assert.All(MemberNames(["a", "A"]), finding => Assert.Equal(No, finding.Part));
        Assert.All(EnumMembers([]), finding => Assert.Equal((No, No, No), (finding.Part, finding.At, finding.First)));
        Assert.All(Row([[Field("Id")]]), finding => Assert.Equal(No, finding.First));
    }

    private static RowField Field(string name, bool isString = true) => new(name, isString);

    // A value as a signature writes it: unit, string, a list as list<item>, a record by its name, and ? for nullable.
    private static ValueTypeModel Value(string text) => text switch
    {
        _ when text.EndsWith('?') => Value(text[..^1]) with { IsNullable = true },
        _ when text.StartsWith("list<", StringComparison.Ordinal) => new ValueTypeModel(ValueKind.List, false, Value(text[5..^1])),
        "unit" => new ValueTypeModel(ValueKind.Unit, false),
        "string" => new ValueTypeModel(ValueKind.String, false),
        _ => new ValueTypeModel(ValueKind.Named, false, Name: text),
    };
}

using System.Globalization;
using AdamE.Oahu.Analyzers.Model;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// A value's type has at most eight lists, one inside another. The model cannot hold a deeper type, and reading a
/// contract and reading a signature each refuse one where it is. So whatever goes from a list to its item, as the
/// writer of the signature and the equality of the model do, goes no deeper than eight.
/// </summary>
public sealed partial class ContractModelTests
{
    private const string ListsRule = "A value's type has at most 8 lists, one inside another.";

    // Where a signature writes a value's type, as {0}, with the line and the column the type starts at.
    public static TheoryData<string, string, int, int> WrittenPlaces => new()
    {
        { "a stream's value", "oahu 1 contract Deep\nstream 0 state Top: {0}", 2, 21 },
        { "a method's value", "oahu 1 contract Deep\nmember 0 method Send(value: {0})", 2, 29 },
        { "a record's field", "oahu 1 contract Deep\nstream 0 events Top: Row\ntype Row = record {Cells: {0}}", 3, 27 },
        { "a case's field", "oahu 1 contract Deep\nstream 0 state Top: Shape\ntype Shape = union {Group {Shapes: {0}}}", 3, 36 },
    };

    // Where a contract declares a value's type, as {0}: the member, the types beside the contract, the same place in
    // the signature, and the name of the symbol a problem is reported at.
    public static TheoryData<string, string, string, string, string> DeclaredPlaces => new()
    {
        { "a stream's value", "IOahuState<{0}> Top { get; }", "", "stream 0 state Top: {0}", "Top" },
        { "a method's value", "void Send({0} value);", "", "member 0 method Send(value: {0})", "value" },
        {
            "a record's field", "IOahuEvents<Row> Top { get; }", "public sealed record Row({0} Cells);",
            "stream 0 events Top: Row\ntype Row = record {Cells: {0}}", "Cells"
        },
        {
            "a case's field", "IOahuState<Shape> Top { get; }",
            "public abstract record Shape { public sealed record Group({0} Shapes) : Shape; }",
            "stream 0 state Top: Shape\ntype Shape = union {Group {Shapes: {0}}}", "Shapes"
        },
    };

    [Fact]
    public void The_limit_is_eight_lists_and_each_refusal_says_so()
    {
        Assert.Equal(8, ValueTypeModel.MaxLists);
        Assert.Equal(ListsRule, ValueTypeModel.ListsRule);
    }

    // The model itself holds the rule: a type of nine lists cannot be made, with `new` or as a copy of another. So
    // the rule does not rest on each reader of a contract remembering to count.
    [Fact]
    public void A_type_of_eight_lists_is_made_and_one_of_nine_is_not()
    {
        var item = new ValueTypeModel(ValueKind.Int, true);
        var type = item;
        Assert.Equal(0, type.Lists);
        for (var lists = 1; lists <= 8; lists++)
        {
            type = new ValueTypeModel(ValueKind.List, lists % 2 == 0, type);
            Assert.Equal(lists, type.Lists);
        }

        var made = Assert.Throws<ArgumentException>(() => new ValueTypeModel(ValueKind.List, false, type));
        Assert.StartsWith(ListsRule, made.Message, StringComparison.Ordinal);
        var copied = Assert.Throws<ArgumentException>(() => type with { Item = type });
        Assert.StartsWith(ListsRule, copied.Message, StringComparison.Ordinal);
        Assert.Equal(type, type with { Item = type.Item });

        // What the compiler writes for the record goes from a list to its item with a call, and has eight to make.
        // Its text is not asked for on the small stack: before each call the compiler's ToString checks how much
        // stack is left, and on some platforms a thread of 128 KiB never has what that check asks for.
        var again = new ValueTypeModel(ValueKind.Int, true);
        for (var lists = 1; lists <= 8; lists++)
            again = new ValueTypeModel(ValueKind.List, lists % 2 == 0, again);
        OnASmallStack(() =>
        {
            Assert.NotSame(type, again);
            Assert.Equal(type, again);
            Assert.Equal(type.GetHashCode(), again.GetHashCode());
            return true;
        });
        Assert.Equal(9, type.ToString().Split("ValueTypeModel {").Length - 1);

        // A nullable value is not one more list, and a copy with another item is counted again: it is the type that
        // `new` makes, and takes seven more lists around it and no more.
        Assert.Equal(8, (type with { IsNullable = false }).Lists);
        var one = type with { Item = item };
        Assert.Equal(1, one.Lists);
        Assert.Equal(new ValueTypeModel(ValueKind.List, true, item), one);
        Assert.Equal(new ValueTypeModel(ValueKind.List, true, item).GetHashCode(), one.GetHashCode());
        for (var lists = 2; lists <= 8; lists++)
            one = new ValueTypeModel(ValueKind.List, false, one);
        Assert.Throws<ArgumentException>(() => new ValueTypeModel(ValueKind.List, false, one));
    }

    // Eight lists are read, written back and hashed, and two readings are equal, on a thread with a stack of 128 KiB.
    // Each of these goes from a list to its item with a call, and eight calls is all there can be.
    [Theory]
    [MemberData(nameof(WrittenPlaces))]
    public void Eight_lists_are_read_from_a_signature_written_back_and_hashed(string place, string signature, int line, int column)
    {
        Assert.NotEmpty(place);
        Assert.InRange(line, 2, 3);
        Assert.InRange(column, 1, signature.Length);
        foreach (var (item, nullable) in new[] { ("int", false), ("string?", true) })
        {
            var text = signature.Replace("{0}", Lists(8, "list<", item, nullable), StringComparison.Ordinal);

            var (model, problem, again) = OnASmallStack(() =>
            {
                var (first, refused) = ContractSignature.Parse(text);
                return (first, refused, ContractSignature.Parse(text).Model);
            });

            Assert.Null(problem);
            OnASmallStack(() =>
            {
                Assert.Equal(text, model!.Signature);
                Assert.Equal(ContractSignature.Hash(text), model.Hash);
                Assert.NotSame(model, again);
                Assert.Equal(model, again);
                Assert.Equal(model.GetHashCode(), again!.GetHashCode());
                return true;
            });
        }
    }

    // The ninth list is refused where it starts, whether a list is nullable or not, and however many more follow it:
    // 20,000 of them are refused on a stack of 128 KiB, since the reader stops at the ninth.
    [Theory]
    [MemberData(nameof(WrittenPlaces))]
    public void A_ninth_list_is_refused_in_a_signature_where_it_starts(string place, string signature, int line, int column)
    {
        Assert.NotEmpty(place);
        var expected = new SignatureProblem(
            line, $"At column {(column + (8 * 5)).ToString(CultureInfo.InvariantCulture)}, a list is inside 8 others. {ListsRule}");
        foreach (var (lists, item, nullable) in new[] { (9, "int", false), (9, "string?", true), (10, "int?", false), (20_000, "int", true) })
        {
            var text = signature.Replace("{0}", Lists(lists, "list<", item, nullable), StringComparison.Ordinal);

            var (model, problem) = OnASmallStack(() => ContractSignature.Parse(text));

            Assert.Null(model);
            Assert.Equal(expected, problem);
        }
    }

    [Theory]
    [MemberData(nameof(DeclaredPlaces))]
    public void Eight_lists_are_read_from_a_contract(string place, string member, string types, string signature, string symbol)
    {
        Assert.NotEmpty(place);
        Assert.NotEmpty(symbol);
        foreach (var (item, nullable) in new[] { ("int", false), ("string?", true) })
        {
            var source = Declared(member, types, Lists(8, "OahuList<", item, nullable));

            foreach (var model in Readings(source))
            {
                Assert.Equal(
                    "oahu 1 contract Deep\n" + signature.Replace("{0}", Lists(8, "list<", item, nullable), StringComparison.Ordinal),
                    model.Signature);
            }
        }
    }

    // The ninth list is a problem at the member, parameter or field whose type has it, and there is no model. It is
    // one whether the lists are nullable or not, and whether the type that has it is in source or in an assembly.
    [Theory]
    [MemberData(nameof(DeclaredPlaces))]
    public void A_ninth_list_in_a_contract_is_a_problem_and_there_is_no_model(
        string place, string member, string types, string signature, string symbol)
    {
        Assert.NotEmpty(place);
        Assert.NotEmpty(signature);
        foreach (var (lists, item, nullable) in new[] { (9, "int", false), (9, "string?", true), (12, "int?", true) })
        {
            var source = Declared(member, types, Lists(lists, "OahuList<", item, nullable));

            foreach (var compilation in new[] { Compile(source), OverCompiledTypes(source), OverCompiledTypes(source, reference: true) })
            {
                var (model, problems) = Build(compilation, "Deep.IDeep");

                Assert.Null(model);
                var problem = Assert.Single(problems);
                Assert.Equal("OAHU044", problem.Rule);
                Assert.Equal(ListsRule, problem.Message);
                Assert.Equal(symbol, problem.Symbol.Name);

                // Wherever the type with the ninth list is declared, the problem is placed in the contract's own source.
                var placed = problem.Place(compilation.GetTypeByMetadataName("Deep.IDeep")!, compilation);
                Assert.True(placed.Location.IsInSource);
                Assert.True(compilation.ContainsSyntaxTree(placed.Location.SourceTree!));
            }
        }
    }

    // A record or a union between two lists is another type, and its lists are counted on their own: eight lists of a
    // record whose field is eight lists of a union whose case has eight lists of the record.
    [Fact]
    public void A_record_or_union_between_two_lists_starts_the_count_again()
    {
        var signature = string.Join('\n', [
            "oahu 1 contract Deep",
            $"stream 0 state Top: {Lists(8, "list<", "Row")}",
            $"type Row = record {{Cells: {Lists(8, "list<", "Shape?", nullable: true)}}}",
            $"type Shape = union {{Group {{Rows: {Lists(8, "list<", "Row")}}}}}",
        ]);
        var source = Declared(
            $"IOahuState<{Lists(8, "OahuList<", "Row")}> Top {{ get; }}",
            $"public sealed record Row({Lists(8, "OahuList<", "Shape?", nullable: true)} Cells);\n" +
            $"public abstract record Shape {{ public sealed record Group({Lists(8, "OahuList<", "Row")} Rows) : Shape; }}",
            "");

        var (model, problem) = ContractSignature.Parse(signature);

        Assert.Null(problem);
        Assert.Equal(signature, model!.Signature);
        Assert.All(Readings(source), read => Assert.Equal(signature, read.Signature));
    }

    // `count` lists around an item, each opened as the signature or C# opens one, and each nullable when asked.
    private static string Lists(int count, string open, string item, bool nullable = false) =>
        string.Concat(Enumerable.Repeat(open, count)) + item + string.Concat(Enumerable.Repeat(nullable ? ">?" : ">", count));

    private static string Declared(string member, string types, string type) =>
        "using AdamE.Oahu;\nnamespace Deep;\n[OahuContract]\npublic interface IDeep { " +
        member.Replace("{0}", type, StringComparison.Ordinal) + " }\n" + types.Replace("{0}", type, StringComparison.Ordinal) + "\n";
}

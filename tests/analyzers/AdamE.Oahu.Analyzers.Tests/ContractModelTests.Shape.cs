using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The rules of a contract's shape as the builder reports them from ContractChecks: OahuUnit refused once its whole
/// value is read, leaving nothing of the value recorded, and an enum's two comparisons of each member in their order.
/// </summary>
public sealed partial class ContractModelTests
{
    private const string UnitSource = """
        using AdamE.Oahu;

        namespace Units;

        [OahuContract]
        public interface IScreen
        {
            IOahuEvents<OahuUnit> Pinged { get; }
            IOahuEvents<OahuUnit?> Maybe { get; }
            IOahuEvents<OahuList<OahuUnit>> Many { get; }
            void Take(OahuList<OahuUnit> many);
            void Give(OahuUnit? maybe);
            void Find(Query query);
        }

        public sealed record Query(string Text);
        """;

    // A value that holds OahuUnit anywhere but as the whole of an events stream's value is refused, as a whole: it is
    // a refused value, and no required value and no nullability conflict of it is recorded. The builder keeps these to
    // itself, so they are read through reflection, on a builder that reads one value.
    [Theory]
    [InlineData("Maybe", true)]
    [InlineData("Many", true)]
    [InlineData("many", false)]
    [InlineData("maybe", false)]
    public void A_value_that_holds_unit_outside_events_is_refused_and_leaves_nothing_recorded(string name, bool isStream)
    {
        var (builder, use, type) = OneValue(name);

        var value = MemberValue(builder, use, type, unitAllowed: isStream);

        Assert.Null(value);
        var problem = Assert.Single(Field<List<ModelProblem>>(builder, "_problems"));
        Assert.Equal((ContractRules.NoValueOutsideEvents, name), (problem.Rule, problem.Symbol.Name));
        Assert.Empty(Field<IList>(builder, "_requiredValues"));
        Assert.Empty(Field<IList>(builder, "_nullabilityConflicts"));
        Assert.Contains(type, Field<HashSet<ITypeSymbol>>(builder, "_refusedValues"));
    }

    // What the theory above reads is what the builder records: an events stream of OahuUnit is a value, and a record
    // a method takes is a required value.
    [Fact]
    public void A_value_the_builder_accepts_is_recorded_where_the_theory_above_looks()
    {
        var (builder, use, type) = OneValue("Pinged");
        Assert.Equal(new ValueTypeModel(ValueKind.Unit, false), MemberValue(builder, use, type, unitAllowed: true));
        Assert.Empty(Field<List<ModelProblem>>(builder, "_problems"));
        Assert.Empty(Field<HashSet<ITypeSymbol>>(builder, "_refusedValues"));

        (builder, use, type) = OneValue("query");
        Assert.NotNull(MemberValue(builder, use, type, unitAllowed: false));
        Assert.Single(Field<IList>(builder, "_requiredValues"));
    }

    // Each member is compared with the members before it by number and then by name, and each is reported in its place:
    // a member's number before its name, and an earlier member's problem before a later one's, whichever rule it is.
    [Theory]
    [InlineData("A = 1, B = 1, C = 2, c = 3", "B has the number of A", "c has the name of C")]
    [InlineData("A = 1, a = 2, C = 3, D = 3", "a has the name of A", "D has the number of C")]
    [InlineData("A = 1, a_ = 1", "a_ has the number of A", "a_ has the name of A")]
    public void An_enums_duplicate_numbers_and_names_are_reported_member_by_member(string members, string first, string second)
    {
        var source = "using AdamE.Oahu;\nnamespace Enums;\n[OahuContract]\npublic interface IScreen { IOahuState<Mode> Mode { get; } }\n" +
            $"public enum Mode {{ {members} }}\n";

        var (model, problems) = Build(Compile(source), "Enums.IScreen");

        Assert.Null(model);
        Assert.Collection(problems,
            problem => Assert.StartsWith($"Enum member Mode.{first}", problem.Message, StringComparison.Ordinal),
            problem => Assert.StartsWith($"Enum member Mode.{second}", problem.Message, StringComparison.Ordinal));
        Assert.All(problems, problem => Assert.Equal(ContractRules.Enums, problem.Rule));
    }

    // The rules ContractChecks.CheckShape decides on a model.
    private static readonly HashSet<string> ShapeRules = new(StringComparer.Ordinal)
    {
        ContractRules.StreamShape,
        ContractRules.MemberNames,
        ContractRules.NoValueOutsideEvents,
        ContractRules.Unions,
        ContractRules.Enums,
        ContractRules.FieldNames,
        ContractRules.Rows,
    };

    [Fact]
    public void The_sample_breaks_no_rule_of_the_shape() =>
        Assert.Empty(ShapeFindings(Sample));

    // A row of a rule of the shape breaks that rule once, and a row of any other rule breaks none of the shape's.
    [Theory]
    [MemberData(nameof(LeftToTheBuilder))]
    public void A_text_left_to_the_builder_breaks_the_rule_of_the_shape_it_is_left_for_once(
        string rule, string what, string from, string to, string sourceFrom, string sourceTo)
    {
        Assert.NotEmpty(what);
        _ = (sourceFrom, sourceTo); // The row's change to the sample as C#, which the builder refuses.
        var index = Sample.IndexOf(from, StringComparison.Ordinal);

        var findings = ShapeFindings(Sample.Remove(index, from.Length).Insert(index, to));

        if (ShapeRules.Contains(rule))
            Assert.Equal([rule], findings.Select(finding => finding.Finding.Rule));
        else
            Assert.Empty(findings);
    }

    [Theory]
    [MemberData(nameof(Signatures))]
    public void A_text_near_one_that_breaks_a_rule_breaks_no_rule_of_the_shape(string what, string from, string to)
    {
        Assert.NotEmpty(what);
        var index = Sample.IndexOf(from, StringComparison.Ordinal);

        Assert.Empty(ShapeFindings(Sample.Remove(index, from.Length).Insert(index, to)));
    }

    // Each finding is placed where the model has it: a stream, a method's value, a type, a case and a field.
    [Fact]
    public void Each_shape_finding_is_found_at_its_place_in_the_model()
    {
        var text = Sample
            .Replace("stream 2 list Rows: Row", "stream 2 list Rows: Row?", StringComparison.Ordinal)
            .Replace("member 2 method Find(query: Query)", "member 2 method Find(query: list<unit>)", StringComparison.Ordinal)
            .Replace("Cat {Name: string}", "Cat {Name: string, N_AME: unit}", StringComparison.Ordinal)
            .Replace("type Row = keyed record {Key: string, Tags: list<string?>?}", "type Row = keyed union {A {Key: string, Id: int}, B {Id: int, Key: string}}", StringComparison.Ordinal)
            .Replace("\ntype Query = record {Text: string}", "", StringComparison.Ordinal);
        var (model, problem) = ContractSignature.Parse(text);
        Assert.Null(problem);

        var findings = ContractChecks.CheckShape(model!);

        Assert.Equal(
        [
            (new ContractChecks.ShapePlace(Stream: 2), ContractRules.StreamShape, ContractChecks.ShapeProblem.NullableRow),
            (new ContractChecks.ShapePlace(Member: 2), ContractRules.NoValueOutsideEvents, ContractChecks.ShapeProblem.UnitOutsideEvents),
            (new ContractChecks.ShapePlace(Type: 2, Case: 0), ContractRules.FieldNames, ContractChecks.ShapeProblem.SameName),
            (new ContractChecks.ShapePlace(Type: 2, Case: 0, Field: 1), ContractRules.NoValueOutsideEvents, ContractChecks.ShapeProblem.UnitOutsideEvents),
            (new ContractChecks.ShapePlace(Type: 3), ContractRules.Rows, ContractChecks.ShapeProblem.IdField),
        ], findings.Select(finding => (finding.Place, finding.Finding.Rule, finding.Finding.Problem)));

        // The Id every case has is taken for the union's own, in the first case's order, and reported there once.
        Assert.Equal((0, 1), (findings[4].Finding.Part, findings[4].Finding.At));
    }

    private static ImmutableArray<ContractChecks.ModelShapeFinding> ShapeFindings(string text)
    {
        var (model, problem) = ContractSignature.Parse(text);
        Assert.Null(problem);
        return ContractChecks.CheckShape(model!);
    }

    // A builder of the contract of UnitSource that has read nothing, the stream or parameter of that name, and its value's type.
    private static (object Builder, ISymbol Use, ITypeSymbol Type) OneValue(string name)
    {
        var compilation = Compile(UnitSource);
        var contract = compilation.GetTypeByMetadataName("Units.IScreen")!;
        var use = contract.GetMembers().SelectMany(member => member is IMethodSymbol method ? [.. method.Parameters] : new[] { member })
            .Single(member => member.Name == name);
        var type = ContractModelBuilder.ContractValueType(use)!;
        var builder = typeof(ContractModelBuilder).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single().Invoke(
            [contract, ContractValues.Create(compilation)!, false, TestContext.Current.CancellationToken]);
        return (builder, use, type);
    }

    private static ValueTypeModel? MemberValue(object builder, ISymbol use, ITypeSymbol type, bool unitAllowed) =>
        (ValueTypeModel?)typeof(ContractModelBuilder).GetMethod("MemberValue", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(builder, [type, use, unitAllowed]);

    private static T Field<T>(object builder, string name) =>
        (T)typeof(ContractModelBuilder).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(builder)!;
}

using System.Collections.Immutable;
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
            IOahuEvents<OahuUnit?> Maybe { get; }
            IOahuEvents<OahuList<OahuUnit>> Many { get; }
            void Take(OahuList<OahuUnit> many);
            void Give(OahuUnit? maybe);
        }
        """;

    // A value that holds OahuUnit anywhere but as the whole of an events stream's value is refused, as a whole: it is
    // a refused value, and no required value and no nullability conflict of it is recorded, on a builder that reads
    // that one value. Its OAHU021 is the whole contract's to report, as ContractRulesTests says.
    [Theory]
    [InlineData("Maybe", true)]
    [InlineData("Many", true)]
    [InlineData("many", false)]
    [InlineData("maybe", false)]
    public void A_value_that_holds_unit_outside_events_is_refused_and_leaves_nothing_recorded(string name, bool isStream)
    {
        var (builder, use, type) = OneValue(name);

        var value = builder.MemberValue(type, use, unitAllowed: isStream);

        Assert.Null(value);
        Assert.Equal(0, builder.RequiredValueCount);
        Assert.Equal(0, builder.NullabilityConflictCount);
        Assert.True(builder.IsRefusedValue(type));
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

    // A model keeps no stream's place among the methods but an editable's, so the members' names are compared streams
    // first: of a method declared before a state of its name, the finding is at the method, with the stream first,
    // where the analyzer reports the stream as having the method's name.
    [Fact]
    public void Member_names_are_compared_streams_first()
    {
        var text = Sample.Replace("member 0 method Save()", "member 0 method person()", StringComparison.Ordinal);
        var (model, problem) = ContractSignature.Parse(text);
        Assert.Null(problem);
        string[] names = [.. model!.Streams.Select(stream => stream.Name), .. model.Members.Where(member => member.Kind == MemberKind.Method).Select(member => member.Name)];

        var finding = Assert.Single(ContractChecks.CheckShape(model)).Finding;

        Assert.Equal(ContractRules.MemberNames, finding.Rule);
        Assert.Equal(("person", "Person"), (names[finding.At], names[finding.First]));
    }

    // A clash of the members' names is at no stream, member, type, case or field.
    [Fact]
    public void A_clash_of_member_names_has_no_place()
    {
        var found = Assert.Single(ShapeFindings(Sample.Replace("method Find(query: Query)", "method S_AVE(query: Query)", StringComparison.Ordinal)));

        Assert.Equal(ContractRules.MemberNames, found.Finding.Rule);
        Assert.Same(ContractChecks.ShapePlace.None, found.Place);
        Assert.Equal(
            (ContractChecks.Nothing, ContractChecks.Nothing, ContractChecks.Nothing, ContractChecks.Nothing, ContractChecks.Nothing),
            (found.Place.Stream, found.Place.Member, found.Place.Type, found.Place.Case, found.Place.Field));
    }

    private static ImmutableArray<ContractChecks.ModelShapeFinding> ShapeFindings(string text)
    {
        var (model, problem) = ContractSignature.Parse(text);
        Assert.Null(problem);
        return ContractChecks.CheckShape(model!);
    }

    // A builder of the contract of UnitSource that has read nothing, the stream or parameter of that name, and its value's type.
    private static (ContractModelBuilder Builder, ISymbol Use, ITypeSymbol Type) OneValue(string name)
    {
        var compilation = Compile(UnitSource);
        var contract = compilation.GetTypeByMetadataName("Units.IScreen")!;
        var use = contract.GetMembers().SelectMany(member => member is IMethodSymbol method ? [.. method.Parameters] : new[] { member })
            .Single(member => member.Name == name);
        var builder = new ContractModelBuilder(contract, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);
        var type = use is IParameterSymbol parameter ? parameter.Type : ((INamedTypeSymbol)((IPropertySymbol)use).Type).TypeArguments[0];
        return (builder, use, type);
    }
}

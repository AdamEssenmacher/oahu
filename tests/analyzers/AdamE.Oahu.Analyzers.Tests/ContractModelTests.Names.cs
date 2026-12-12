using AdamE.Oahu.Analyzers.Model;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The rules of names checked on a model read from a signature: one contract's types and cases, and the contracts of
/// an app with each other.
/// </summary>
public sealed partial class ContractModelTests
{
    [Fact]
    public void The_sample_breaks_no_rule_of_names() =>
        Assert.Empty(NameFindings(Sample));

    // A row of OAHU022 or OAHU042 breaks that rule once, a case named as its keyed union's Key among them, and a row of
    // any other rule breaks none of them.
    [Theory]
    [MemberData(nameof(LeftToTheBuilder))]
    public void A_text_left_to_the_builder_breaks_the_rule_of_names_it_is_left_for_once(
        string rule, string what, string from, string to, string sourceFrom, string sourceTo)
    {
        _ = (what, sourceFrom, sourceTo); // The row's name, and its change to the sample as C#, which the builder refuses.
        var index = Sample.IndexOf(from, StringComparison.Ordinal);

        var findings = NameFindings(Sample.Remove(index, from.Length).Insert(index, to));

        if (rule is ContractRules.TypeNames or ContractRules.CaseNames)
            Assert.Equal([rule], findings.Select(finding => finding.Finding.Rule));
        else
            Assert.Empty(findings);
    }

    // A keyed union's Key, the field every case has named Key, is the union's own: a case with its name has the name of
    // a field of its union. Another field every case has is not known to be the union's, and a case with its name is
    // left to the builder.
    [Theory]
    [InlineData("keyed union {K_EY {Key: string}, Card {Key: string}}", "K_EY")]
    [InlineData("keyed union {Card {kEY: string, Tag: string}, T_AG {kEY: string, Tag: string}}", "")]
    [InlineData("union {K_EY {Key: string}, Card {Key: string}}", "")]
    public void A_case_named_as_its_keyed_unions_Key_has_the_name_of_a_field_of_its_union(string union, string found)
    {
        var text = Sample.Replace("keyed record {Key: string, Tags: list<string?>?}", union, StringComparison.Ordinal);
        Assert.NotEqual(Sample, text);
        var (model, problem) = ContractSignature.Parse(text);
        Assert.Null(problem);

        var findings = ContractChecks.CheckNames(model!);

        var row = model!.Types.Select((type, index) => (type.Name, index)).Single(type => type.Name == "Row").index;
        Assert.Equal(
            found.Length == 0 ? [] : [(new ContractChecks.ShapePlace(Type: row), ContractChecks.NameProblem.UnionsFieldName, found)],
            findings.Select(finding => (finding.Place, finding.Finding.Problem, model.Types[row].Cases[finding.Finding.At].Name)));
    }

    [Theory]
    [MemberData(nameof(Signatures))]
    public void A_text_near_one_that_breaks_a_rule_breaks_no_rule_of_names(string what, string from, string to)
    {
        Assert.NotEmpty(what);
        var index = Sample.IndexOf(from, StringComparison.Ordinal);

        Assert.Empty(NameFindings(Sample.Remove(index, from.Length).Insert(index, to)));
    }

    // A case's findings are at its union, by the cases' indexes; the types' are at no place, by the types' indexes.
    [Fact]
    public void Each_name_finding_is_found_at_its_place_in_the_model()
    {
        var text = Sample
            .Replace("Pet = union {Cat {Name: string}, Dog {}}", "Pet = union {Cat {Name: string}, P_ET {}, C_AT {}}", StringComparison.Ordinal)
            .Replace("{Text: string}", "{Text: string, More: S_creen, Again: MOOD}\ntype S_creen = enum {A}\ntype MOOD = enum {B}", StringComparison.Ordinal);
        var (model, problem) = ContractSignature.Parse(text);
        Assert.Null(problem);

        var findings = ContractChecks.CheckNames(model!);

        var pet = model!.Types.Select((type, index) => (type.Name, index)).Single(type => type.Name == "Pet").index;
        Assert.Equal(
            [
                (new ContractChecks.ShapePlace(Type: pet), ContractChecks.NameProblem.UnionsName, "P_ET", ""),
                (new ContractChecks.ShapePlace(Type: pet), ContractChecks.NameProblem.SameName, "C_AT", "Cat"),
                (ContractChecks.ShapePlace.None, ContractChecks.NameProblem.SameName, "MOOD", "Mood"),
                (ContractChecks.ShapePlace.None, ContractChecks.NameProblem.ContractsNativeName, "S_creen", ""),
            ],
            findings.Select(found => (found.Place, found.Finding.Problem,
                found.Place.Type == ContractChecks.Nothing ? model.Types[found.Finding.At].Name : model.Types[pet].Cases[found.Finding.At].Name,
                found.Finding.First == ContractChecks.Nothing ? "" :
                    found.Place.Type == ContractChecks.Nothing ? model.Types[found.Finding.First].Name : model.Types[pet].Cases[found.Finding.First].Name)));
    }

    private const string Other = """
        oahu 1 contract Other
        stream 0 state Person: Person
        type Person = record {Name: string}
        """;

    private const string Third = """
        oahu 1 contract Third
        stream 0 state Shown: Screen
        type Screen = record {Name: string}
        """;

    // Two contracts that use one type, its line the same in both, do not clash; two types of one name and two lines
    // do, each at the contract that uses it; and a type with another contract's native name clashes with it.
    [Fact]
    public void Contracts_clash_by_their_types_lines_and_native_names()
    {
        var (sample, other, third) = (Parsed(Sample), Parsed(Other), Parsed(Third));
        var same = Parsed(Other.Replace("contract Other", "contract Again", StringComparison.Ordinal)
            .Replace("{Name: string}", "{First: string, Mood: Mood, Pet: Pet?}\ntype Mood = enum {Calm, Busy}\ntype Pet = union {Cat {Name: string}, Dog {}}", StringComparison.Ordinal));

        Assert.Empty(ContractChecks.CheckAcrossContracts([("App", "App.IScreen", sample), ("App", "App.IAgain", same)], TestContext.Current.CancellationToken).Findings);

        var across = ContractChecks.CheckAcrossContracts([("App", "App.IScreen", sample), ("Lib", "Lib.IOther", other), ("Lib", "Lib.IThird", third)], TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                (ContractChecks.AcrossProblem.OthersTypeName, "App.IScreen", "Person", "Lib.IOther"),
                (ContractChecks.AcrossProblem.OthersTypeName, "Lib.IOther", "Person", "App.IScreen"),
                (ContractChecks.AcrossProblem.OthersNativeName, "Lib.IThird", "Screen", "App.IScreen"),
            ],
            across.Findings.Select(finding => (finding.Problem, across.Contracts[finding.Contract].FullName,
                across.Types[across.Uses[finding.Contract][finding.Use]].Name, across.Contracts[finding.OtherContract].FullName)));
        Assert.All(across.Findings, finding => Assert.Equal(1, finding.Count));
    }

    // Contracts of one native name are ordered by assembly and then full name, whatever order they are given in, and
    // each finding names the first of the others and counts the rest. Y and Z use one Person, of one line, and X and W
    // each another; the Persons are ordered by their lines. V's Screen is its own native name, compared with nothing.
    [Fact]
    public void The_findings_across_contracts_do_not_depend_on_the_order_they_are_given_in()
    {
        (string Assembly, string FullName, ContractModel Model)[] contracts =
        [
            ("B", "Z.IScreen", Parsed(Sample)),
            ("A", "Y.IScreen", Parsed(Sample)),
            ("A", "X.IOther", Parsed(Other)),
            ("B", "W.IOther", Parsed(Other.Replace("Name: string", "Name: int", StringComparison.Ordinal))),
            ("A", "V.IScreen", Parsed(Third.Replace("contract Third", "contract SCREEN", StringComparison.Ordinal))),
        ];

        IEnumerable<string> Said(ContractChecks.AcrossContracts across) => across.Findings.Select(finding =>
            $"{finding.Problem} {Named(across, finding.Contract)} {(finding.Use < 0 ? "" : across.Types[across.Uses[finding.Contract][finding.Use]].Name)} " +
            $"{Named(across, finding.OtherContract)} {finding.Count}");
        static string Named(ContractChecks.AcrossContracts across, int contract) =>
            $"{across.Contracts[contract].Assembly}:{across.Contracts[contract].FullName}";

        var forward = Said(ContractChecks.CheckAcrossContracts(contracts, TestContext.Current.CancellationToken)).ToArray();

        Assert.Equal(forward, Said(ContractChecks.CheckAcrossContracts([.. contracts.Reverse()], TestContext.Current.CancellationToken)));
        Assert.Equal(forward, Said(ContractChecks.CheckAcrossContracts([contracts[2], contracts[4], contracts[0], contracts[3], contracts[1]], TestContext.Current.CancellationToken)));
        Assert.Equal(
            [
                "SameNativeName A:V.IScreen  A:Y.IScreen 2",
                "SameNativeName A:X.IOther  B:W.IOther 1",
                "OthersTypeName A:X.IOther Person A:Y.IScreen 2",
                "SameNativeName A:Y.IScreen  A:V.IScreen 2",
                "OthersTypeName A:Y.IScreen Person B:W.IOther 2",
                "SameNativeName B:W.IOther  A:X.IOther 1",
                "OthersTypeName B:W.IOther Person A:Y.IScreen 2",
                "SameNativeName B:Z.IScreen  A:V.IScreen 2",
                "OthersTypeName B:Z.IScreen Person B:W.IOther 2",
            ],
            forward);
    }

    // Two contracts use a Person of one line, {Mood: Mood}, but each holds its own Mood: the two Persons are two types,
    // and clash, as the builder finds them, and so do the two Moods, given in either order.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Types_of_one_line_that_hold_types_that_differ_are_two_types(bool aFirst)
    {
        var a = ("App", "App.IA", Parsed("oahu 1 contract A\nstream 0 state Shown: Person\ntype Person = record {Mood: Mood}\ntype Mood = enum {Calm}"));
        var b = ("App", "App.IB", Parsed("oahu 1 contract B\nstream 0 state Shown: Person\ntype Person = record {Mood: Mood}\ntype Mood = enum {Busy}"));

        var across = ContractChecks.CheckAcrossContracts(aFirst ? [a, b] : [b, a], TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                "App.IA Person App.IB Person",
                "App.IA Mood App.IB Mood",
                "App.IB Person App.IA Person",
                "App.IB Mood App.IA Mood",
            ],
            across.Findings.Select(finding =>
            {
                Assert.Equal((ContractChecks.AcrossProblem.OthersTypeName, 1), (finding.Problem, finding.Count));
                return $"{across.Contracts[finding.Contract].FullName} {across.Types[across.Uses[finding.Contract][finding.Use]].Name} " +
                    $"{across.Contracts[finding.OtherContract].FullName} {across.Types[finding.OtherType].Name}";
            }));
    }

    // Types that hold themselves, directly or through each other, are compared through all they reach: two contracts
    // that use one Node, which holds itself and a Leaf that holds it, share both; a third whose Leaf differs has another
    // Node and another Leaf.
    [Fact]
    public void Types_that_hold_themselves_are_compared_through_all_they_reach()
    {
        const string Text = "oahu 1 contract {0}\nstream 0 state Shown: Node\ntype Node = record {{Next: Node?, Leaf: Leaf?}}\n" +
            "type Leaf = record {{Back: Node?, Mark: {1}}}";
        var model = Parsed(string.Format(System.Globalization.CultureInfo.InvariantCulture, Text, "A", "int"));

        var across = ContractChecks.CheckAcrossContracts(
        [
            ("App", "App.IA", model),
            ("App", "App.IB", Parsed(string.Format(System.Globalization.CultureInfo.InvariantCulture, Text, "B", "int"))),
            ("App", "App.IC", Parsed(string.Format(System.Globalization.CultureInfo.InvariantCulture, Text, "C", "string"))),
        ], TestContext.Current.CancellationToken);

        Assert.Equal(4, across.Types.Length);
        Assert.Equal(
            [
                "App.IA Node 1", "App.IA Leaf 1", "App.IB Node 1", "App.IB Leaf 1", "App.IC Node 1", "App.IC Leaf 1",
            ],
            across.Findings.Select(finding =>
                $"{across.Contracts[finding.Contract].FullName} {across.Types[across.Uses[finding.Contract][finding.Use]].Name} {finding.Count}"));
    }

    // The checks across contracts take a token, and a cancelled one stops them before they compare a contract.
    [Fact]
    public void A_cancelled_token_stops_the_checks_across_contracts()
    {
        var model = Parsed(Sample);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            ContractChecks.CheckAcrossContracts([("App", "App.IScreen", model), ("Lib", "Lib.IScreen", model)], cancelled.Token));
        Assert.Throws<OperationCanceledException>(() =>
            ContractChecks.NativeNames([new ContractChecks.AcrossContract("App", "Screen", [])], [], cancelled.Token));
    }

    private static ContractModel Parsed(string text)
    {
        var (model, problem) = ContractSignature.Parse(text);
        Assert.Null(problem);
        return model!;
    }

    private static IEnumerable<ContractChecks.ModelNameFinding> NameFindings(string text) => ContractChecks.CheckNames(Parsed(text));
}

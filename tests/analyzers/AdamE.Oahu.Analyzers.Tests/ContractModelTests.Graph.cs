using AdamE.Oahu.Analyzers.Model;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The rules across a contract's records and unions, checked on the graph of a model read from a signature: a text
/// that breaks one of them is found to break it alone, and a text that breaks none of them breaks none.
/// </summary>
public sealed partial class ContractModelTests
{
    // The rules ContractChecks.CheckGraph decides.
    private static readonly HashSet<string> GraphRules = new(StringComparer.Ordinal)
    {
        ContractRules.Buildable,
        ContractRules.Cycles,
        ContractRules.ListItems,
        ContractRules.ZeroByteConstruction,
        ContractRules.MinimumWireDepth,
    };

    [Fact]
    public void The_sample_breaks_no_rule_of_the_graph() =>
        Assert.Empty(GraphFindings(Sample));

    // A row of a rule of the graph breaks that rule once, and a row of any other rule breaks none of the graph's.
    [Theory]
    [MemberData(nameof(LeftToTheBuilder))]
    public void A_text_left_to_the_builder_breaks_the_rule_of_the_graph_it_is_left_for_once(
        string rule, string what, string from, string to, string sourceFrom, string sourceTo)
    {
        Assert.NotEmpty(what);
        _ = (sourceFrom, sourceTo); // The row's change to the sample as C#, which the builder refuses.
        var index = Sample.IndexOf(from, StringComparison.Ordinal);

        var findings = GraphFindings(Sample.Remove(index, from.Length).Insert(index, to));

        if (GraphRules.Contains(rule))
            Assert.Equal([rule], findings.Select(finding => finding.Rule));
        else
            Assert.Empty(findings);
    }

    [Theory]
    [MemberData(nameof(Signatures))]
    public void A_text_near_one_that_breaks_a_rule_breaks_no_rule_of_the_graph(string what, string from, string to)
    {
        Assert.NotEmpty(what);
        var index = Sample.IndexOf(from, StringComparison.Ordinal);

        Assert.Empty(GraphFindings(Sample.Remove(index, from.Length).Insert(index, to)));
    }

    // A required value, a list and a field are each found where the model uses them.
    [Fact]
    public void Each_use_is_found_at_its_place_in_the_model()
    {
        var index = Sample.IndexOf("{Text: string}", StringComparison.Ordinal);
        var text = Sample.Remove(index, "{Text: string}".Length)
            .Insert(index, "{Next: D1, Marks: list<list<Mark>?>}\n" +
                string.Join("\n", Enumerable.Range(1, 64).Select(i => $"type D{i} = record {{Next: D{i + 1}}}")) +
                "\ntype D65 = record {N: int}\ntype Mark = record {}");
        var (model, problem) = ContractSignature.Parse(text);
        Assert.Null(problem);
        var graph = ContractChecks.GraphOf(model!);

        var findings = ContractChecks.CheckGraph(graph, TestContext.Current.CancellationToken);

        Assert.Equal([ContractRules.MinimumWireDepth, ContractRules.ListItems], findings.Select(finding => finding.Rule));
        Assert.Equal(new ContractChecks.ValuePlace(Member: 2), graph.Required[findings[0].Use]);
        Assert.Equal("Query", graph.Names[findings[0].Node]);
        Assert.Equal(66, findings[0].Depth);
        var query = graph.Names.IndexOf("Query");
        Assert.Equal(new ContractChecks.ValuePlace(Node: query, Part: 0, Field: 1), graph.Lists[findings[1].Use]);
        Assert.Equal("Mark", graph.Names[findings[1].Node]);
    }

    private static IEnumerable<ContractChecks.GraphFinding> GraphFindings(string text)
    {
        var (model, problem) = ContractSignature.Parse(text);
        Assert.Null(problem);
        return ContractChecks.CheckGraph(ContractChecks.GraphOf(model!), TestContext.Current.CancellationToken);
    }
}

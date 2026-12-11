using System.Collections.Immutable;
using AdamE.Oahu.Analyzers.Model;
using Xunit;
using static AdamE.Oahu.Analyzers.Model.ContractChecks;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The rules across a contract's records and unions, checked on graphs written by hand: a node is an index, and a part
/// holds the nodes of its fields, or <see cref="Nothing"/> for a field that holds none.
/// </summary>
public sealed class GraphCheckTests
{
    private const int No = Nothing;

    [Fact]
    public void The_limit_is_the_runtimes() =>
        Assert.Equal(AdamE.Oahu.Wire.OahuFormat.MaxNestingDepth, MaxWireDepth);

    [Fact]
    public void A_record_that_holds_itself_is_reported_with_its_way_back()
    {
        var finding = Assert.Single(Check(Graph([Record(No, 0)])));

        Assert.Equal(new GraphFinding(ContractRules.Cycles, 0, WayBack: [new GraphStep(0, 0, 1, 0)], SetSize: 1), finding,
            FindingComparer.Instance);
    }

    [Fact]
    public void A_record_alone_that_does_not_hold_itself_is_on_no_cycle() =>
        Assert.Empty(Check(Graph([Record(No, 1), Record(No)])));

    [Fact]
    public void A_ring_is_reported_once_at_the_record_chosen_with_the_whole_way()
    {
        var finding = Assert.Single(Check(Graph([Record(1), Record(2), Record(0)]), set => set[1]));

        Assert.Equal(ContractRules.Cycles, finding.Rule);
        Assert.Equal(1, finding.Node);
        Assert.Equal([new GraphStep(1, 0, 0, 2), new GraphStep(2, 0, 0, 0), new GraphStep(0, 0, 0, 1)], finding.WayBack);
        Assert.Equal(3, finding.SetSize);
    }

    // The way back is the shortest; the records of the set it does not go through are counted.
    [Fact]
    public void A_set_larger_than_its_way_back_is_counted_whole()
    {
        var finding = Assert.Single(Check(Graph([Record(1), Record(2, 0), Record(1)])));

        Assert.Equal(0, finding.Node);
        Assert.Equal([new GraphStep(0, 0, 0, 1), new GraphStep(1, 0, 1, 0)], finding.WayBack);
        Assert.Equal(3, finding.SetSize);
    }

    // The set of 1 and 2 closes before the set of 0 and 3: each is given to the chooser once, its records in node order,
    // and the findings are in node order.
    [Fact]
    public void Each_set_is_given_to_the_chooser_once_in_node_order()
    {
        var calls = new List<int[]>();
        var findings = Check(Graph([Record(1, 3), Record(2), Record(1), Record(0)]), set =>
        {
            calls.Add([.. set]);
            return set[set.Count - 1];
        });

        Assert.Equal(2, calls.Count);
        Assert.Equal([[0, 3], [1, 2]], calls.OrderBy(call => call[0]));
        Assert.NotEqual([[0, 3], [1, 2]], calls);
        Assert.Equal([2, 3], findings.Select(finding => finding.Node));
        Assert.All(findings, finding => Assert.Equal(ContractRules.Cycles, finding.Rule));
    }

    [Fact]
    public void A_chooser_that_gives_a_record_of_no_set_is_refused() =>
        Assert.Throws<ArgumentException>(() => Check(Graph([Record(1), Record(0), Record(No)]), _ => 2));

    [Fact]
    public void A_union_whose_every_case_holds_it_is_reported_with_the_field_of_each_case_that_blocks()
    {
        var finding = Assert.Single(Check(Graph([Union([No, 0], [0, 0])])));

        Assert.Equal(ContractRules.Buildable, finding.Rule);
        Assert.Equal(0, finding.Node);
        Assert.Equal([1, 0], finding.Blocking);
    }

    // A union that holds itself through a union that can be built is not reported: the way back is broken there. The
    // union it holds that cannot be built is, and not the one that holds it.
    [Fact]
    public void A_union_that_holds_itself_through_a_union_that_can_be_built_is_not_reported()
    {
        Assert.Empty(Check(Graph([Union([1]), Union([0], [])])));

        var finding = Assert.Single(Check(Graph([Union([1, 2]), Union([0], []), Union([2])])));
        Assert.Equal((ContractRules.Buildable, 2), (finding.Rule, finding.Node));
    }

    // That a union has no case is a rule of its own: here it is no cycle, and a record that holds it is not reported.
    [Fact]
    public void A_union_with_no_case_is_reported_by_nothing_here() =>
        Assert.Empty(Check(Graph([Union(), Record(0)], required: [0, 1])));

    // A record that holds itself is reported, and taken as built: a union with a case that holds it ends once it does.
    [Fact]
    public void A_union_with_a_case_that_holds_a_record_on_a_cycle_is_not_reported()
    {
        var finding = Assert.Single(Check(Graph([Union([1], [0]), Record(1)])));

        Assert.Equal((ContractRules.Cycles, 1), (finding.Rule, finding.Node));
    }

    [Theory]
    [InlineData(MaxWireDepth, false)]
    [InlineData(MaxWireDepth + 1, true)]
    public void A_required_value_deeper_than_the_wire_allows_is_reported(int levels, bool reported)
    {
        var findings = Check(Graph(Chain(levels), required: [No, 0]));

        if (reported)
            Assert.Equal(new GraphFinding(ContractRules.MinimumWireDepth, 0, Use: 1, Depth: levels), Assert.Single(findings), FindingComparer.Instance);
        else
            Assert.Empty(findings);
    }

    // A required value with no node is skipped, and the others keep their indexes as uses.
    [Fact]
    public void A_required_value_with_no_node_is_skipped_and_the_others_keep_their_uses()
    {
        var nodes = Chain(MaxWireDepth + 1);

        var findings = Check(Graph(nodes, required: [0, No, 0]));

        Assert.Equal([(0, 0), (0, 2)], findings.Select(finding => (finding.Node, finding.Use)));
        Assert.All(findings, finding => Assert.Equal((ContractRules.MinimumWireDepth, MaxWireDepth + 1), (finding.Rule, finding.Depth)));
        Assert.Equal(
            Check(Graph(nodes, required: [0, 0])).Select(finding => (finding.Rule, finding.Node, finding.Depth)),
            findings.Select(finding => (finding.Rule, finding.Node, finding.Depth)));
    }

    // A record on a cycle is taken at depth 1, however its cycle is fixed: a chain of 63 records that ends at one
    // holding itself is 64 levels, and one more record is too deep.
    [Theory]
    [InlineData(MaxWireDepth - 1, false)]
    [InlineData(MaxWireDepth, true)]
    public void A_record_on_a_cycle_is_taken_at_depth_one(int chain, bool tooDeep)
    {
        var nodes = Enumerable.Range(0, chain).Select(i => Record(i + 1)).Append(Record(chain)).ToArray();

        var findings = Check(Graph(nodes, required: [0]));

        string[] rules = tooDeep ? [ContractRules.MinimumWireDepth, ContractRules.Cycles] : [ContractRules.Cycles];
        Assert.Equal(rules, findings.Select(finding => finding.Rule));
        Assert.Equal(chain, findings[^1].Node);
        if (tooDeep)
            Assert.Equal(MaxWireDepth + 1, findings[0].Depth);
    }

    // Query holds a Group of 3 Blocks of 4 Parts of 4 Quads of 4 Leaves: 256 records for the Group, 257 with Query.
    [Fact]
    public void A_record_that_constructs_more_than_256_records_from_no_bytes_is_reported_and_not_what_holds_it()
    {
        var finding = Assert.Single(Check(Graph([Record(1), Record(2), Record(3, 3, 3), Record(4, 4, 4, 4), Record(5, 5, 5, 5), Record(6, 6, 6, 6), Record()])));

        Assert.Equal((ContractRules.ZeroByteConstruction, 1), (finding.Rule, finding.Node));
        Assert.Empty(Check(Graph([Record(1, 1, 1), Record(2, 2, 2, 2), Record(3, 3, 3, 3), Record(4, 4, 4, 4), Record()])));
    }

    // A field that holds a record twice constructs it twice: two fields of a Block of 128 make 257.
    [Fact]
    public void A_field_held_twice_counts_twice()
    {
        var finding = Assert.Single(Check(Graph([Record(1, 1), Record([.. Enumerable.Repeat(2, 127)]), Record()])));

        Assert.Equal((ContractRules.ZeroByteConstruction, 0), (finding.Rule, finding.Node));
    }

    // The zero-byte closure reports in the order its queue gives: a record of many fields of a record with none is
    // found before a deep one listed before it.
    [Fact]
    public void Records_over_budget_are_reported_in_the_order_the_closure_finds_them()
    {
        // 0 holds 1, whose 3 Blocks hold 4 Parts of 4 Quads of 4 Leaves: 257 at depth 6. 6 holds 257 Leaves: 258 at depth 2.
        var nodes = new[] { Record(1), Record(2, 2, 2), Record(3, 3, 3, 3), Record(4, 4, 4, 4), Record(5, 5, 5, 5), Record(), Record([.. Enumerable.Repeat(5, 257)]) };

        var findings = Check(Graph(nodes));

        Assert.Equal([6, 0], findings.Select(finding => finding.Node));
        Assert.All(findings, finding => Assert.Equal(ContractRules.ZeroByteConstruction, finding.Rule));
    }

    // Records that the same visit queues at one depth are reported in node order: Zed, of 257 Leaves, and Ay, of 300,
    // both wait for Leaf alone, and Zed is listed first.
    [Fact]
    public void Records_over_budget_at_one_depth_are_reported_in_node_order()
    {
        var findings = Check(Graph([Record([.. Enumerable.Repeat(2, 257)]), Record([.. Enumerable.Repeat(2, 300)]), Record()]));

        Assert.Equal([0, 1], findings.Select(finding => finding.Node));
        Assert.All(findings, finding => Assert.Equal(ContractRules.ZeroByteConstruction, finding.Rule));
    }

    // The same through the builder: the records over budget are reported in the order the contract reaches them.
    [Fact]
    public void The_builder_reports_records_over_budget_at_one_depth_in_the_order_they_are_reached()
    {
        string Fields(int count) => string.Join(", ", Enumerable.Range(0, count).Select(i => $"Leaf L{i}"));
        var compilation = GeneratorCompilations.Compile($$"""
            #nullable enable
            namespace App.Screens
            {
                [global::AdamE.Oahu.OahuContract]
                public interface IScreen { void Take(Holder value); }

                public sealed record Holder(Zed? Z, Ay? A);

                public sealed record Zed({{Fields(257)}});

                public sealed record Ay({{Fields(300)}});

                public sealed record Leaf;
            }
            """);
        var contract = compilation.GetTypeByMetadataName("App.Screens.IScreen")!;

        var (model, problems) = ContractModelBuilder.Build(
            contract, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);

        Assert.Null(model);
        Assert.Equal([$"{ContractRules.ZeroByteConstruction} Zed", $"{ContractRules.ZeroByteConstruction} Ay"],
            problems.Select(problem => $"{problem.Rule} {problem.Symbol.Name}"));
    }

    [Fact]
    public void A_list_of_a_record_that_is_no_bytes_is_reported_and_not_one_of_a_record_of_unknown_fields_or_a_union()
    {
        var unknown = new GraphNode(false, true, [new GraphPart([])]);
        var nodes = new[] { Record(), unknown, Record(1), Union(Array.Empty<int>()), Record(0, 0) };

        var findings = Check(Graph(nodes, lists: [No, 1, 2, 3, 0, 4]));

        Assert.Equal([(4, 0), (5, 4)], findings.Select(finding => (finding.Use, finding.Node)));
        Assert.All(findings, finding => Assert.Equal(ContractRules.ListItems, finding.Rule));
    }

    [Fact]
    public void The_findings_are_in_the_order_of_the_problems()
    {
        // 0 a union of no case that ends; 1 a record on a cycle; 2 to 66 a chain of 65; 67 a record of 257 Leaves; 68 a Leaf.
        var nodes = new List<GraphNode> { Union([0]), Record(1) };
        nodes.AddRange(Chain(MaxWireDepth + 1).Select(node => new GraphNode(false, false, [new GraphPart([.. node.Parts[0].Holds.Select(held => held == No ? No : held + 2)])])));
        nodes.Add(Record([.. Enumerable.Repeat(68, 257)]));
        nodes.Add(Record());

        var findings = Check(Graph([.. nodes], required: [2], lists: [68]));

        Assert.Equal(
            [(ContractRules.MinimumWireDepth, 2), (ContractRules.Buildable, 0), (ContractRules.Cycles, 1), (ContractRules.ZeroByteConstruction, 67), (ContractRules.ListItems, 68)],
            findings.Select(finding => (finding.Rule, finding.Node)));
    }

    // Each walk keeps its own stack.
    [Fact]
    public void A_chain_and_a_ring_of_100_000_records_are_walked_without_the_threads_stack()
    {
        const int count = 100_000;

        var deep = Assert.Single(Check(Graph(Chain(count), required: [0])));
        var ring = Assert.Single(Check(Graph([.. Enumerable.Range(0, count).Select(i => Record((i + 1) % count))])));

        Assert.Equal(count, deep.Depth);
        Assert.Equal(count, ring.WayBack.Length);
        Assert.Equal(count, ring.SetSize);
    }

    [Fact]
    public void The_checks_stop_when_cancelled()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() => CheckGraph(Graph([Record()]), set => set[0], cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => Components([0], _ => [], cancelled.Token));
    }

    // Where there is no way back within the nodes WayBack is told to stay in, it gives none. CheckGraph cannot reach this:
    // it asks only for a way back among the records of a set that hold each other, which always has one. Were there
    // none, it would report nothing for the set; that is read in its code, not asserted here.
    [Fact]
    public void Where_there_is_no_way_back_none_is_given()
    {
        var graph = Graph([Record(1), Record(0)]);

        Assert.True(WayBack(graph, 0, node => node == 0, TestContext.Current.CancellationToken).IsDefault);
        Assert.True(WayBack(Graph([Record(1), Record(No)]), 0, _ => true, TestContext.Current.CancellationToken).IsDefault);
        Assert.Equal(2, WayBack(graph, 0, _ => true, TestContext.Current.CancellationToken).Length);
    }

    // Of two ways back of one length, the one found first is given: by part, and then by field.
    [Fact]
    public void Of_two_ways_back_of_one_length_the_first_by_part_and_field_is_given()
    {
        Assert.Equal([new GraphStep(0, 0, 0, 1), new GraphStep(1, 0, 0, 0)],
            WayBack(Graph([Record(1, 2), Record(0), Record(0)]), 0, _ => true, TestContext.Current.CancellationToken));
        Assert.Equal([new GraphStep(0, 0, 0, 2), new GraphStep(2, 0, 0, 0)],
            WayBack(Graph([Union([2], [1]), Record(0), Record(0)]), 0, _ => true, TestContext.Current.CancellationToken));
    }

    // Every node reached is in one component, a node alone included, in the order they close, each as its nodes leave
    // the walk's stack.
    [Fact]
    public void The_components_are_given_whole_in_the_order_they_close()
    {
        int[][] edges = [[1], [2, 0], [3], [], [4]];

        var components = Components([0, 4], node => edges[node], TestContext.Current.CancellationToken);

        Assert.Equal([[3], [2], [1, 0], [4]], components.Select(component => component.ToArray()));
    }

    private static ImmutableArray<GraphFinding> Check(ValueGraph graph, Func<IReadOnlyList<int>, int>? reportAt = null) =>
        CheckGraph(graph, reportAt ?? (set => set[0]), TestContext.Current.CancellationToken);

    private static ValueGraph Graph(GraphNode[] nodes, int[]? required = null, int[]? lists = null) =>
        new([.. nodes], [.. required ?? []], [.. lists ?? []]);

    private static GraphNode Record(params int[] holds) => new(false, false, [new GraphPart([.. holds])]);

    private static GraphNode Union(params int[][] cases) => new(true, false, [.. cases.Select(holds => new GraphPart([.. holds]))]);

    // Records each holding the next, the last holding no record: a value of the first is that many levels deep.
    private static GraphNode[] Chain(int levels) =>
        [.. Enumerable.Range(0, levels).Select(i => i + 1 < levels ? Record(i + 1) : Record(No))];

    // A finding's arrays compared by their items.
    private sealed class FindingComparer : IEqualityComparer<GraphFinding>
    {
        public static FindingComparer Instance { get; } = new();

        public bool Equals(GraphFinding? x, GraphFinding? y) =>
            x is not null && y is not null && (x.Rule, x.Node, x.Use, x.Depth, x.SetSize) == (y.Rule, y.Node, y.Use, y.Depth, y.SetSize) &&
            Items(x.WayBack).SequenceEqual(Items(y.WayBack)) && Items(x.Blocking).SequenceEqual(Items(y.Blocking));

        public int GetHashCode(GraphFinding obj) => obj.Node;

        private static ImmutableArray<T> Items<T>(ImmutableArray<T> items) => items.IsDefault ? [] : items;
    }
}

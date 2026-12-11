using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// The rules of a contract that no one value says alone, checked over a graph of indexes: each record and union can be
/// built, no record holds itself through records alone, no list's item is no bytes, no record read from no bytes
/// constructs too many, and no required value is too deep for the wire. The graph holds no symbol and no name, and the
/// checks write no message: they say which rule is broken, at which node and which use, and the caller, who knows
/// what each index stands for, names it.
/// </summary>
/// <remarks>
/// A node is known to the caller by its index alone. The C# builder's nodes are types, each one by its identity: two
/// types of one name, as two assemblies' under extern aliases, are two nodes. A signature has names only, each one
/// type, so a node read from one is its name. Nothing here compares either: the one choice that rests on what a node
/// is, the record a cycle is reported at, is the caller's.
/// </remarks>
internal static partial class ContractChecks
{
    /// <summary>The runtime's <c>OahuFormat.MaxNestingDepth</c>. The analyzer runs without the runtime assembly, so a test keeps the two equal.</summary>
    internal const int MaxWireDepth = 64;

    /// <summary>The most records reading a record from no bytes may construct.</summary>
    internal const int MaxZeroByteConstructions = 256;

    /// <summary>No node: a field that holds no record or union, or a use of a value that is none.</summary>
    internal const int Nothing = -1;

    /// <summary>
    /// The records and unions a contract uses, in the order the caller reads them, with no enum: a node's index is its
    /// place here. A record has one part, its fields; a union a part for each case, in order.
    /// </summary>
    /// <param name="Nodes">The records and unions.</param>
    /// <param name="Required">
    /// The node of each value that must have some representation, a whole stream's value, a keyed list's row or a
    /// method's argument, that is a record or union and is not nullable, in the caller's order. An entry may be
    /// <see cref="Nothing"/>, a value with no node: it is skipped, and the other entries keep their indexes as uses.
    /// </param>
    /// <param name="ListItems">
    /// The node each list's item holds, or <see cref="Nothing"/>, which is skipped, for each list the contract's values
    /// have, in the caller's order.
    /// </param>
    internal sealed record ValueGraph(ImmutableArray<GraphNode> Nodes, ImmutableArray<int> Required, ImmutableArray<int> ListItems);

    /// <summary>A record or union.</summary>
    /// <param name="IsUnion">Whether it is a union, whose parts are its cases.</param>
    /// <param name="FieldsUnknown">
    /// Whether it is a record whose fields cannot be read. It has no fields here, and so ends and can be built, but it is
    /// not taken for one that is no bytes, nor is a record that holds it.
    /// </param>
    /// <param name="Parts">A record's fields, as one part, or a part for each of a union's cases.</param>
    internal sealed record GraphNode(bool IsUnion, bool FieldsUnknown, ImmutableArray<GraphPart> Parts);

    /// <summary>
    /// A record's fields, or one case's, each as the node it holds: a record or union that is not nullable and not in a
    /// list. Every other field is <see cref="Nothing"/>: it can always be built, and is never no bytes. A field that
    /// holds a node twice holds it twice here. A case whose fields are not read, as a generic case, is a part with none,
    /// one that ends its union.
    /// </summary>
    internal sealed record GraphPart(ImmutableArray<int> Holds);

    /// <summary>One step of a way through the graph: a node's part's field, and the node it holds.</summary>
    internal readonly record struct GraphStep(int Node, int Part, int Field, int Holds);

    /// <summary>A rule the graph breaks.</summary>
    /// <param name="Rule">The rule's ID, one of <see cref="ContractRules"/>.</param>
    /// <param name="Node">The record or union the rule is broken at.</param>
    /// <param name="Use">For a required value or a list, its index in <see cref="ValueGraph.Required"/> or <see cref="ValueGraph.ListItems"/>.</param>
    /// <param name="Depth">For a required value, the least nesting depth a value of it has.</param>
    /// <param name="WayBack">For a cycle, the shortest way from the record back to itself through the records of its set.</param>
    /// <param name="SetSize">For a cycle, how many records of the set hold each other.</param>
    /// <param name="Blocking">For a union that cannot be built, the field of each case that holds a value that cannot be built: the first.</param>
    internal sealed record GraphFinding(string Rule, int Node, int Use = Nothing, int Depth = 0,
        ImmutableArray<GraphStep> WayBack = default, int SetSize = 0, ImmutableArray<int> Blocking = default);

    /// <summary>
    /// Every rule the graph breaks, each cause once, in this order: each required value that is too deep, in the order
    /// of <see cref="ValueGraph.Required"/>; then, in node order, each record a cycle is reported at and each union that
    /// cannot be built; then each record that would construct too many records, in the order the zero-byte closure
    /// finds them; then each list whose item is no bytes, in the order of <see cref="ValueGraph.ListItems"/>.
    /// </summary>
    /// <param name="graph">The records and unions, and the values and lists that use them.</param>
    /// <param name="reportAt">
    /// Given the records of one set that hold each other, in node order, the one the set is reported at. It is called
    /// once for each set, and must give one of them.
    /// </param>
    /// <param name="cancellationToken">Cancels the walks.</param>
    internal static ImmutableArray<GraphFinding> CheckGraph(
        ValueGraph graph, Func<IReadOnlyList<int>, int> reportAt, CancellationToken cancellationToken)
    {
        var nodes = graph.Nodes;
        var findings = ImmutableArray.CreateBuilder<GraphFinding>();
        IEnumerable<int> All() => Enumerable.Range(0, nodes.Length);
        IEnumerable<int> Holds(int node) =>
            nodes[node].Parts.SelectMany(part => part.Holds).Where(held => held != Nothing);
        bool IsRecord(int node) => !nodes[node].IsUnion;

        // A record ends when every record it holds ends. A record that holds itself never ends, and neither does one
        // that holds it. Of the records that do not end, those on a cycle are found in one walk, each with the set of
        // records that hold each other with it: any way back from a record stays among them. Each set is one cause, and
        // is reported once, at the record the caller chooses, with its way back, looked for from that record alone: a
        // way from each record of a set would cost the square of the set's size. With no rule broken, there is no record
        // to walk.
        var ends = Closure(nodes, All().Where(IsRecord), [],
            part => part.Holds.Where(held => held != Nothing && IsRecord(held)), null, cancellationToken);
        var setOf = OnCycles(nodes.Length, All().Where(node => IsRecord(node) && !ends[node]),
            node => Holds(node).Where(held => IsRecord(held) && !ends[held]), cancellationToken, out var sets);
        var reported = new Dictionary<int, (ImmutableArray<GraphStep> WayBack, int Records)>();
        for (var set = 0; set < sets.Count; set++)
        {
            var members = sets[set];
            var first = reportAt(members);
            if (first < 0 || first >= nodes.Length || setOf[first] != set)
                throw new ArgumentException("The record a cycle is reported at is not one of its set.", nameof(reportAt));

            var inSet = set;
            var way = WayBack(graph, first, held => setOf[held] == inSet, cancellationToken);
            if (!way.IsDefault)
                reported.Add(first, (way, members.Length));
        }

        // The records and unions that can be built: a record when everything it holds can, and a union when one of its
        // cases can; and the records that hold themselves, taken as built, since their cycle is reported on its own: a
        // union with a case that holds such a record has a case that ends it once the record is, so it is not reported
        // too. The queue visits nodes in increasing depth. A part becomes possible when its deepest required field is
        // ready. For a union the first such part is its shallowest case, including when other cases recur. A record on
        // a cycle is taken at depth 1, the least it can have however its cycle is fixed, so a depth past the limit is
        // one that no fix of the cycle brings back within it.
        var tooDeep = new int[nodes.Length];
        var built = Closure(nodes, All(), All().Where(node => setOf[node] != Nothing),
            part => part.Holds.Where(held => held != Nothing), (node, depth) =>
            {
                if (depth > MaxWireDepth)
                    tooDeep[node] = depth;
            }, cancellationToken);
        for (var use = 0; use < graph.Required.Length; use++)
        {
            var node = graph.Required[use];
            if (node != Nothing && tooDeep[node] > 0)
                findings.Add(new GraphFinding(ContractRules.MinimumWireDepth, node, Use: use, Depth: tooDeep[node]));
        }

        // A way back through a node that can be built is broken there: that node has a case that ends it. So a union
        // that cannot be built is a cause, and not only a node that holds one, when it is on a cycle of the nodes that
        // cannot be built.
        var stuck = OnCycles(nodes.Length, All().Where(node => !built[node]),
            node => Holds(node).Where(held => !built[held]), cancellationToken, out _);

        for (var node = 0; node < nodes.Length; node++)
        {
            if (reported.TryGetValue(node, out var cycle))
            {
                findings.Add(new GraphFinding(ContractRules.Cycles, node, WayBack: cycle.WayBack, SetSize: cycle.Records));
                continue;
            }

            // Any other record or union that cannot be built holds, through what it holds, a union that cannot be built:
            // that one is reported, and fixing it fixes the others.
            if (built[node] || IsRecord(node) || stuck[node] == Nothing)
                continue;

            // Each case of a union that cannot be built holds a node that cannot be built, or it would build the union.
            var blocking = nodes[node].Parts.Select(part =>
            {
                for (var field = 0; field < part.Holds.Length; field++)
                {
                    if (part.Holds[field] is var held && held != Nothing && !built[held])
                        return field;
                }

                return Nothing;
            }).ToImmutableArray();
            findings.Add(new GraphFinding(ContractRules.Buildable, node, Blocking: blocking));
        }

        // The records that are no bytes: those whose fields are all records that are no bytes, such as one with no fields.
        // A union is never one of them, so neither is a record that holds one. A record whose fields cannot be read is
        // not taken for one with none, nor is a record that holds it.
        //
        // The closure visits a zero-byte record after every field's node has its cost: it reports in the order its queue
        // gives, which is seeded with the records that wait for nothing in node order, and each record is queued when
        // the last record it waits for is visited, in node order among those that wait for it. Each field occurrence
        // constructs its own value. The first record over budget on each way through the graph is reported.
        var costs = new int[nodes.Length];
        var none = Closure(nodes, All().Where(node => IsRecord(node) && !nodes[node].FieldsUnknown), [],
            part => part.Holds.All(held => held != Nothing) ? (IEnumerable<int>)part.Holds : null, (record, _) =>
            {
                var count = 1;
                foreach (var held in nodes[record].Parts[0].Holds)
                {
                    var child = costs[held];
                    if (child > MaxZeroByteConstructions)
                    {
                        costs[record] = child;
                        return;
                    }

                    count = Math.Min(MaxZeroByteConstructions + 1, count + child);
                }

                costs[record] = count;
                if (count > MaxZeroByteConstructions)
                    findings.Add(new GraphFinding(ContractRules.ZeroByteConstruction, record));
            }, cancellationToken);
        for (var use = 0; use < graph.ListItems.Length; use++)
        {
            var node = graph.ListItems[use];
            if (node != Nothing && IsRecord(node) && none[node])
                findings.Add(new GraphFinding(ContractRules.ListItems, node, Use: use));
        }

        return findings.ToImmutable();
    }

    /// <summary>
    /// The strongly connected components of the graph whose edges <paramref name="next"/> gives, walked from each root in
    /// turn: each a list of its nodes, in the order Tarjan's algorithm closes the components and pops their nodes. Every
    /// node reached is in one, a node alone included, whether it holds itself or not. One pass, which keeps its own
    /// stack, so that a long chain does not overflow the thread's. Nodes are indexes, from 0, and what is kept of each
    /// is kept at its index.
    /// </summary>
    internal static IReadOnlyList<IReadOnlyList<int>> Components(
        IEnumerable<int> roots, Func<int, IEnumerable<int>> next, CancellationToken cancellationToken)
    {
        var index = new List<int>();
        var low = new List<int>();
        var isOpen = new List<bool>();
        var open = new Stack<int>();
        var walk = new Stack<(int Node, IEnumerator<int> Next)>();
        var components = new List<IReadOnlyList<int>>();
        var members = new List<int>();
        var entered = 0;
        foreach (var root in roots)
        {
            if (Entered(root))
                continue;

            Enter(root);
            while (walk.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (node, edges) = walk.Peek();
                if (edges.MoveNext())
                {
                    var held = edges.Current;
                    if (!Entered(held))
                        Enter(held);
                    else if (isOpen[held])
                        low[node] = Math.Min(low[node], index[held]);
                    continue;
                }

                walk.Pop();
                edges.Dispose();
                if (walk.Count > 0)
                {
                    var holder = walk.Peek().Node;
                    low[holder] = Math.Min(low[holder], low[node]);
                }

                if (low[node] != index[node])
                    continue;

                // The node is the first entered of its component, and the nodes entered after it and still open are
                // the rest.
                int member;
                do
                {
                    member = open.Pop();
                    isOpen[member] = false;
                    members.Add(member);
                }
                while (member != node);

                components.Add(members.ToArray());
                members.Clear();
            }
        }

        return components;

        bool Entered(int node) => node < index.Count && index[node] != Nothing;

        void Enter(int node)
        {
            while (index.Count <= node)
            {
                index.Add(Nothing);
                low.Add(Nothing);
                isOpen.Add(false);
            }

            index[node] = low[node] = entered++;
            open.Push(node);
            isOpen[node] = true;
            walk.Push((node, next(node).GetEnumerator()));
        }
    }

    /// <summary>
    /// The shortest way from a node back to itself through the fields that hold records and unions, and only through the
    /// nodes <paramref name="within"/> keeps, from the first step to the last; or the default array when there is none.
    /// Of two ways of one length, the one found first, by part and then field order, is given.
    /// </summary>
    internal static ImmutableArray<GraphStep> WayBack(
        ValueGraph graph, int start, Func<int, bool> within, CancellationToken cancellationToken)
    {
        var cameFrom = new Dictionary<int, GraphStep>();
        var queue = new Queue<int>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var node = queue.Dequeue();
            var parts = graph.Nodes[node].Parts;
            for (var part = 0; part < parts.Length; part++)
            {
                var holds = parts[part].Holds;
                for (var field = 0; field < holds.Length; field++)
                {
                    var held = holds[field];
                    if (held == Nothing || !within(held) || cameFrom.ContainsKey(held))
                        continue;

                    cameFrom[held] = new GraphStep(node, part, field, held);
                    if (held == start)
                    {
                        var way = new List<GraphStep>();
                        var at = start;
                        do
                        {
                            var step = cameFrom[at];
                            way.Add(step);
                            at = step.Node;
                        }
                        while (at != start);

                        // The steps were found from the last to the first.
                        way.Reverse();
                        return [.. way];
                    }

                    queue.Enqueue(held);
                }
            }
        }

        return default;
    }

    // The nodes on a cycle of the graph whose edges next gives, each with the number of its set, and Nothing for every
    // other node: the components of more than one node, or of one that holds itself. The sets are numbered in the
    // order they close, and each set's nodes are in node order.
    private static int[] OnCycles(int count, IEnumerable<int> roots, Func<int, IEnumerable<int>> next,
        CancellationToken cancellationToken, out List<int[]> sets)
    {
        var setOf = Enumerable.Repeat(Nothing, count).ToArray();
        sets = [];
        foreach (var component in Components(roots, next, cancellationToken))
        {
            if (component.Count > 1 || next(component[0]).Contains(component[0]))
            {
                foreach (var node in component)
                    setOf[node] = sets.Count;
                sets.Add([.. component.OrderBy(node => node)]);
            }
        }

        return setOf;
    }

    // The nodes a rule holds for, when it holds for a node as soon as it holds for every node that one of the node's
    // parts needs. It holds for the nodes taken as given, queued first in the order given, and for a node with a part
    // that needs nothing, queued next in the order the nodes are given. A part gives no needs when the rule can never
    // hold through it. Each part counts the needs it still waits for, and each node the rule comes to hold for is taken
    // off the count of the parts that wait for it, in the order they were given, so every field is looked at once. The
    // visit sees each node the rule holds for once, in the order of the queue, with its depth: 1 for a node queued
    // first, and one more than the node's that queued it for the rest.
    private static bool[] Closure(ImmutableArray<GraphNode> nodes, IEnumerable<int> included, IEnumerable<int> taken,
        Func<GraphPart, IEnumerable<int>?> needs, Action<int, int>? visit, CancellationToken cancellationToken)
    {
        var holds = new bool[nodes.Length];
        var found = new Queue<(int Node, int Depth)>();
        foreach (var node in taken)
        {
            if (!holds[node])
            {
                holds[node] = true;
                found.Enqueue((node, 1));
            }
        }

        var waiting = new List<Waiting>?[nodes.Length];
        foreach (var node in included)
        {
            foreach (var part in nodes[node].Parts)
            {
                if (needs(part) is not { } needed)
                    continue;

                var waits = new Waiting(node);
                foreach (var need in needed)
                {
                    waits.For++;
                    (waiting[need] ??= []).Add(waits);
                }

                if (waits.For == 0 && !holds[node])
                {
                    holds[node] = true;
                    found.Enqueue((node, 1));
                }
            }
        }

        while (found.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (node, depth) = found.Dequeue();
            visit?.Invoke(node, depth);
            if (waiting[node] is not { } forIt)
                continue;

            foreach (var waits in forIt)
            {
                if (--waits.For == 0 && !holds[waits.Node])
                {
                    holds[waits.Node] = true;
                    found.Enqueue((waits.Node, depth + 1));
                }
            }
        }

        return holds;
    }

    // A part of a node, and how many of the nodes it needs the rule does not hold for yet.
    private sealed class Waiting(int node)
    {
        public int Node { get; } = node;

        public int For { get; set; }
    }
}

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;

namespace AdamE.Oahu.Analyzers.Model;

internal static partial class ContractChecks
{
    /// <summary>
    /// Where a contract model uses a value: a stream's, a member's, or a field of a node's part. What is not the place
    /// is <see cref="Nothing"/>.
    /// </summary>
    internal readonly record struct ValuePlace(
        int Stream = Nothing, int Member = Nothing, int Node = Nothing, int Part = Nothing, int Field = Nothing);

    /// <summary>A contract model's graph, with each node's name and the place of each use.</summary>
    /// <param name="Graph">The records and unions, and the values and lists that use them.</param>
    /// <param name="Names">Each node's name.</param>
    /// <param name="Required">The place of each of <see cref="ValueGraph.Required"/>.</param>
    /// <param name="Lists">The place of each of <see cref="ValueGraph.ListItems"/>.</param>
    internal sealed record ModelGraph(
        ValueGraph Graph, ImmutableArray<string> Names, ImmutableArray<ValuePlace> Required, ImmutableArray<ValuePlace> Lists);

    /// <summary>
    /// The graph of a contract model, as one read from a signature has it: its records and unions in the model's order,
    /// the value of each stream and each member that must have some representation, and the item of each list, in the
    /// streams, then the members, then the fields of the types, each in order.
    /// </summary>
    /// <remarks>
    /// A signature has names only, and lists each type once, so here a node is its name: the field that names a type
    /// holds that type. The C# builder's graph is of symbols, where a node is a type by its identity, and two types of one
    /// name are two nodes. The checks see neither, only the indexes. A model read from a signature has no generic case,
    /// no case the generator could not read and no record whose fields are unknown: those are the C# builder's, and
    /// refused before a signature is written.
    /// </remarks>
    internal static ModelGraph GraphOf(ContractModel model)
    {
        var named = model.Types.Where(type => type.Kind != NamedKind.Enum).ToArray();
        var nodes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var type in named)
            nodes[type.Name] = nodes.Count;
        int Held(ValueTypeModel value) =>
            value is { Kind: ValueKind.Named, IsNullable: false, Name: { } name } && nodes.TryGetValue(name, out var node)
                ? node
                : Nothing;
        static GraphPart Part(EquatableArray<FieldModel> fields, Func<ValueTypeModel, int> held) =>
            new([.. fields.Select(field => held(field.Type))]);

        var required = ImmutableArray.CreateBuilder<int>();
        var requiredPlaces = ImmutableArray.CreateBuilder<ValuePlace>();
        var lists = ImmutableArray.CreateBuilder<int>();
        var listPlaces = ImmutableArray.CreateBuilder<ValuePlace>();
        void Use(ValueTypeModel value, ValuePlace place, bool isRequired)
        {
            if (isRequired && Held(value) is var node && node != Nothing)
            {
                required.Add(node);
                requiredPlaces.Add(place);
            }

            // A list inside a list is a list too, with its own item.
            for (; value is { Kind: ValueKind.List, Item: { } item }; value = item)
            {
                lists.Add(Held(item));
                listPlaces.Add(place);
            }
        }

        foreach (var stream in model.Streams)
            Use(stream.Type, new ValuePlace(Stream: stream.Number), isRequired: true);
        foreach (var member in model.Members)
        {
            if (member.Value is { } value)
                Use(value.Type, new ValuePlace(Member: member.Number), isRequired: true);
        }

        for (var node = 0; node < named.Length; node++)
        {
            var type = named[node];
            var fields = type.Kind == NamedKind.Union ? type.Cases.Select(@case => @case.Fields).ToArray() : [type.Fields];
            for (var part = 0; part < fields.Length; part++)
            {
                for (var field = 0; field < fields[part].Length; field++)
                    Use(fields[part][field].Type, new ValuePlace(Node: node, Part: part, Field: field), isRequired: false);
            }
        }

        var graph = new ValueGraph(
            [.. named.Select(type => new GraphNode(type.Kind == NamedKind.Union, FieldsUnknown: false, type.Kind == NamedKind.Union
                ? [.. type.Cases.Select(@case => Part(@case.Fields, Held))]
                : [Part(type.Fields, Held)]))],
            required.ToImmutable(), lists.ToImmutable());
        return new ModelGraph(graph, [.. named.Select(type => type.Name)], requiredPlaces.ToImmutable(), listPlaces.ToImmutable());
    }

    /// <summary>
    /// Every rule the graph of a contract model breaks, as <see cref="CheckGraph(ValueGraph, Func{IReadOnlyList{int}, int}, CancellationToken)"/>
    /// gives them, with a set of records that hold each other reported at the one whose name comes first in ordinal
    /// order. A model's names are each one type's.
    /// </summary>
    internal static ImmutableArray<GraphFinding> CheckGraph(ModelGraph graph, CancellationToken cancellationToken) =>
        CheckGraph(graph.Graph, set => set.OrderBy(node => graph.Names[node], StringComparer.Ordinal).First(), cancellationToken);
}

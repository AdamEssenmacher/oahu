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

    /// <summary>
    /// Where in a contract model a rule of its shape is broken: a stream, by its number; a member, by its number; or a
    /// type, by its index in <see cref="ContractModel.Types"/>, with a union's case and a field by their indexes. What is
    /// not the place is <see cref="Nothing"/>, and a clash of the members' names is at none of them: <see cref="None"/>.
    /// A class, so that no place is ever all zeros by default.
    /// </summary>
    internal sealed record ShapePlace(
        int Stream = Nothing, int Member = Nothing, int Type = Nothing, int Case = Nothing, int Field = Nothing)
    {
        /// <summary>No place: every index is <see cref="Nothing"/>.</summary>
        internal static ShapePlace None { get; } = new();
    }

    /// <summary>A rule a contract model's shape breaks, and where.</summary>
    /// <param name="Place">Where the rule is broken.</param>
    /// <param name="Finding">
    /// The rule. For the members' names, its indexes are in the names of the streams, in order, and then of the methods,
    /// in order: an edit is its editable's name. For a row, its part is 0 for the row's own fields and a case's index
    /// plus 1 for that case's.
    /// </param>
    internal sealed record ModelShapeFinding(ShapePlace Place, ShapeFinding Finding);

    /// <summary>
    /// Every rule of its shape a contract model breaks, in this order: the members' names; then each stream's value, and
    /// for a keyed list its row; then each method's value; then each type, in order: an enum's members; a record's
    /// fields' names and values; a union with no case, and each case's fields' names and values; and then a row's key
    /// and Id fields.
    /// </summary>
    /// <remarks>
    /// A model read from a signature keeps a union's fields as each case's, and not the union's own, which a row's key
    /// is: a keyed union's own fields are taken to be those every case has (<see cref="FieldsEveryCaseHas"/>). A model
    /// has no type the C# builder refuses, as a type parameter, a meant case or a keyed case of a union that is not
    /// keyed, so the rules those break are the builder's alone.
    /// <para>
    /// The findings say whether a contract is refused, and where. Their count can differ from the builder's reports of
    /// the same contract: a keyed union whose cases each have a field named Id, and which has none of its own, is one
    /// finding here, at the fields every case has, and one report for each case in the builder.
    /// </para>
    /// <para>
    /// A model numbers its streams and its members apart, and keeps a stream's place among the methods only for an
    /// editable, through its edit, so the members' names are compared streams first, and not in declaration order as
    /// the builder compares them. Of two members of one name, the one a finding is at and the one it names as first can
    /// then be the other way round from the analyzer's report: where a method is declared before a stream of its name,
    /// the analyzer reports the stream as having the method's name, and this finding is at the method, with the stream
    /// first. Which names clash is the same either way.
    /// </para>
    /// </remarks>
    internal static ImmutableArray<ModelShapeFinding> CheckShape(ContractModel model)
    {
        var findings = ImmutableArray.CreateBuilder<ModelShapeFinding>();
        void Add(ShapePlace place, IEnumerable<ShapeFinding> found) =>
            findings.AddRange(found.Select(finding => new ModelShapeFinding(place, finding)));

        var types = new Dictionary<string, NamedTypeModel>(StringComparer.Ordinal);
        foreach (var type in model.Types)
            types[type.Name] = type;
        bool IsRow(ValueTypeModel value) =>
            value is { Kind: ValueKind.Named, Name: { } name } && types.TryGetValue(name, out var type) &&
            type.Kind != NamedKind.Enum && type.IsKeyed;
        static RowField Field(FieldModel field) => new(field.Name, IsKey(field));

        Add(ShapePlace.None, MemberNames(
            [.. model.Streams.Select(stream => stream.Name), .. model.Members.Where(member => member.Kind == MemberKind.Method).Select(member => member.Name)]));
        foreach (var stream in model.Streams)
        {
            var place = new ShapePlace(Stream: stream.Number);
            var unit = UnitOutsideEvents(stream.Type, wholeOfEvents: stream.Kind == StreamKind.Events);
            Add(place, unit);

            // A value refused as it is is not asked whether it is a row, as the C# builder does not ask it.
            if (stream.Kind == StreamKind.KeyedList)
                Add(place, KeyedListRow(stream.Type.IsNullable, rowRead: unit.IsEmpty, IsRow(stream.Type with { IsNullable = false })));
        }

        foreach (var member in model.Members)
        {
            if (member.Value is { } value)
                Add(new ShapePlace(Member: member.Number), UnitOutsideEvents(value.Type, wholeOfEvents: false));
        }

        for (var index = 0; index < model.Types.Length; index++)
        {
            var type = model.Types[index];
            switch (type.Kind)
            {
                case NamedKind.Enum:
                    Add(new ShapePlace(Type: index), EnumMembers(type.Members));
                    continue;
                case NamedKind.Record:
                    Fields(new ShapePlace(Type: index), type.Fields);
                    break;
                default:
                    Add(new ShapePlace(Type: index), UnionCases(type.Cases.Length));
                    for (var @case = 0; @case < type.Cases.Length; @case++)
                        Fields(new ShapePlace(Type: index, Case: @case), type.Cases[@case].Fields);
                    break;
            }

            if (type.IsKeyed)
            {
                Add(new ShapePlace(Type: index), Row(type.Kind == NamedKind.Record
                    ? [[.. type.Fields.Select(Field)]]
                    : [[.. FieldsEveryCaseHas(type)], .. type.Cases.Select(@case => (IReadOnlyList<RowField>)[.. @case.Fields.Select(Field)])]));
            }
        }

        return findings.ToImmutable();

        void Fields(ShapePlace place, EquatableArray<FieldModel> fields)
        {
            Add(place, FieldNames([.. fields.Select(field => field.Name)]));
            for (var field = 0; field < fields.Length; field++)
                Add(place with { Field = field }, UnitOutsideEvents(fields[field].Type, wholeOfEvents: false));
        }
    }

    // Whether a field's type is what a row's key is: a string that is not nullable.
    private static bool IsKey(FieldModel field) => field.Type is { Kind: ValueKind.String, IsNullable: false };

    // A union's own fields, which a model does not keep, as the fields every case has: each name, compared as C# binds
    // names, that every case has a field of, in the first case's order, a string never null only when it is one in
    // every case. A union with no case has none. Its uses: a keyed union's own fields in CheckShape, where a row's key
    // is, and where a case's field that is the union's is not read again; and a keyed union's Key in CheckNames.
    private static IEnumerable<RowField> FieldsEveryCaseHas(NamedTypeModel union)
    {
        if (union.Cases.Length == 0)
            yield break;

        foreach (var field in union.Cases[0].Fields)
        {
            var each = union.Cases.Select(@case => @case.Fields.FirstOrDefault(own => ContractNames.Same(own.Name, field.Name))).ToArray();
            if (each.Any(own => own is null))
                continue;

            yield return new RowField(field.Name, each.All(own => IsKey(own!)));
        }
    }

    /// <summary>A rule a contract model's names break, and where.</summary>
    /// <param name="Place">
    /// <see cref="ShapePlace.None"/> for the types' names, whose indexes are in <see cref="ContractModel.Types"/>; or the
    /// union, by its index there, for its cases' names, whose indexes are in its cases.
    /// </param>
    /// <param name="Finding">The rule.</param>
    internal sealed record ModelNameFinding(ShapePlace Place, NameFinding Finding);

    /// <summary>
    /// Every rule of its names a contract model breaks: each union's cases' names, in the types' order, and then the
    /// types' names, as the C# builder reports them.
    /// </summary>
    /// <remarks>
    /// A model keeps a union's fields as each case's, and not the union's own. A keyed union's Key is its own: it is the
    /// first field every case has named Key, compared as C# binds names, as <see cref="CheckShape"/> reads the row, and
    /// a case with its name is found here. A union's other own fields are not known, since a field every case has need
    /// not be one, so a case with the name of one of them, which the builder reports, is not found here. A contract the
    /// builder refuses for it has no signature, so a model read from one does not have it.
    /// </remarks>
    internal static ImmutableArray<ModelNameFinding> CheckNames(ContractModel model)
    {
        var findings = ImmutableArray.CreateBuilder<ModelNameFinding>();
        for (var index = 0; index < model.Types.Length; index++)
        {
            var type = model.Types[index];
            if (type.Kind == NamedKind.Union)
            {
                string[] key = type.IsKeyed && FieldsEveryCaseHas(type).FirstOrDefault(field => ContractNames.Same(field.Name, "Key")) is { } own
                    ? [own.Name]
                    : [];
                findings.AddRange(CaseNames(type.Name, key, [.. type.Cases.Select(@case => @case.Name)])
                    .Select(finding => new ModelNameFinding(new ShapePlace(Type: index), finding)));
            }
        }

        findings.AddRange(TypeNames(model.NativeName, [.. model.Types.Select(type => type.Name)])
            .Select(finding => new ModelNameFinding(ShapePlace.None, finding)));
        return findings.ToImmutable();
    }

    /// <summary>The contracts of an app compared with each other, with the types they use.</summary>
    /// <param name="Contracts">
    /// The contracts, in the order given, each keyed by its assembly's name and its full name. Its index here is a
    /// finding's <see cref="AcrossFinding.Contract"/> and <see cref="AcrossFinding.OtherContract"/>.
    /// </param>
    /// <param name="Types">
    /// Each type the contracts use, once: two models' types are one type when their signature lines, and the lines of
    /// every type they reach, read alike. Its index here is a finding's <see cref="AcrossFinding.OtherType"/>.
    /// </param>
    /// <param name="Uses">For each contract, each of its types' index in <paramref name="Types"/>, in its model's order.</param>
    /// <param name="Findings">The rules broken, as <see cref="NativeNames"/> gives them.</param>
    internal sealed record AcrossContracts(
        ImmutableArray<(string Assembly, string FullName, ContractModel Model)> Contracts,
        ImmutableArray<NamedTypeModel> Types, ImmutableArray<ImmutableArray<int>> Uses, ImmutableArray<AcrossFinding> Findings);

    /// <summary>
    /// OAHU043 across the contracts of an app, each given with its assembly's name and its full name: the contracts are
    /// ordered by assembly name and then full name, ordinal, and the types of one name by their signature lines and then
    /// by the first contract that uses them, so the findings, read through the indexes they give, are the same in
    /// whatever order the contracts are given, as long as no two have one assembly and full name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The C# builder tells types apart by their symbols, and this check by what they read as. The two differ for one
    /// type alone: two types of one name in two assemblies whose lines, and the lines of all they reach, read alike, as
    /// one record declared alike in two assemblies. Those are two types to the builder, which clash, and one here, which
    /// does not. Otherwise the same contracts and uses break the rule, with the same counts. The builder orders contracts
    /// by full name alone, as all are of one assembly, and the types of one name by their full names, which a signature
    /// does not keep, so where three or more contracts or types clash, the one a finding names first, and so the
    /// message, can differ from the analyzer's.
    /// </para>
    /// <para>
    /// A type whose line is in one model alone is a type of its own, compared no further. Two types of one line in two
    /// models are compared through all they reach, a walk that reads each pair of models once, in
    /// time and memory linear in their types: a type is compared with the first type of its line it may be, and so,
    /// with k contracts of n types each, at most k - 1 pairs of models are read for each contract, in O(k² n) at worst,
    /// where every contract has every line; when each is one type, as when all are alike, O(k n).
    /// </para>
    /// </remarks>
    /// <param name="contracts">The contracts, each with its assembly's name and its full name.</param>
    /// <param name="cancellationToken">
    /// Cancels the check: it is checked before each contract's types are compared, before each pair of models is read,
    /// and before each contract's findings.
    /// </param>
    internal static AcrossContracts CheckAcrossContracts(
        IReadOnlyList<(string Assembly, string FullName, ContractModel Model)> contracts, CancellationToken cancellationToken = default)
    {
        var lines = contracts.Select(contract => contract.Model.Types.Select(ContractSignature.Line).ToArray()).ToArray();
        var models = new ModelReach?[contracts.Count];
        ModelReach Reach(int contract) => models[contract] ??= new ModelReach(contracts[contract].Model);
        var alike = new Dictionary<(int, int), bool[]>();

        // Each line, with the types of that line found so far: the type's index here and where it is first used.
        var byLine = new Dictionary<string, List<(int Type, int Contract, int At)>>(StringComparer.Ordinal);
        var types = ImmutableArray.CreateBuilder<NamedTypeModel>();
        var uses = ImmutableArray.CreateBuilder<ImmutableArray<int>>();
        for (var contract = 0; contract < contracts.Count; contract++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var model = contracts[contract].Model;
            var own = ImmutableArray.CreateBuilder<int>(model.Types.Length);
            for (var at = 0; at < model.Types.Length; at++)
            {
                if (!byLine.TryGetValue(lines[contract][at], out var ofLine))
                    byLine.Add(lines[contract][at], ofLine = []);

                var index = Nothing;
                foreach (var (type, other, otherAt) in ofLine)
                {
                    if (other == contract || AlikeWith(other, contract)[otherAt])
                    {
                        index = type;
                        break;
                    }
                }

                if (index == Nothing)
                {
                    ofLine.Add((index = types.Count, contract, at));
                    types.Add(model.Types[at]);
                }

                own.Add(index);
            }

            uses.Add(own.MoveToImmutable());
        }

        var keys = new string[types.Count];
        foreach (var ofLine in byLine)
        {
            foreach (var (type, _, _) in ofLine.Value)
                keys[type] = ofLine.Key;
        }

        var findings = NativeNames(
            [.. contracts.Select((contract, index) => new AcrossContract(contract.Assembly + "\0" + contract.FullName, contract.Model.NativeName, uses[index]))],
            [.. types.Select((type, index) => new AcrossType(type.Name, keys[index]))], cancellationToken);
        return new AcrossContracts([.. contracts], types.ToImmutable(), uses.ToImmutable(), findings);

        // Whether each type of one model reads as the type of its name in another, and so does every type it reaches.
        bool[] AlikeWith(int one, int other)
        {
            if (!alike.TryGetValue((one, other), out var each))
            {
                cancellationToken.ThrowIfCancellationRequested();
                alike.Add((one, other), each = Reach(one).AlikeWith(lines[one], Reach(other), lines[other]));
            }

            return each;
        }
    }

    // A model's types as a graph: the types each holds, through its fields and its cases' fields, and the types that hold
    // each, by their indexes in the model; and each type by its name, the first of a name where two have one.
    private sealed class ModelReach
    {
        private readonly Dictionary<string, int> _byName = new(StringComparer.Ordinal);
        private readonly List<int>[] _heldBy;

        internal ModelReach(ContractModel model)
        {
            for (var index = 0; index < model.Types.Length; index++)
            {
                if (!_byName.ContainsKey(model.Types[index].Name))
                    _byName.Add(model.Types[index].Name, index);
            }

            _heldBy = [.. model.Types.Select(_ => new List<int>())];
            for (var index = 0; index < model.Types.Length; index++)
            {
                var type = model.Types[index];
                foreach (var field in type.Fields.Concat(type.Cases.SelectMany(@case => @case.Fields)))
                {
                    if (Named(field.Type) is { } name && _byName.TryGetValue(name, out var held))
                        _heldBy[held].Add(index);
                }
            }

            Names = [.. model.Types.Select(type => type.Name)];
        }

        private string[] Names { get; }

        // For each type of this model, whether its line is the line of the type of its name in the other, and so is the
        // line of every type it reaches: a type reaches only types its line names, so the two reach types of the same
        // names. One walk back from each type that reads otherwise marks every type that reaches it.
        internal bool[] AlikeWith(string[] lines, ModelReach other, string[] otherLines)
        {
            var alike = new bool[Names.Length];
            var differ = new Stack<int>();
            for (var index = 0; index < Names.Length; index++)
            {
                if (other._byName.TryGetValue(Names[index], out var twin) && string.Equals(lines[index], otherLines[twin], StringComparison.Ordinal))
                    alike[index] = true;
                else
                    differ.Push(index);
            }

            while (differ.Count > 0)
            {
                foreach (var holder in _heldBy[differ.Pop()])
                {
                    if (alike[holder])
                    {
                        alike[holder] = false;
                        differ.Push(holder);
                    }
                }
            }

            return alike;
        }

        // The named type a value holds, through any lists.
        private static string? Named(ValueTypeModel value)
        {
            for (; value is { Kind: ValueKind.List, Item: { } item }; value = item)
            {
            }

            return value is { Kind: ValueKind.Named, Name: { } name } ? name : null;
        }
    }
}

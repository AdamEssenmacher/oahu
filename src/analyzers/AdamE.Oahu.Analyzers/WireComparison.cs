using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;

namespace AdamE.Oahu.Analyzers;

// Keep the exported and built wire graph rooted at each contract member. A field can be
// shared, while a diagnostic on a stream or parameter covers only that member's use.
internal sealed class WireComparison(INamedTypeSymbol contract, ContractModel original, ContractModel built, CancellationToken cancellationToken)
{
    internal sealed record Member(string Name, ISymbol Location, ContractModel Before, ContractModel After)
    {
        internal ExporterSignature.CodecChange? Alias { get; set; }
        internal ReportedWireParts Reported { get; } = new();
    }

    internal readonly record struct Edge(ValueTypeModel? Before, ValueTypeModel After, string? Field);

    private Dictionary<string, Member>? _members;
    private ILookup<string, Member>? _owners;
    private Dictionary<string, NamedTypeModel>? _before;
    private Dictionary<string, NamedTypeModel>? _after;

    internal Dictionary<string, NamedTypeModel> Before => _before ??= original.Types.ToDictionary(type => type.Name);
    internal Dictionary<string, NamedTypeModel> After => _after ??= built.Types.ToDictionary(type => type.Name);
    internal Dictionary<string, Member> Members => _members ??= ReadMembers();

    private Dictionary<string, Member> ReadMembers()
    {
        var previous = ByMember(original);
        var current = ByMember(built);
        var members = new Dictionary<string, Member>();
        foreach (var name in current.Keys.Union(previous.Keys))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var symbol = contract.GetMembers(name).FirstOrDefault(each => each is IPropertySymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary });
            var location = symbol is IMethodSymbol { Parameters.Length: > 0 } method ? method.Parameters[0] : symbol;
            members.Add(name, new Member(name, location ?? contract, Slice(original, previous, name), Slice(built, current, name)));
        }
        return members;

        static Dictionary<string, ContractModel> ByMember(ContractModel model)
        {
            var result = new Dictionary<string, ContractModel>();
            var methods = model.Members.ToLookup(member => member.Name);
            foreach (var stream in model.Streams)
                result.Add(stream.Name, model with { Streams = ImmutableArray.Create(stream), Members = methods[stream.Name].ToImmutableArray() });
            foreach (var method in model.Members.Where(member => member.Kind == MemberKind.Method))
                result.Add(method.Name, model with { Streams = default, Members = ImmutableArray.Create(method) });
            return result;
        }

        static ContractModel Slice(ContractModel model, Dictionary<string, ContractModel> members, string name) =>
            members.TryGetValue(name, out var member) ? member : model with { Streams = default, Members = default };
    }

    internal IEnumerable<Member> OwnersOf(string type)
    {
        // The exporter still calls the codec from these members, even when rebinding moves
        // the type to a different member in the built contract.
        _owners ??= Members.Values.SelectMany(member => ExportedTypes(member)
            .Select(name => (name, member))).ToLookup(pair => pair.name, pair => pair.member);
        return _owners[type];
    }

    private IEnumerable<string> ExportedTypes(Member member)
    {
        if (NamedItem(Root(member.Before)) is not { } root)
            yield break;

        var visited = new HashSet<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = pending.Pop();
            if (!visited.Add(name))
                continue;
            yield return name;
            foreach (var (_, field) in Fields(Before[name]))
            {
                if (NamedItem(field.Type) is { } child)
                    pending.Push(child);
            }
        }
    }

    // Walk fields the old exporter actually followed. A type first reached through an added
    // field belongs to that field's omission, even when a different stream already used the type.
    internal IEnumerable<Edge> Edges(Member member)
    {
        if (Root(member.After) is not { } value)
            yield break;

        var visited = new HashSet<string>();
        var pending = new Queue<Edge>();
        pending.Enqueue(new Edge(Root(member.Before), value, null));
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var edge = pending.Dequeue();
            // A member alias can explain the root binding while a field below it changes independently.
            if ((edge.Field is not null || member.Alias is null) && member.Reported.Uses.Contains(edge.Field ?? member.Name))
                continue;
            yield return edge;
            if (NamedItem(edge.After) is not { } name || NamedItem(edge.Before) != name || !visited.Add(name))
                continue;

            var oldFields = Fields(Before[name]).ToDictionary(item => item.Path, item => item.Field.Type);
            foreach (var (path, field) in Fields(After[name]))
            {
                if (oldFields.TryGetValue(path, out var old))
                    pending.Enqueue(new Edge(old, field.Type, path));
            }
        }
    }

    internal static ValueTypeModel? Root(ContractModel model) =>
        model.Streams.FirstOrDefault()?.Type ?? model.Members.FirstOrDefault()?.Value?.Type;

    internal static IEnumerable<(string Path, FieldModel Field)> Fields(NamedTypeModel type)
    {
        foreach (var field in type.Fields)
            yield return ($"{type.Name}.{field.Name}", field);
        foreach (var each in type.Cases)
        {
            foreach (var field in each.Fields)
                yield return ($"{type.Name}.{each.Name}.{field.Name}", field);
        }
    }

    internal static string? NamedItem(ValueTypeModel? value)
    {
        while (value?.Item is { } item)
            value = item;
        return value?.Name;
    }
}

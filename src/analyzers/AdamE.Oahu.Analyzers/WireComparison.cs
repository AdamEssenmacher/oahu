using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;

namespace AdamE.Oahu.Analyzers;

// Keep the exported and built wire graph rooted at each contract member. A member with a specific
// diagnostic has its cause named there. The general signature check covers the members that have none.
internal sealed class WireComparison(INamedTypeSymbol contract, ContractModel original, ContractModel built, CancellationToken cancellationToken)
{
    internal sealed record Member(string Name, ISymbol Location, ContractModel Before, ContractModel After)
    {
        internal ExporterSignature.CodecChange? Alias { get; set; }

        // The uses (the member itself, or Type.Field) where a changed binding has its own diagnostic.
        internal HashSet<string> ReportedUses { get; } = new(StringComparer.Ordinal);

        internal bool HasSpecificDiagnostic { get; set; }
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
        _owners ??= Members.Values.SelectMany(member => Reachable(Root(member.Before), Before)
            .Select(name => (name, member))).ToLookup(pair => pair.name, pair => pair.member);
        return _owners[type];
    }

    private HashSet<string> Reachable(ValueTypeModel? value, Dictionary<string, NamedTypeModel> definitions)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        if (NamedItem(value) is { } root)
            pending.Push(root);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = pending.Pop();
            if (!visited.Add(name))
                continue;
            foreach (var (_, field) in Fields(definitions[name]))
            {
                if (NamedItem(field.Type) is { } child)
                    pending.Push(child);
            }
        }
        return visited;
    }

    // Keep only definitions used by both codecs for this member. A shared codec can move to a
    // differently named field of a replacement record.
    private IEnumerable<string> SharedDefinitions(Member member)
    {
        var exported = Reachable(Root(member.Before), Before);
        return Reachable(Root(member.After), After).Where(exported.Contains);
    }

    internal IEnumerable<Edge> Edges(Member member)
    {
        if (Root(member.After) is { } root)
            yield return new Edge(Root(member.Before), root, null);

        foreach (var name in SharedDefinitions(member))
        {
            var oldFields = Fields(Before[name]).ToDictionary(item => item.Path, item => item.Field.Type);
            foreach (var (path, field) in Fields(After[name]))
            {
                if (oldFields.TryGetValue(path, out var old))
                    yield return new Edge(old, field.Type, path);
            }
        }
    }

    // The first difference in what this member's exporter and its built contract put on the wire.
    internal (string Before, string After)? Difference(Member member)
    {
        var before = (member.Before with { Types = default }).Signature;
        var after = (member.After with { Types = default }).Signature;
        if (before != after)
            return (before, after);

        foreach (var name in SharedDefinitions(member).OrderBy(name => name, StringComparer.Ordinal))
        {
            before = ContractSignature.Line(Before[name]);
            after = ContractSignature.Line(After[name]);
            if (before != after)
                return (before, after);
        }
        return null;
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

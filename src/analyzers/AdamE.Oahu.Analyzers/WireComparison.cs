using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;

namespace AdamE.Oahu.Analyzers;

// Keep the exported and built wire graph rooted at each contract member. A field can be
// shared, while a diagnostic on a stream or parameter covers only that member's use.
internal sealed class WireComparison(INamedTypeSymbol contract, ContractModel original, ContractModel built,
    Lazy<Dictionary<string, INamedTypeSymbol>?> originalTypes, ContractValues values, CancellationToken cancellationToken)
{
    internal sealed record Member(string Name, ISymbol Location, ContractModel Before, ContractModel After)
    {
        internal ExporterSignature.CodecChange? Alias { get; set; }
        internal ReportedWireParts Reported { get; } = new();
    }

    internal readonly record struct Edge(ValueTypeModel? Before, ValueTypeModel After, string? Field);

    private readonly Dictionary<string, Dictionary<string, NamedTypeModel>?> _restoredCodecs = new(StringComparer.Ordinal);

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

    private HashSet<string> Reachable(ValueTypeModel? value, Dictionary<string, NamedTypeModel> definitions,
        ReportedWireParts? reported = null, HashSet<string>? skipUses = null)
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
            foreach (var (path, field) in Fields(definitions[name], reported))
            {
                if (skipUses?.Contains(path) != true && NamedItem(field.Type) is { } child)
                    pending.Push(child);
            }
        }
        return visited;
    }

    // Keep only definitions used by both codecs for this member. A shared codec can move to a
    // differently named field of a replacement record. An omitted field or case contributes no
    // new uses of its own, but the same codec may still be reached through another field.
    private IEnumerable<string> SharedDefinitions(Member member)
    {
        var exported = Reachable(Root(member.Before), Before);
        return Reachable(Root(member.After), After, member.Reported).Where(exported.Contains);
    }

    internal IEnumerable<Edge> Edges(Member member)
    {
        if (Root(member.After) is { } root)
            yield return new Edge(Root(member.Before), root, null);

        foreach (var name in SharedDefinitions(member))
        {
            var oldFields = Fields(Before[name]).ToDictionary(item => item.Path, item => item.Field.Type);
            foreach (var (path, field) in Fields(After[name], member.Reported))
            {
                if (oldFields.TryGetValue(path, out var old))
                    yield return new Edge(old, field.Type, path);
            }
        }
    }

    internal void ReportBinding(Member member, string use, ValueTypeModel? before, ValueTypeModel? after,
        Dictionary<string, NamedTypeModel>? selectedInInputs = null, string? describedDefinition = null,
        Func<string, bool>? independentlyRebound = null)
    {
        member.Reported.Bindings[use] = before;
        if (describedDefinition is not null)
            member.Reported.ExplainDefinition(describedDefinition, use);
        if (NamedItem(before) is not { } oldName || NamedItem(after) is not { } newName)
            return;

        // Read the original C# type against today's declarations. A difference that persists
        // even with the old binding restored is independent of the diagnostic on this use.
        // The recorded signature has only wire names, so get the C# type from verified inputs.
        var restored = RestoredCodec(oldName);
        if (restored is null)
            return;

        var exported = Reachable(before, Before);
        foreach (var name in Reachable(after, After))
        {
            if (!exported.Contains(name) || !restored.TryGetValue(name, out var sameBinding))
                continue;
            var previous = ContractSignature.Line(Before[name]);
            var current = ContractSignature.Line(After[name]);
            if (previous == current || previous != ContractSignature.Line(sameBinding))
                continue;
            // A child may have changed only within the replacement parent. Selecting that
            // parent alone would still have produced the child codec visible at generation.
            if (name != newName && independentlyRebound?.Invoke(name) == true)
                continue;
            if (selectedInInputs is not null && !BindingCanExplain(selectedInInputs, newName, name, current))
                continue;
            member.Reported.ExplainDefinition(name, use);
        }
    }

    // A diagnostic on a changed binding describes the selected type itself even when its declaration
    // is missing or incomplete in the inputs. Its children need their own evidence in the inputs.
    internal static bool BindingCanExplain(Dictionary<string, NamedTypeModel> selected, string? root, string name, string line) =>
        (name == root && !selected.ContainsKey(name)) || ContainsLine(selected, name, line);

    internal static bool ContainsLine(Dictionary<string, NamedTypeModel> definitions, string name, string line) =>
        definitions.TryGetValue(name, out var type) && ContractSignature.Line(type) == line;

    internal Dictionary<string, NamedTypeModel>? RestoredCodec(string oldName)
    {
        if (!_restoredCodecs.TryGetValue(oldName, out var restored))
        {
            restored = originalTypes.Value?.TryGetValue(oldName, out var type) == true
                ? ContractModelBuilder.NamedCodec(contract, type, values, cancellationToken) : null;
            _restoredCodecs.Add(oldName, restored);
        }
        return restored;
    }

    // Reporting one field that uses a codec cannot account for a separate path to that
    // codec. Only the bindings that explain this particular definition are set aside.
    internal bool DefinitionIsReported(Member member, string name)
    {
        if (!member.Reported.DefinitionUses.TryGetValue(name, out var uses))
            return false;
        return uses.Contains(member.Name) ||
            !Reachable(Root(member.Before), Before, skipUses: uses).Contains(name) ||
            !Reachable(Root(member.After), After, member.Reported, uses).Contains(name);
    }

    internal (string Before, string After)? UnreportedDifference(Member member)
    {
        if (!member.Reported.Bindings.ContainsKey(member.Name))
        {
            var before = (member.Before with { Types = default }).Signature;
            var after = (member.After with { Types = default }).Signature;
            if (before != after)
                return (before, after);
        }

        foreach (var name in SharedDefinitions(member).OrderBy(name => name, StringComparer.Ordinal))
        {
            if (DefinitionIsReported(member, name))
                continue;
            var before = member.Reported.DefinitionLine(Before[name]);
            var after = member.Reported.DefinitionLine(After[name]);
            if (before != after)
                return (before, after);
        }
        return null;
    }

    internal static ValueTypeModel? Root(ContractModel model) =>
        model.Streams.FirstOrDefault()?.Type ?? model.Members.FirstOrDefault()?.Value?.Type;

    internal static IEnumerable<(string Path, FieldModel Field)> Fields(NamedTypeModel type, ReportedWireParts? reported = null)
    {
        foreach (var field in type.Fields)
        {
            var path = $"{type.Name}.{field.Name}";
            if (reported?.Fields.Contains(path) != true)
                yield return (path, field);
        }
        foreach (var each in type.Cases)
        {
            var path = $"{type.Name}.{each.Name}";
            if (reported?.Cases.Contains(path) == true)
                continue;
            foreach (var field in each.Fields)
                yield return ($"{path}.{field.Name}", field);
        }
    }

    internal static string? NamedItem(ValueTypeModel? value)
    {
        while (value?.Item is { } item)
            value = item;
        return value?.Name;
    }
}

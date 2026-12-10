using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Analyzers;

// Compare what remains reachable on each side after removing precisely the uses, cases and row
// markers that received a diagnostic. A shared type can still be reached through an independent use.
internal sealed class ReportedWireParts
{
    internal HashSet<string> Uses { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Cases { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Rows { get; } = new(StringComparer.Ordinal);
    internal bool IsEmpty => Uses.Count == 0 && Cases.Count == 0 && Rows.Count == 0;

    internal string RemainingSignature(ContractModel model, CancellationToken cancellationToken)
    {
        var streams = model.Streams.Where(stream => !Uses.Contains(stream.Name)).ToImmutableArray();
        var members = model.Members.Where(member => !Uses.Contains(member.Name)).ToImmutableArray();
        var definitions = model.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var pending = new Stack<string>();
        var remaining = new SortedDictionary<string, NamedTypeModel>(StringComparer.Ordinal);
        foreach (var stream in streams)
            Visit(stream.Type);
        foreach (var member in members)
        {
            if (member.Value is { } value)
                Visit(value.Type);
        }

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = pending.Pop();
            if (remaining.ContainsKey(name))
                continue;
            var type = definitions[name];
            remaining.Add(name, type with
            {
                IsKeyed = type.IsKeyed && !Rows.Contains(name),
                Fields = Fields(name, type.Fields),
                Cases = type.Cases.Where(each => !Cases.Contains($"{name}.{each.Name}"))
                    .Select(each => each with { Fields = Fields($"{name}.{each.Name}", each.Fields) }).ToImmutableArray(),
            });
        }

        // An excluded use can change the order in which the contract first reaches its remaining
        // types. Compare those definitions by name while retaining field, case and member order.
        return (model with { Streams = streams, Members = members, Types = remaining.Values.ToImmutableArray() }).Signature;

        EquatableArray<FieldModel> Fields(string owner, EquatableArray<FieldModel> fields)
        {
            var kept = fields.Where(field => !Uses.Contains($"{owner}.{field.Name}")).ToImmutableArray();
            foreach (var field in kept)
                Visit(field.Type);
            return kept;
        }

        void Visit(ValueTypeModel type)
        {
            while (type.Item is { } item)
                type = item;
            if (type.Name is { } name)
                pending.Push(name);
        }
    }
}

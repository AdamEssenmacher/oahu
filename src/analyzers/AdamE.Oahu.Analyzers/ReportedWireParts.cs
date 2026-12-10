using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Analyzers;

// Parts for which a specific diagnostic has already identified the omission in this member.
internal sealed class ReportedWireParts
{
    internal Dictionary<string, ValueTypeModel?> Bindings { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, HashSet<string>> DefinitionUses { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Fields { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Cases { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Rows { get; } = new(StringComparer.Ordinal);

    internal void ExplainDefinition(string name, string use)
    {
        if (!DefinitionUses.TryGetValue(name, out var uses))
            DefinitionUses.Add(name, uses = new HashSet<string>(StringComparer.Ordinal));
        uses.Add(use);
    }

    internal string DefinitionLine(NamedTypeModel type) => ContractSignature.Line(type with
    {
        IsKeyed = type.IsKeyed && !Rows.Contains(type.Name),
        Fields = RemainingFields(type.Name, type.Fields).ToImmutableArray(),
        Cases = type.Cases.Where(each => !Cases.Contains($"{type.Name}.{each.Name}"))
            .Select(each => each with { Fields = RemainingFields($"{type.Name}.{each.Name}", each.Fields).ToImmutableArray() }).ToImmutableArray(),
    });

    private IEnumerable<FieldModel> RemainingFields(string owner, EquatableArray<FieldModel> fields)
    {
        foreach (var field in fields)
        {
            var path = $"{owner}.{field.Name}";
            if (!Fields.Contains(path))
                yield return Bindings.TryGetValue(path, out var previous) && previous is not null ? field with { Type = previous } : field;
        }
    }
}

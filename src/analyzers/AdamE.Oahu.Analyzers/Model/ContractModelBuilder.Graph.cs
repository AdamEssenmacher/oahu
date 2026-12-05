using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// The rules across the records and unions a contract uses, checked once every one of them is read: each can be built,
/// no record holds itself through records alone, and no list's item is no bytes.
/// </summary>
internal sealed partial class ContractModelBuilder
{
    // The item type of every list the contract's values have, with what has the list.
    private readonly List<(ITypeSymbol Item, ISymbol Where)> _lists = [];

    private void CheckAcrossTypes()
    {
        var parts = _order.Where(type => type.TypeKind != TypeKind.Enum)
            .ToDictionary<INamedTypeSymbol, INamedTypeSymbol, ImmutableArray<Part>>(
                type => type, Parts, SymbolEqualityComparer.Default);
        // A record that holds itself through records alone is reported, and the rest is judged as if it were fixed: a
        // union with a case that holds such a record has a case that ends it once the record is, so it is not reported
        // too. A union is reported only when its cases need it again however the records are fixed.
        var cycles = new Dictionary<INamedTypeSymbol, List<(Part Part, Holding Holding)>>(SymbolEqualityComparer.Default);

        // A record ends when every record it holds ends. A record that holds itself never ends, and neither does one
        // that holds it, so the way back is looked for from the records that do not end: from none, when no rule is
        // broken.
        var records = parts.Where(pair => !pair.Key.IsAbstract).ToArray();
        var ends = Closure(records, [], part => part.Fields.Select(field => field.Type).OfType<INamedTypeSymbol>()
            .Where(held => !held.IsAbstract));
        foreach (var type in records.Select(pair => pair.Key).Where(type => !ends.Contains(type)))
        {
            if (PathBack(type, parts, recordsOnly: true) is { } path)
                cycles.Add(type, path);
        }

        // The records and unions that can be built: a record when everything it holds can, and a union when one of its
        // cases can; and the records that hold themselves, taken as built.
        var built = Closure(parts, cycles.Keys, part => part.Fields.Select(field => field.Type).OfType<INamedTypeSymbol>());

        foreach (var type in parts.Keys)
        {
            if (cycles.TryGetValue(type, out var path))
            {
                Problem(ContractRules.Cycles, type,
                    $"Record {type.Name} holds itself through record fields alone: {Describe(path)}. No value of it " +
                    "could ever be built. Make a field on the way nullable or a list, or hold a union with a case " +
                    "that ends it.");
                continue;
            }

            // Any other record or union that cannot be built holds, through what it holds, a union that cannot be built:
            // that one is reported, and fixing it fixes the others.
            if (built.Contains(type) || !type.IsAbstract)
                continue;

            // A way back through a type that can be built is broken there: that type has a case that ends it. So only a
            // way back through types that cannot be built makes the union a cause, and not only a type that holds one.
            if (PathBack(type, parts, recordsOnly: false, past: built) is not null)
            {
                var blocked = parts[type].Select(part =>
                    $"{part.Owner.Name}.{part.Fields.First(field => field.Type is { } held && !built.Contains(held)).Field.Name}");
                Problem(ContractRules.Buildable, type,
                    $"Union {type.Name} has no case that can be built: each holds a value that cannot be built, through " +
                    $"{string.Join(", ", blocked)}. No value of it could ever be sent. Add a case that ends it, or make a " +
                    "field on the way nullable or a list.");
            }
        }

        // The records that are no bytes: those whose fields are all records that are no bytes, such as one with no fields.
        // A union is never one of them, so neither is a record that holds one.
        var none = Closure(records, [], part => part.Fields.All(field => field.Type is not null)
            ? part.Fields.Select(field => field.Type!)
            : null);
        foreach (var (item, where) in _lists)
        {
            if (Held(item) is { IsAbstract: false } record && none.Contains(record))
            {
                Problem(ContractRules.ListItems, where,
                    $"{where.Name} is a list of {record.Name}, a record that is no bytes on the wire. Every item of a list " +
                    "is at least one byte, so that a list's count is never more than its message's length: make the item " +
                    "nullable, or give the record a field.");
            }
        }
    }

    // A record's fields, as one part, or a union's cases' fields, a part for each case.
    private ImmutableArray<Part> Parts(INamedTypeSymbol type)
    {
        var owners = type.IsAbstract ? ContractValues.UnionCases(type).ToArray() : new[] { type };
        return owners.Select(owner => new Part(owner,
                _values.PositionalParameters(owner, _cancellationToken)
                    .Select(field => new Holding(field, Held(field.Type))).ToImmutableArray()))
            .ToImmutableArray();
    }

    // The record or union a field of this type holds: one that is not nullable and not in a list. Every other value
    // can always be built, and is never no bytes.
    private INamedTypeSymbol? Held(ITypeSymbol type) =>
        type is INamedTypeSymbol named && type.NullableAnnotation != NullableAnnotation.Annotated &&
        named.TypeKind != TypeKind.Enum && _types.ContainsKey(named)
            ? named
            : null;

    // The types a rule holds for, when it holds for a type as soon as it holds for every type that one of the type's
    // parts needs. It holds for the types taken as given, and for a type with a part that needs nothing. A part gives
    // no needs when the rule can never hold through it. Each part counts the needs it still waits for, and each type
    // the rule comes to hold for is taken off the count of the parts that wait for it, so every field is looked at once.
    private static HashSet<INamedTypeSymbol> Closure(
        IEnumerable<KeyValuePair<INamedTypeSymbol, ImmutableArray<Part>>> parts, IEnumerable<INamedTypeSymbol> taken,
        Func<Part, IEnumerable<INamedTypeSymbol>?> needs)
    {
        var holds = new HashSet<INamedTypeSymbol>(taken, SymbolEqualityComparer.Default);
        var found = new Queue<INamedTypeSymbol>(holds);
        var waiting = new Dictionary<INamedTypeSymbol, List<Waiting>>(SymbolEqualityComparer.Default);
        foreach (var pair in parts)
        {
            foreach (var part in pair.Value)
            {
                if (needs(part) is not { } needed)
                    continue;

                var waits = new Waiting(pair.Key);
                foreach (var need in needed)
                {
                    waits.For++;
                    if (!waiting.TryGetValue(need, out var forIt))
                        waiting.Add(need, forIt = []);
                    forIt.Add(waits);
                }

                if (waits.For == 0 && holds.Add(pair.Key))
                    found.Enqueue(pair.Key);
            }
        }

        while (found.Count > 0)
        {
            if (!waiting.TryGetValue(found.Dequeue(), out var forIt))
                continue;

            foreach (var waits in forIt)
            {
                if (--waits.For == 0 && holds.Add(waits.Type))
                    found.Enqueue(waits.Type);
            }
        }

        return holds;
    }

    // The shortest way from a type back to itself through the fields that hold records and unions, or through records
    // alone, and never through a type it is told to go past; or null when there is none.
    private static List<(Part Part, Holding Holding)>? PathBack(
        INamedTypeSymbol start, Dictionary<INamedTypeSymbol, ImmutableArray<Part>> parts, bool recordsOnly,
        HashSet<INamedTypeSymbol>? past = null)
    {
        var cameFrom = new Dictionary<INamedTypeSymbol, (INamedTypeSymbol From, Part Part, Holding Holding)>(
            SymbolEqualityComparer.Default);
        var queue = new Queue<INamedTypeSymbol>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var type = queue.Dequeue();
            foreach (var part in parts[type])
            {
                foreach (var holding in part.Fields)
                {
                    if (holding.Type is not { } held || recordsOnly && held.IsAbstract || past?.Contains(held) == true ||
                        cameFrom.ContainsKey(held))
                        continue;

                    cameFrom[held] = (type, part, holding);
                    if (SymbolEqualityComparer.Default.Equals(held, start))
                    {
                        var path = new List<(Part, Holding)>();
                        for (var at = start; path.Count == 0 || !SymbolEqualityComparer.Default.Equals(at, start);)
                        {
                            var step = cameFrom[at];
                            path.Insert(0, (step.Part, step.Holding));
                            at = step.From;
                        }

                        return path;
                    }

                    queue.Enqueue(held);
                }
            }
        }

        return null;
    }

    private static string Describe(List<(Part Part, Holding Holding)> path) =>
        string.Join(", ", path.Select(step => $"{step.Part.Owner.Name}.{step.Holding.Field.Name} holds {step.Holding.Type!.Name}"));

    // A record's fields, or one case's.
    private sealed record Part(INamedTypeSymbol Owner, ImmutableArray<Holding> Fields);

    // A part of a type, and how many of the types it needs the rule does not hold for yet.
    private sealed class Waiting(INamedTypeSymbol type)
    {
        public INamedTypeSymbol Type { get; } = type;

        public int For { get; set; }
    }

    // A field, and the record or union it holds, if it holds one.
    private sealed record Holding(IParameterSymbol Field, INamedTypeSymbol? Type);
}

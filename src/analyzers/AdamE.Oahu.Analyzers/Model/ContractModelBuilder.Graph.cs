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
        foreach (var type in parts.Keys.Where(type => !type.IsAbstract))
        {
            if (PathBack(type, parts, recordsOnly: true) is { } path)
                cycles.Add(type, path);
        }

        var built = Built(parts, cycles.Keys);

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

            if (PathBack(type, parts, recordsOnly: false) is not null)
            {
                var blocked = parts[type].Select(part =>
                    $"{part.Owner.Name}.{part.Fields.First(field => field.Type is { } held && !built.Contains(held)).Field.Name}");
                Problem(ContractRules.Buildable, type,
                    $"Union {type.Name} has no case that can be built: each holds a value that cannot be built, through " +
                    $"{string.Join(", ", blocked)}. No value of it could ever be sent. Add a case that ends it, or make a " +
                    "field on the way nullable or a list.");
            }
        }

        var none = NoBytes(parts);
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
                ContractValues.PositionalParameters(owner, _cancellationToken)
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

    // The records and unions that can be built: a record when everything it holds can, and a union when one of its
    // cases can; and the records taken as built.
    private static HashSet<INamedTypeSymbol> Built(
        Dictionary<INamedTypeSymbol, ImmutableArray<Part>> parts, IEnumerable<INamedTypeSymbol> taken)
    {
        var built = new HashSet<INamedTypeSymbol>(taken, SymbolEqualityComparer.Default);
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var pair in parts.Where(pair => !built.Contains(pair.Key)))
            {
                if (pair.Value.Any(part => part.Fields.All(field => field.Type is null || built.Contains(field.Type))))
                {
                    built.Add(pair.Key);
                    changed = true;
                }
            }
        }

        return built;
    }

    // The records that are no bytes: those whose fields are all records that are no bytes, such as one with no fields.
    private static HashSet<INamedTypeSymbol> NoBytes(Dictionary<INamedTypeSymbol, ImmutableArray<Part>> parts)
    {
        var none = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var pair in parts.Where(pair => !pair.Key.IsAbstract && !none.Contains(pair.Key)))
            {
                if (pair.Value[0].Fields.All(field => field.Type is { IsAbstract: false } held && none.Contains(held)))
                {
                    none.Add(pair.Key);
                    changed = true;
                }
            }
        }

        return none;
    }

    // The shortest way from a type back to itself through the fields that hold records and unions, or through records
    // alone; or null when there is none.
    private static List<(Part Part, Holding Holding)>? PathBack(
        INamedTypeSymbol start, Dictionary<INamedTypeSymbol, ImmutableArray<Part>> parts, bool recordsOnly)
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
                    if (holding.Type is not { } held || recordsOnly && held.IsAbstract || cameFrom.ContainsKey(held))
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

    // A field, and the record or union it holds, if it holds one.
    private sealed record Holding(IParameterSymbol Field, INamedTypeSymbol? Type);
}

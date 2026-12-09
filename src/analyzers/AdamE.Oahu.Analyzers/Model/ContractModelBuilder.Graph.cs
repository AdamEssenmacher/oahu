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
        // that holds it. Of the records that do not end, those on a cycle are found in one walk, and the way back is
        // looked for from each of those alone, within its own cycle: a record that only leads to a cycle has none, and
        // any way back from a record stays among the records that reach it and that it reaches. With no rule broken,
        // there is no record to walk.
        var records = parts.Where(pair => !pair.Key.IsAbstract).ToArray();
        IEnumerable<INamedTypeSymbol> RecordsHeld(INamedTypeSymbol type) =>
            parts[type].SelectMany(part => part.Fields).Select(field => field.Type).OfType<INamedTypeSymbol>()
                .Where(held => !held.IsAbstract);
        var ends = Closure(records, [], part => part.Fields.Select(field => field.Type).OfType<INamedTypeSymbol>()
            .Where(held => !held.IsAbstract));
        var looped = OnCycles(
            records.Select(pair => pair.Key).Where(type => !ends.Contains(type)),
            type => RecordsHeld(type).Where(held => !ends.Contains(held)));
        foreach (var type in records.Select(pair => pair.Key).Where(looped.ContainsKey))
        {
            var cycle = looped[type];
            if (PathBack(type, parts, held => looped.TryGetValue(held, out var its) && its == cycle) is { } path)
                cycles.Add(type, path);
        }

        // The records and unions that can be built: a record when everything it holds can, and a union when one of its
        // cases can; and the records that hold themselves, taken as built.
        var built = Closure(parts, cycles.Keys, part => part.Fields.Select(field => field.Type).OfType<INamedTypeSymbol>());

        // A nested record whose base cannot be found is a part only so that the union is not said to never end while it
        // is there: generated code knows no case of it, and never builds or sends one. So a union that only such a record
        // lets be built rests on its base, as a union with no case does, and has no exporter until it can be read. A case
        // that is known and ends the union is enough on its own.
        var maybe = new HashSet<INamedTypeSymbol>(
            parts.Keys.Where(type => type.IsAbstract).SelectMany(ContractValues.MaybeCases), SymbolEqualityComparer.Default);
        if (maybe.Count > 0)
        {
            var known = Closure(
                parts.Select(pair => new KeyValuePair<INamedTypeSymbol, ImmutableArray<Part>>(
                    pair.Key, pair.Value.Where(part => !maybe.Contains(part.Owner)).ToImmutableArray())),
                cycles.Keys, part => part.Fields.Select(field => field.Type).OfType<INamedTypeSymbol>());
            // Such a record is a part that needs nothing, so its union is always built: what decides is the known parts.
            foreach (var union in parts.Keys.Where(type => type.IsAbstract && !known.Contains(type)))
            {
                foreach (var nested in ContractValues.MaybeCases(union))
                    MeetDeclaration(nested.BaseType!, nested);
            }
        }

        // A way back through a type that can be built is broken there: that type has a case that ends it. So a union
        // that cannot be built is a cause, and not only a type that holds one, when it is on a cycle of the types that
        // cannot be built.
        var stuck = OnCycles(
            parts.Keys.Where(type => !built.Contains(type)),
            type => parts[type].SelectMany(part => part.Fields).Select(field => field.Type).OfType<INamedTypeSymbol>()
                .Where(held => !built.Contains(held)));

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

            if (stuck.ContainsKey(type))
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
        // A union is never one of them, so neither is a record that holds one. A record whose fields cannot be read is
        // reported as that, and has no fields here, but it is not taken for one with none, nor is a record that holds it.
        // As a record with no fields, it already ends and can be built.
        var unreadable = new HashSet<INamedTypeSymbol>(
            records.Select(pair => pair.Key).Where(type => _values.Unreadable(type, _cancellationToken) is not null),
            SymbolEqualityComparer.Default);
        var none = Closure(records.Where(pair => !unreadable.Contains(pair.Key)), [], part => part.Fields.All(field => field.Type is not null)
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

    // A record's fields, as one part, or a union's cases' fields, a part for each case. A generic case is refused and
    // its fields are not read: it is a part with none, a case that ends its union, so that nothing is said of what it
    // would hold. So is a nested type deriving from the union that is no record, which its author meant for a case, and
    // a nested record whose base cannot be found, which its author may have. A union is not reported as one that cannot
    // be built while a case that is not known might build it.
    private ImmutableArray<Part> Parts(INamedTypeSymbol type)
    {
        var owners = type.IsAbstract ? ContractValues.UnionCases(type).ToArray() : new[] { type };
        var meant = type.IsAbstract ? ContractValues.MeantCases(type).Concat(ContractValues.MaybeCases(type)) : [];
        return owners.Select(owner => new Part(owner, owner.IsGenericType
                ? ImmutableArray<Holding>.Empty
                : _values.PositionalParameters(owner, _cancellationToken)
                    .Select(field => new Holding(field, Held(field.Type))).ToImmutableArray()))
            .Concat(meant.Select(nested => new Part(nested, ImmutableArray<Holding>.Empty)))
            .ToImmutableArray();
    }

    // The record or union a field of this type holds: one that is not nullable and not in a list. Every other value
    // can always be built, and is never no bytes. A reference type with no nullable annotation may be null in C#, and is
    // reported as that, OAHU038, alone: it is not taken to hold its type, so that it starts no cycle and is no list's
    // item that is no bytes until it says whether it is nullable.
    private INamedTypeSymbol? Held(ITypeSymbol type) =>
        type is INamedTypeSymbol named && type.NullableAnnotation == NullableAnnotation.NotAnnotated &&
        named.TypeKind != TypeKind.Enum && _types.ContainsKey(named)
            ? named
            : null;

    // The types a rule holds for, when it holds for a type as soon as it holds for every type that one of the type's
    // parts needs. It holds for the types taken as given, and for a type with a part that needs nothing. A part gives
    // no needs when the rule can never hold through it. Each part counts the needs it still waits for, and each type
    // the rule comes to hold for is taken off the count of the parts that wait for it, so every field is looked at once.
    private HashSet<INamedTypeSymbol> Closure(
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
            _cancellationToken.ThrowIfCancellationRequested();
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

    // The types on a cycle of the graph whose edges next gives, each with the number of its cycle: the types that each
    // reach the others, Tarjan's strongly connected components of more than one type, or of one that holds itself.
    // Found in one walk, which keeps its own stack, so that a long chain of types does not overflow the thread's.
    private Dictionary<INamedTypeSymbol, int> OnCycles(
        IEnumerable<INamedTypeSymbol> types, Func<INamedTypeSymbol, IEnumerable<INamedTypeSymbol>> next)
    {
        var index = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        var low = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        var open = new Stack<INamedTypeSymbol>();
        var isOpen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var walk = new Stack<(INamedTypeSymbol Type, IEnumerator<INamedTypeSymbol> Next)>();
        var cycles = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        foreach (var root in types)
        {
            if (index.ContainsKey(root))
                continue;

            Visit(root);
            while (walk.Count > 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var (type, edges) = walk.Peek();
                if (edges.MoveNext())
                {
                    var held = edges.Current;
                    if (!index.ContainsKey(held))
                        Visit(held);
                    else if (isOpen.Contains(held))
                        low[type] = Math.Min(low[type], index[held]);
                    continue;
                }

                walk.Pop();
                if (walk.Count > 0)
                    low[walk.Peek().Type] = Math.Min(low[walk.Peek().Type], low[type]);
                if (low[type] != index[type])
                    continue;

                var members = new List<INamedTypeSymbol>();
                INamedTypeSymbol member;
                do
                {
                    member = open.Pop();
                    isOpen.Remove(member);
                    members.Add(member);
                }
                while (!SymbolEqualityComparer.Default.Equals(member, type));

                if (members.Count > 1 || next(type).Contains(type, SymbolEqualityComparer.Default))
                {
                    foreach (var on in members)
                        cycles.Add(on, index[type]);
                }
            }
        }

        return cycles;

        void Visit(INamedTypeSymbol type)
        {
            index[type] = low[type] = index.Count;
            open.Push(type);
            isOpen.Add(type);
            walk.Push((type, next(type).GetEnumerator()));
        }
    }

    // The shortest way from a type back to itself through the fields that hold records and unions, and only through the
    // types it is told to stay within; or null when there is none.
    private List<(Part Part, Holding Holding)>? PathBack(
        INamedTypeSymbol start, Dictionary<INamedTypeSymbol, ImmutableArray<Part>> parts, Func<INamedTypeSymbol, bool> within)
    {
        var cameFrom = new Dictionary<INamedTypeSymbol, (INamedTypeSymbol From, Part Part, Holding Holding)>(
            SymbolEqualityComparer.Default);
        var queue = new Queue<INamedTypeSymbol>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var type = queue.Dequeue();
            foreach (var part in parts[type])
            {
                foreach (var holding in part.Fields)
                {
                    if (holding.Type is not { } held || !within(held) || cameFrom.ContainsKey(held))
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

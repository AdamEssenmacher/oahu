using System;
using System.Collections.Generic;
using System.Linq;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// The rules across a contract's records and unions, over its model alone: no record holds itself through records
/// alone, every record and union can be built, and which records are no bytes on the wire. A named type is known by its
/// name, which no other type of the contract has, and every name a field uses is one of the types given.
/// </summary>
internal static class ContractValueGraph
{
    /// <summary>
    /// The records that hold themselves through record fields alone, with no list, nullable value or union on the way,
    /// in the order of the types. No value of one could ever be built.
    /// </summary>
    internal static IEnumerable<NamedTypeModel> HoldingThemselves(IReadOnlyList<NamedTypeModel> types)
    {
        var named = Named(types);
        var records = types.Where(type => type.Kind == NamedKind.Record).ToArray();

        // A record ends when every record it holds ends. One that holds itself never ends, and neither does one that
        // holds it, so only a record that does not end is looked at for a way back to itself.
        var ends = Closure(records, [], fields => Held(fields, named, recordsOnly: true));
        return records.Where(record => !ends.Contains(record.Name) && Reaches(record, named, recordsOnly: true, past: ends));
    }

    /// <summary>
    /// The unions with no case that can be built, each holding itself through records and unions that cannot be built
    /// either, in the order of the types. A record that holds itself is taken as built, since it is the cause, and a
    /// record or union that only holds one of these is not one, since fixing the union fixes it.
    /// </summary>
    internal static IEnumerable<NamedTypeModel> NeverBuilt(IReadOnlyList<NamedTypeModel> types)
    {
        var named = Named(types);

        // A record can be built when everything it holds can, and a union when one of its cases can.
        var built = Closure(types, HoldingThemselves(types).Select(record => record.Name), fields => Held(fields, named, recordsOnly: false));
        return types.Where(type => type.Kind == NamedKind.Union && !built.Contains(type.Name) &&
            Reaches(type, named, recordsOnly: false, past: built));
    }

    /// <summary>
    /// The names of the records that are no bytes on the wire: those whose fields are all records that are no bytes,
    /// such as a record with no fields. A union is never one, and neither is a record that holds one.
    /// </summary>
    internal static HashSet<string> NoBytes(IReadOnlyList<NamedTypeModel> types)
    {
        var named = Named(types);
        return Closure(types.Where(type => type.Kind == NamedKind.Record), [], fields =>
        {
            var held = Held(fields, named, recordsOnly: false).ToArray();
            return held.Length == fields.Count ? held : null;
        });
    }

    private static Dictionary<string, NamedTypeModel> Named(IReadOnlyList<NamedTypeModel> types) =>
        types.ToDictionary(type => type.Name, StringComparer.Ordinal);

    // A record's fields, as one part, or a union's cases' fields, a part for each case.
    private static IEnumerable<IReadOnlyList<FieldModel>> Parts(NamedTypeModel type) =>
        type.Kind == NamedKind.Union ? type.Cases.Select(@case => (IReadOnlyList<FieldModel>)@case.Fields) : [type.Fields];

    // The records, or records and unions, that fields hold: those that are not nullable and not in a list. Every other
    // value can always be built, and is never no bytes.
    private static IEnumerable<string> Held(IReadOnlyList<FieldModel> fields, Dictionary<string, NamedTypeModel> named, bool recordsOnly) =>
        fields.Select(field => field.Type)
            .Where(type => type.Kind == ValueKind.Named && !type.IsNullable && named[type.Name!].Kind switch
            {
                NamedKind.Record => true,
                NamedKind.Union => !recordsOnly,
                _ => false,
            })
            .Select(type => type.Name!);

    // The types a rule holds for, when it holds for a type as soon as it holds for every type that one of the type's
    // parts needs. It holds for the types taken as given, and for a type with a part that needs nothing. A part gives
    // no needs when the rule can never hold through it. Each part counts the needs it still waits for, and each type
    // the rule comes to hold for is taken off the count of the parts that wait for it, so every field is looked at once.
    private static HashSet<string> Closure(
        IEnumerable<NamedTypeModel> types, IEnumerable<string> taken, Func<IReadOnlyList<FieldModel>, IEnumerable<string>?> needs)
    {
        var holds = new HashSet<string>(taken, StringComparer.Ordinal);
        var found = new Queue<string>(holds);
        var waiting = new Dictionary<string, List<Waiting>>(StringComparer.Ordinal);
        foreach (var type in types)
        {
            foreach (var part in Parts(type))
            {
                if (needs(part) is not { } needed)
                    continue;

                var waits = new Waiting(type.Name);
                foreach (var need in needed)
                {
                    waits.For++;
                    if (!waiting.TryGetValue(need, out var forIt))
                        waiting.Add(need, forIt = []);
                    forIt.Add(waits);
                }

                if (waits.For == 0 && holds.Add(type.Name))
                    found.Enqueue(type.Name);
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

    // Whether a type holds itself, through the fields that hold records and unions, or records alone, and never
    // through a type it is told to go past.
    private static bool Reaches(NamedTypeModel start, Dictionary<string, NamedTypeModel> named, bool recordsOnly, HashSet<string> past)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<NamedTypeModel>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            foreach (var held in Parts(queue.Dequeue()).SelectMany(fields => Held(fields, named, recordsOnly)))
            {
                if (held == start.Name)
                    return true;
                if (!past.Contains(held) && seen.Add(held))
                    queue.Enqueue(named[held]);
            }
        }

        return false;
    }

    // A part of a type, and how many of the types it needs the rule does not hold for yet.
    private sealed class Waiting(string type)
    {
        public string Type { get; } = type;

        public int For { get; set; }
    }
}

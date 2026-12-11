using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// The rules across the records and unions a contract uses, checked once every one of them is read: each can be built,
/// no record holds itself through records alone, and no list's item is no bytes.
/// </summary>
internal sealed partial class ContractModelBuilder
{
    // The runtime's OahuFormat.MaxNestingDepth. The analyzer runs independently of the runtime assembly, so a test
    // keeps the two equal.
    internal const int MaxWireDepth = 64;
    private const int MaxZeroByteConstructions = 256;

    // The item type of every list the contract's values have, with what has the list.
    private readonly List<(ITypeSymbol Item, ISymbol Where)> _lists = [];

    // Only a whole stream value, keyed-list row or method argument must have some representation.
    // A nullable can send null and a list can send an empty list, even when its item is too deep.
    private readonly List<(INamedTypeSymbol Type, ISymbol Where)> _requiredValues = [];

    private ValueTypeModel? MemberValue(ITypeSymbol type, ISymbol where, bool unitAllowed)
    {
        var value = Value(type, where, unitAllowed);
        if (value is { Kind: ValueKind.Named, IsNullable: false } && Held(type) is { } held)
            _requiredValues.Add((held, where));
        return value;
    }

    private void CheckAcrossTypes()
    {
        var parts = _order.Where(type => type.TypeKind != TypeKind.Enum)
            .ToDictionary<INamedTypeSymbol, INamedTypeSymbol, ImmutableArray<Part>>(
                type => type, Parts, SymbolEqualityComparer.Default);
        // A record that holds itself through records alone is reported, and the rest is judged as if it were fixed: a
        // union with a case that holds such a record has a case that ends it once the record is, so it is not reported
        // too. A union is reported only when its cases need it again however the records are fixed.
        var cycles = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var reported = new Dictionary<INamedTypeSymbol, (List<(Part Part, Holding Holding)> Path, int Records)>(SymbolEqualityComparer.Default);

        // A record ends when every record it holds ends. A record that holds itself never ends, and neither does one
        // that holds it. Of the records that do not end, those on a cycle are found in one walk, each with the set of
        // records that hold each other with it: any way back from a record stays among them. Each set is one cause, and
        // is reported once, at the record of it whose full name comes first, so that every contract that reaches the set
        // names the same record, with its way back, looked for from that record alone: a way from each record of a set
        // would cost the square of the set's size. Two records of one full name, under extern aliases, are of two
        // assemblies, as a record is not generic: the one whose assembly's name comes first is reported. With no rule
        // broken, there is no record to walk.
        var records = parts.Where(pair => !pair.Key.IsAbstract).ToArray();
        IEnumerable<INamedTypeSymbol> RecordsHeld(INamedTypeSymbol type) =>
            parts[type].SelectMany(part => part.Fields).Select(field => field.Type).OfType<INamedTypeSymbol>()
                .Where(held => !held.IsAbstract);
        var ends = Closure(records, [], part => part.Fields.Select(field => field.Type).OfType<INamedTypeSymbol>()
            .Where(held => !held.IsAbstract));
        var looped = OnCycles(
            records.Select(pair => pair.Key).Where(type => !ends.Contains(type)),
            type => RecordsHeld(type).Where(held => !ends.Contains(held)));
        cycles.UnionWith(looped.Keys);
        foreach (var set in looped.GroupBy(pair => pair.Value, pair => pair.Key))
        {
            var first = set.OrderBy(type => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), StringComparer.Ordinal)
                .ThenBy(type => type.ContainingAssembly.Identity.GetDisplayName(), StringComparer.Ordinal).First();
            if (PathBack(first, parts, held => looped.TryGetValue(held, out var its) && its == set.Key) is { } path)
                reported.Add(first, (path, set.Count()));
        }

        // The records and unions that can be built: a record when everything it holds can, and a union when one of its
        // cases can; and the records that hold themselves, taken as built, since their cycle is reported on its own.
        // The queue visits types in increasing depth. A part becomes possible when its deepest required field
        // is ready. For a union the first such part is its shallowest case, including when other cases recur.
        // A record on a cycle is taken at depth 1, the least it can have however its cycle is fixed, so a depth
        // past the limit is one that no fix of the cycle brings back within it.
        var tooDeep = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        var built = Closure(parts, cycles, HeldFields, (type, depth) =>
        {
            if (depth > MaxWireDepth)
                tooDeep.Add(type, depth);
        });
        foreach (var (type, where) in _requiredValues)
        {
            if (tooDeep.TryGetValue(type, out var depth))
            {
                Problem(ContractRules.MinimumWireDepth, where,
                    $"{where.Name} requires a {type.Name} value of nesting depth {depth} or more. The wire limit is " +
                    $"{MaxWireDepth}. Shorten the required fields or provide a shallower value.");
            }
        }

        static IEnumerable<INamedTypeSymbol> HeldFields(Part part) =>
            part.Fields.Select(field => field.Type).OfType<INamedTypeSymbol>();

        // A way back through a type that can be built is broken there: that type has a case that ends it. So a union
        // that cannot be built is a cause, and not only a type that holds one, when it is on a cycle of the types that
        // cannot be built.
        var stuck = OnCycles(
            parts.Keys.Where(type => !built.Contains(type)),
            type => parts[type].SelectMany(part => part.Fields).Select(field => field.Type).OfType<INamedTypeSymbol>()
                .Where(held => !built.Contains(held)));

        foreach (var type in parts.Keys)
        {
            if (reported.TryGetValue(type, out var cycle))
            {
                // The records of the set the way back does not go through hold each other too, and are named only by
                // their number, so the message stays short however large the set is.
                var others = cycle.Records - cycle.Path.Count;
                Problem(ContractRules.Cycles, type,
                    $"{Describe(cycle.Path)}. No value of it could ever be built. " +
                    (others > 0 ? $"It and {others} more record{(others == 1 ? "" : "s")} not on this way hold each other " +
                        "through record fields alone: once this way is fixed, a way back left among them is reported. " : "") +
                    "Make a field on the way nullable or a list, or hold a union with a case that ends it.");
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
        var costs = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        var none = Closure(records.Where(pair => !unreadable.Contains(pair.Key)), [], part => part.Fields.All(field => field.Type is not null)
            ? part.Fields.Select(field => field.Type!)
            : null, CountConstructions);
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

        // The closure visits a zero-byte record after every field type has its cost. Each field occurrence
        // constructs its own value. Report the first record over budget on each path through the graph.
        void CountConstructions(INamedTypeSymbol record, int _)
        {
            var count = 1;
            foreach (var field in parts[record][0].Fields)
            {
                var child = costs[field.Type!];
                if (child > MaxZeroByteConstructions)
                {
                    costs.Add(record, child);
                    return;
                }

                count = Math.Min(MaxZeroByteConstructions + 1, count + child);
            }

            costs.Add(record, count);
            if (count > MaxZeroByteConstructions)
            {
                Problem(ContractRules.ZeroByteConstruction, record,
                    $"Reading {record.Name} from zero bytes would construct more than {MaxZeroByteConstructions} records. " +
                    "Reduce the number of nested or repeated record fields.");
            }
        }
    }

    // A record's fields, as one part, or a union's cases' fields, a part for each case. A generic case is refused and
    // its fields are not read: it is a part with none, a case that ends its union, so that nothing is said of what it
    // would hold. So is a nested type deriving from the union that is no record, which its author meant for a case. A
    // union is not reported as one that cannot be built while a case that is not known might build it.
    private ImmutableArray<Part> Parts(INamedTypeSymbol type)
    {
        var owners = type.IsAbstract ? ContractValues.UnionCases(type).ToArray() : new[] { type };
        var meant = type.IsAbstract ? ContractValues.MeantCases(type) : [];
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
        Func<Part, IEnumerable<INamedTypeSymbol>?> needs, Action<INamedTypeSymbol, int>? visit = null)
    {
        var holds = new HashSet<INamedTypeSymbol>(taken, SymbolEqualityComparer.Default);
        var found = new Queue<(INamedTypeSymbol Type, int Depth)>(holds.Select(type => (type, 1)));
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
                    found.Enqueue((pair.Key, 1));
            }
        }

        while (found.Count > 0)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var (type, depth) = found.Dequeue();
            visit?.Invoke(type, depth);
            if (!waiting.TryGetValue(type, out var forIt))
                continue;

            foreach (var waits in forIt)
            {
                if (--waits.For == 0 && holds.Add(waits.Type))
                    found.Enqueue((waits.Type, depth + 1));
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
                            path.Add((step.Part, step.Holding));
                            at = step.From;
                        }

                        // The steps were found from the last to the first.
                        path.Reverse();
                        return path;
                    }

                    queue.Enqueue(held);
                }
            }
        }

        return null;
    }

    // The record a way back is from, and the way: each step of it while it is short, and otherwise its first steps and
    // its last, with the number of the steps between them. A record is named by its name alone, as long as no other
    // record the message names has that name: those that share one are each named in full, with their namespaces and
    // the types they are nested in, so that the message says which is meant. A record of a step that is not shown is
    // not named, and so changes no name. Two records that are still named alike, as records of one full name of two
    // assemblies are, are each followed by the name of its assembly, as in R, in Library; or by the assembly's whole
    // identity, with its version, culture and key, when another of them is of an assembly of that name too. An
    // assembly's name or culture with any mark but a dot, underscore or hyphen is quoted, as in R, in "Other; R.Missing",
    // so that a name never reads as another's identity. The field of a step is named before its record's assembly, as
    // in R.Next, in Library, and then the steps are set apart by semicolons.
    private static string Describe(List<(Part Part, Holding Holding)> path)
    {
        const int Shown = 8;
        var last = path[path.Count - 1];
        var whole = path.Count <= 2 * Shown;
        var first = whole ? path : path.Take(Shown).ToList();
        var records = first.Append(last).SelectMany(step => new[] { step.Part.Owner, step.Holding.Type! })
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).ToArray();
        var shared = new HashSet<string>(
            records.GroupBy(named => named.Name, StringComparer.Ordinal)
                .Where(named => named.Select(record => record.ToDisplayString()).Distinct(StringComparer.Ordinal).Count() > 1)
                .Select(named => named.Key),
            StringComparer.Ordinal);
        string Name(INamedTypeSymbol record) => shared.Contains(record.Name) ? record.ToDisplayString() : record.Name;
        var assemblies = new Dictionary<INamedTypeSymbol, string>(SymbolEqualityComparer.Default);
        foreach (var alike in records.GroupBy(Name, StringComparer.Ordinal).Where(alike => alike.Count() > 1))
        {
            // No two match: unquoted names have no comma, identities always do, and quoted names start with a quote.
            foreach (var record in alike)
            {
                assemblies.Add(record, alike.Count(other => other.ContainingAssembly.Name == record.ContainingAssembly.Name) > 1
                    ? Identity(record.ContainingAssembly.Identity)
                    : Quoted(record.ContainingAssembly.Name));
            }
        }

        // A record's assembly is set off by commas, and the comma or full stop after a step closes it.
        string In(INamedTypeSymbol record) => assemblies.TryGetValue(record, out var assembly) ? $", in {assembly}" : "";
        string Closed(INamedTypeSymbol record) => assemblies.ContainsKey(record) ? "," : "";
        string Step((Part Part, Holding Holding) step) =>
            $"{Name(step.Part.Owner)}.{step.Holding.Field.Name}{In(step.Part.Owner)}{Closed(step.Part.Owner)} holds " +
            $"{Name(step.Holding.Type!)}{In(step.Holding.Type!)}";

        // The way's last step holds the record the way is from. Its steps are set apart by commas, or by semicolons
        // when a record of it is named with its assembly, whose commas would otherwise read as the end of a step.
        var start = last.Holding.Type!;
        var apart = assemblies.Count > 0 ? "; " : ", ";
        var way = string.Join(apart, first.Select(Step));
        return $"Record {Name(start)}{In(start)}{Closed(start)} holds itself through record fields alone: " +
            (whole ? way : $"{way}{apart}then {path.Count - Shown - 1} fields more{apart}then {Step(last)}");

        // An assembly's identity as the compiler writes it, as in Lib, Version=1.0.0.0, Culture=neutral,
        // PublicKeyToken=null, with its name and culture each quoted where it needs to be. It is written from the
        // identity's parts, so that nothing in them is checked again.
        static string Identity(AssemblyIdentity identity)
        {
            // The compiler reads the culture neutral, in any case, as the empty one, from source and metadata alike.
            var culture = identity.CultureName.Length == 0 ? "neutral" : Quoted(identity.CultureName);
            var token = identity.PublicKeyToken.IsDefaultOrEmpty
                ? "null"
                : string.Concat(identity.PublicKeyToken.Select(part => part.ToString("x2", CultureInfo.InvariantCulture)));
            return $"{Quoted(identity.Name)}, Version={identity.Version}, Culture={culture}, PublicKeyToken={token}" +
                (identity.IsRetargetable ? ", Retargetable=Yes" : "") +
                (identity.ContentType == AssemblyContentType.WindowsRuntime ? ", ContentType=WindowsRuntime" : "");
        }

        // A name of letters, digits, dots, underscores and hyphens as it is; any other in double quotes, so that no
        // comma, semicolon or other mark in it reads as the message's own. In the quotes, a quote or backslash is after
        // a backslash; a line feed, carriage return or tab is \n, \r or \t; and each code point that can be unseen, or
        // seen as another, is written as \uXXXX, or \UXXXXXXXX past U+FFFF, so that two names never read alike and the
        // message stays one line in its order: a control (Cc), format (Cf), surrogate (Cs), private use (Co), unassigned
        // (Cn), nonspacing or enclosing mark (Mn, Me), line or paragraph separator (Zl, Zp), or space (Zs) but U+0020.
        static string Quoted(string name)
        {
            if (name.Length > 0 && name.All(character => char.IsLetterOrDigit(character) || character is '.' or '_' or '-'))
                return name;

            var quoted = new StringBuilder("\"");
            for (var at = 0; at < name.Length; at++)
            {
                var character = name[at];
                var pair = char.IsSurrogatePair(name, at);
                var point = pair ? char.ConvertToUtf32(name, at) : character;
                if (character is '"' or '\\')
                    quoted.Append('\\').Append(character);
                else if (character is '\n' or '\r' or '\t')
                    quoted.Append(character switch { '\n' => "\\n", '\r' => "\\r", _ => "\\t" });
                else if (Unseen(CharUnicodeInfo.GetUnicodeCategory(name, at), point))
                    quoted.Append(pair ? "\\U" : "\\u").Append(point.ToString(pair ? "X8" : "X4", CultureInfo.InvariantCulture));
                else
                    quoted.Append(name, at, pair ? 2 : 1);
                if (pair)
                    at++;
            }

            return quoted.Append('"').ToString();
        }

        static bool Unseen(UnicodeCategory category, int point) => category is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
            or UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator || (category is UnicodeCategory.SpaceSeparator && point != ' ');
    }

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

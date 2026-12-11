using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// The rules across the records and unions a contract uses, checked once every one of them is read: each can be built,
/// no record holds itself through records alone, no list's item is no bytes, no record read from no bytes constructs
/// too many, and no required value is too deep. ContractChecks decides them on a graph of indexes; the builder gives it
/// the graph and writes each finding's message, with the names and places only the symbols have.
/// </summary>
internal sealed partial class ContractModelBuilder
{
    // The one limit, ContractChecks.MaxWireDepth, by the name a test that keeps it equal to the runtime's reads.
    internal const int MaxWireDepth = ContractChecks.MaxWireDepth;

    // The item type of every list the contract's values have, with what has the list.
    private readonly List<(ITypeSymbol Item, ISymbol Where)> _lists = [];

    // Only a whole stream value, keyed-list row or method argument must have some representation.
    // A nullable can send null and a list can send an empty list, even when its item is too deep.
    private readonly List<(INamedTypeSymbol Type, ISymbol Where)> _requiredValues = [];

    internal ValueTypeModel? MemberValue(ITypeSymbol type, ISymbol where, bool unitAllowed)
    {
        var value = Value(type, where, unitAllowed);
        if (value is { Kind: ValueKind.Named, IsNullable: false } && Held(type) is { } held)
            _requiredValues.Add((held, where));
        return value;
    }

    // The rules across the records and unions, checked by ContractChecks on a graph of their indexes, each reported here
    // in the order the checks give, with the names and places only the symbols have.
    private void CheckAcrossTypes()
    {
        // A node for each record and union, by its identity, in the order they are reached.
        var types = _order.Where(type => type.TypeKind != TypeKind.Enum).ToArray();
        var nodes = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        foreach (var type in types)
            nodes.Add(type, nodes.Count);
        var parts = types.Select(Parts).ToArray();
        // A field's type is a record or union of the contract, which Held finds among the types read, so it has a node.
        int Node(INamedTypeSymbol? held) => held is null ? ContractChecks.Nothing : nodes[held];

        // A required value or a list's item with no node is no use of the graph's, and the checks skip it.
        int Use(INamedTypeSymbol? held) =>
            held is not null && nodes.TryGetValue(held, out var node) ? node : ContractChecks.Nothing;
        var graph = new ContractChecks.ValueGraph(
            [.. types.Select((type, node) => new ContractChecks.GraphNode(type.IsAbstract,
                !type.IsAbstract && _values.Unreadable(type, _cancellationToken) is not null,
                [.. parts[node].Select(part => new ContractChecks.GraphPart([.. part.Fields.Select(field => Node(field.Type))]))]))],
            [.. _requiredValues.Select(required => Use(required.Type))],
            [.. _lists.Select(list => Use(Held(list.Item)))]);

        // A set of records that hold each other is reported at the record of it whose full name comes first, so that
        // every contract that reaches the set names the same record. Two records of one full name, under extern
        // aliases, are of two assemblies, as a record is not generic: the one whose assembly's name comes first is
        // reported.
        int ReportAt(IReadOnlyList<int> set) =>
            set.OrderBy(node => types[node].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), StringComparer.Ordinal)
                .ThenBy(node => types[node].ContainingAssembly.Identity.GetDisplayName(), StringComparer.Ordinal).First();

        foreach (var finding in ContractChecks.CheckGraph(graph, ReportAt, _cancellationToken))
        {
            var type = types[finding.Node];
            switch (finding.Rule)
            {
                case ContractRules.MinimumWireDepth:
                    var where = _requiredValues[finding.Use].Where;
                    Problem(ContractRules.MinimumWireDepth, where,
                        $"{where.Name} requires a {type.Name} value of nesting depth {finding.Depth} or more. The wire limit is " +
                        $"{MaxWireDepth}. Shorten the required fields or provide a shallower value.");
                    break;
                case ContractRules.Cycles:
                    // The records of the set the way back does not go through hold each other too, and are named only by
                    // their number, so the message stays short however large the set is.
                    var path = finding.WayBack.Select(step =>
                        (parts[step.Node][step.Part], parts[step.Node][step.Part].Fields[step.Field])).ToList();
                    var others = finding.SetSize - path.Count;
                    Problem(ContractRules.Cycles, type,
                        $"{Describe(path, _contract.ContainingAssembly)}. No value of it could ever be built. " +
                        (others > 0 ? $"It and {others} more record{(others == 1 ? "" : "s")} not on this way hold each other " +
                            "through record fields alone: once this way is fixed, a way back left among them is reported. " : "") +
                        "Make a field on the way nullable or a list, or hold a union with a case that ends it.");
                    break;
                case ContractRules.Buildable:
                    var blocked = parts[finding.Node].Select((part, index) =>
                        $"{part.Owner.Name}.{part.Fields[finding.Blocking[index]].Field.Name}");
                    UnionProblem(ContractRules.Buildable, type,
                        $"Union {type.Name} has no case that can be built: each holds a value that cannot be built, through " +
                        $"{string.Join(", ", blocked)}. No value of it could ever be sent. Add a case that ends it, or make a " +
                        "field on the way nullable or a list.");
                    break;
                case ContractRules.ZeroByteConstruction:
                    Problem(ContractRules.ZeroByteConstruction, type,
                        $"Reading {type.Name} from zero bytes would construct more than {ContractChecks.MaxZeroByteConstructions} records. " +
                        "Reduce the number of nested or repeated record fields.");
                    break;
                case ContractRules.ListItems:
                    var list = _lists[finding.Use].Where;
                    Problem(ContractRules.ListItems, list,
                        $"{list.Name} is a list of {type.Name}, a record that is no bytes on the wire. Every item of a list " +
                        "is at least one byte, so that a list's count is never more than its message's length: make the item " +
                        "nullable, or give the record a field.");
                    break;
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

    // The record a way back is from, and the way: each step of it while it is short, and otherwise its first steps and
    // its last, with the number of the steps between them. A record is named by its name alone, as long as no other
    // record the message names has that name: those that share one are each named in full, with their namespaces and
    // the types they are nested in, so that the message says which is meant. A record of a step that is not shown is
    // not named, and so changes no name. Two records that are still named alike, as records of one full name of two
    // assemblies are, are each followed by its assembly, as AssemblyLabels says, as in R, in Library. The field of a
    // step is named before its record's assembly, as in R.Next, in Library, and then the steps are set apart by
    // semicolons.
    private static string Describe(List<(Part Part, Holding Holding)> path, IAssemblySymbol own)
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
        var assemblies = new AssemblyLabels(records, Name, own);

        // A record's assembly is set off by commas, and the comma or full stop after a step closes it.
        string Closed(INamedTypeSymbol record) => assemblies.Has(record) ? "," : "";
        string Step((Part Part, Holding Holding) step) =>
            $"{assemblies.Named($"{Name(step.Part.Owner)}.{step.Holding.Field.Name}", step.Part.Owner)}{Closed(step.Part.Owner)} holds " +
            assemblies.Named(Name(step.Holding.Type!), step.Holding.Type!);

        // The way's last step holds the record the way is from. Its steps are set apart by commas, or by semicolons
        // when a record of it is named with its assembly, whose commas would otherwise read as the end of a step.
        var start = last.Holding.Type!;
        var apart = assemblies.Any ? "; " : ", ";
        var way = string.Join(apart, first.Select(Step));
        return $"Record {assemblies.Named(Name(start), start)}{Closed(start)} holds itself through record fields alone: " +
            (whole ? way : $"{way}{apart}then {path.Count - Shown - 1} fields more{apart}then {Step(last)}");
    }

    // A record's fields, or one case's.
    private sealed record Part(INamedTypeSymbol Owner, ImmutableArray<Holding> Fields);

    // A field, and the record or union it holds, if it holds one.
    private sealed record Holding(IParameterSymbol Field, INamedTypeSymbol? Type);
}

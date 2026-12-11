using System;
using System.Collections.Generic;
using System.Threading;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>The first stream or method value requiring each codec. Analysis uses bound symbols and emission uses the validated wire names.</summary>
internal static class CodecUsage
{
    // The values a model's exporter writes, every stream's, or reads, each editable's edit and each value a method takes.
    internal static IEnumerable<ValueTypeModel> Roots(ContractModel model, bool reading)
    {
        foreach (var stream in model.Streams)
        {
            if (!reading || stream.Kind == StreamKind.Editable)
                yield return stream.Type;
        }
        if (reading)
        {
            foreach (var member in model.Members)
            {
                if (member.Value is { } parameter)
                    yield return parameter.Type;
            }
        }
    }

    internal static HashSet<T> Reached<T>(IEnumerable<ValueTypeModel> roots,
        Func<ValueTypeModel, T?> resolve, Func<T, NamedTypeModel> declaration, IEqualityComparer<T> comparer,
        Action<T, ValueTypeModel>? onFirstUse = null, CancellationToken cancellationToken = default) where T : class
    {
        var reached = new HashSet<T>(comparer);
        var pending = new Stack<ValueTypeModel>();
        foreach (var root in roots)
            Visit(root);
        return reached;

        void Visit(ValueTypeModel root)
        {
            pending.Push(root);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (resolve(pending.Pop()) is not { } key || !reached.Add(key))
                    continue;

                onFirstUse?.Invoke(key, root);
                var type = declaration(key);
                // LIFO order preserves the first field and case as the first use of a shared dependency.
                for (var i = type.Cases.Length - 1; i >= 0; i--)
                    PushFields(type.Cases[i].Fields);
                PushFields(type.Fields);
            }
        }

        void PushFields(EquatableArray<FieldModel> fields)
        {
            for (var i = fields.Length - 1; i >= 0; i--)
                pending.Push(fields[i].Type);
        }
    }

    /// <summary>
    /// The strongly connected component of each record, union and enum, by name, in the graph in which a type holds the
    /// types its fields and its cases' fields name. A field's type reaches the type that holds it exactly when both
    /// are in one component, so a reader of the holder can be entered again while it reads that field. One pass over
    /// the graph, without recursion, so its cost and stack are linear in the contract's size.
    /// </summary>
    internal static Dictionary<string, int> Components(IEnumerable<NamedTypeModel> types)
    {
        var byName = new Dictionary<string, NamedTypeModel>(StringComparer.Ordinal);
        foreach (var type in types)
            byName[type.Name] = type;
        return Components(byName.Values, name => byName.TryGetValue(name, out var type) ? type : null);
    }

    // The components ContractChecks.Components finds, over the types numbered in the order the walk first reaches them,
    // each numbered by its type that was reached first. A type is looked up by its name only when the walk first
    // reaches that name; a name the declaration does not know is not a type of the graph.
    internal static Dictionary<string, int> Components(IEnumerable<NamedTypeModel> roots, Func<string, NamedTypeModel?> declaration)
    {
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        var reached = new List<NamedTypeModel>();
        var components = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var component in ContractChecks.Components(Roots(), Next, CancellationToken.None))
        {
            // The type the walk entered first is the last of its component to leave the walk's stack.
            var number = component[component.Count - 1];
            foreach (var member in component)
                components[reached[member].Name] = number;
        }

        return components;

        int Number(NamedTypeModel type)
        {
            numbers.Add(type.Name, reached.Count);
            reached.Add(type);
            return reached.Count - 1;
        }

        IEnumerable<int> Roots()
        {
            foreach (var root in roots)
                yield return numbers.TryGetValue(root.Name, out var number) ? number : Number(root);
        }

        // The types a type's fields and its cases' fields name, each looked up the first time it is reached.
        IEnumerable<int> Next(int type)
        {
            var holder = reached[type];
            foreach (var field in holder.Fields)
            {
                if (Reach(field) is { } number)
                    yield return number;
            }

            foreach (var @case in holder.Cases)
            {
                foreach (var field in @case.Fields)
                {
                    if (Reach(field) is { } number)
                        yield return number;
                }
            }
        }

        int? Reach(FieldModel field) =>
            NamedItem(field.Type) is not { } name ? null
            : numbers.TryGetValue(name, out var number) ? number
            : declaration(name) is { } held ? Number(held)
            : null;
    }

    internal static string? NamedItem(ValueTypeModel value)
    {
        while (value.Kind == ValueKind.List)
            value = value.Item!;
        return value.Name;
    }
}

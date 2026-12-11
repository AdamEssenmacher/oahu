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

    // Tarjan's algorithm, with an explicit stack of the types being entered and the names each still has to visit.
    // A name the declaration does not know is not a type of the graph.
    internal static Dictionary<string, int> Components(IEnumerable<NamedTypeModel> roots, Func<string, NamedTypeModel?> declaration)
    {
        var components = new Dictionary<string, int>(StringComparer.Ordinal);
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        var low = new Dictionary<string, int>(StringComparer.Ordinal);
        var open = new Stack<string>();
        var entering = new Stack<(string Name, IEnumerator<string> Held)>();
        foreach (var root in roots)
        {
            if (order.ContainsKey(root.Name))
                continue;

            Enter(root);
            while (entering.Count > 0)
            {
                var (name, held) = entering.Peek();
                if (held.MoveNext())
                {
                    var next = held.Current;
                    if (!order.TryGetValue(next, out var nextOrder))
                    {
                        if (declaration(next) is { } type)
                            Enter(type);
                    }
                    else if (!components.ContainsKey(next))
                    {
                        low[name] = Math.Min(low[name], nextOrder);
                    }

                    continue;
                }

                entering.Pop();
                if (entering.Count > 0)
                {
                    var holder = entering.Peek().Name;
                    low[holder] = Math.Min(low[holder], low[name]);
                }

                if (low[name] != order[name])
                    continue;

                // The type is the first entered of its component, and the types entered after it are the rest.
                var component = order[name];
                string member;
                do
                {
                    member = open.Pop();
                    components[member] = component;
                }
                while (member != name);
            }
        }

        return components;

        void Enter(NamedTypeModel type)
        {
            var index = order.Count;
            order[type.Name] = index;
            low[type.Name] = index;
            open.Push(type.Name);
            entering.Push((type.Name, Held(type).GetEnumerator()));
        }

        static IEnumerable<string> Held(NamedTypeModel type)
        {
            foreach (var field in type.Fields)
            {
                if (NamedItem(field.Type) is { } name)
                    yield return name;
            }

            foreach (var @case in type.Cases)
            {
                foreach (var field in @case.Fields)
                {
                    if (NamedItem(field.Type) is { } name)
                        yield return name;
                }
            }
        }
    }

    internal static string? NamedItem(ValueTypeModel value)
    {
        while (value.Kind == ValueKind.List)
            value = value.Item!;
        return value.Name;
    }
}

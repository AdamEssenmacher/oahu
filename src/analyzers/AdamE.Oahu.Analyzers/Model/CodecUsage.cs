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

    internal static string? NamedItem(ValueTypeModel value)
    {
        while (value.Kind == ValueKind.List)
            value = value.Item!;
        return value.Name;
    }
}

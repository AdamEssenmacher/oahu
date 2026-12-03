namespace AdamE.Oahu;

internal delegate T DerivedComputation<T>(ref DerivedEvaluation evaluation);

// Covariant like IOahuState<T>, so a widened input still participates in the same evaluation.
internal interface IOahuDerivedState<out T> : IDerivedStateNode
{
    T Evaluate(ref DerivedEvaluation evaluation);
}

internal interface IDerivedStateNode
{
    ReadOnlySpan<IDerivedStateNode> Inputs { get; }

    bool HasSharedInputs { get; }

    DerivedLeafRange LeafRange { get; }
}

// If two branches share any derived node, they also share a derived leaf below it.
internal readonly record struct DerivedLeafRange(long First, long Last)
{
    private static long _lastId;

    internal static DerivedLeafRange ForInputs(ReadOnlySpan<IDerivedStateNode> inputs)
    {
        if (inputs.IsEmpty)
        {
            var id = Interlocked.Increment(ref _lastId);
            return new(id, id);
        }

        var range = inputs[0].LeafRange;
        foreach (var input in inputs[1..])
        {
            var other = input.LeafRange;
            range = new(Math.Min(range.First, other.First), Math.Max(range.Last, other.Last));
        }

        return range;
    }

    internal bool Overlaps(DerivedLeafRange other) => First <= other.Last && other.First <= Last;
}

/// <summary>Reuses derived input values for one read, replay, or delivery.</summary>
internal struct DerivedEvaluation(bool reuseInputs)
{
    private Dictionary<IDerivedStateNode, object?>? _values;

    internal static bool HasSharedInputs(IDerivedStateNode[] inputs)
    {
        foreach (var input in inputs)
        {
            if (input.HasSharedInputs)
                return true;
        }

        // Disjoint leaf ranges rule out sharing. Overlapping ranges may contain different leaves.
        for (var right = 1; right < inputs.Length; right++)
        {
            for (var left = 0; left < right; left++)
            {
                if (inputs[left].LeafRange.Overlaps(inputs[right].LeafRange))
                    return HasRepeatedInput(inputs);
            }
        }

        return false;
    }

    private static bool HasRepeatedInput(IDerivedStateNode[] inputs)
    {
        var seen = new HashSet<IDerivedStateNode>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<IDerivedStateNode>(inputs);
        while (pending.TryPop(out var node))
        {
            if (!seen.Add(node))
                return true;

            foreach (var input in node.Inputs)
                pending.Push(input);
        }

        return false;
    }

    internal T Read<T>(IOahuState<T> input)
    {
        if (input is not IOahuDerivedState<T> derived)
            return input.Current;

        if (!reuseInputs)
            return derived.Evaluate(ref this);
        var values = _values ??= new(ReferenceEqualityComparer.Instance);
        if (values.TryGetValue(derived, out var cached))
            return (T)cached!;

        var value = derived.Evaluate(ref this);
        values.Add(derived, value);
        return value;
    }
}

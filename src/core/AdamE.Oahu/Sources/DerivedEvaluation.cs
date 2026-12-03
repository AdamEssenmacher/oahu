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
}

/// <summary>Reuses derived input values for one read, replay, or delivery.</summary>
internal struct DerivedEvaluation(bool reuseInputs)
{
    private Dictionary<IDerivedStateNode, object?>? _values;

    internal static bool HasSharedInputs(IDerivedStateNode[] inputs)
    {
        // A chain inherits the answer from its only derived input.
        if (inputs.Length < 2)
            return inputs.Length == 1 && inputs[0].HasSharedInputs;

        var seen = new HashSet<IDerivedStateNode>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<IDerivedStateNode>(inputs);
        while (pending.TryPop(out var node))
        {
            if (node.HasSharedInputs || !seen.Add(node))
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

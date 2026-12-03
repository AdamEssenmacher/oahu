namespace AdamE.Oahu;

internal delegate T DerivedComputation<T>(ref DerivedEvaluation evaluation);

// Covariant like IOahuState<T>, so a widened input still participates in the same evaluation.
internal interface IOahuDerivedState<out T>
{
    T Evaluate(ref DerivedEvaluation evaluation);
}

/// <summary>Reuses derived input values for one read, replay, or delivery.</summary>
internal struct DerivedEvaluation
{
    private Dictionary<object, object?>? _values;

    internal T Read<T>(IOahuState<T> input)
    {
        if (input is not IOahuDerivedState<T> derived)
            return input.Current;

        // Evaluations whose inputs are all ordinary states need no dictionary.
        var values = _values ??= new(ReferenceEqualityComparer.Instance);
        if (values.TryGetValue(derived, out var cached))
            return (T)cached!;

        var value = derived.Evaluate(ref this);
        values.Add(derived, value);
        return value;
    }
}

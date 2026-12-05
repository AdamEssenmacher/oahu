namespace AdamE.Oahu.Analyzers.Generation;

/// <summary>
/// The one place that says what generated code does with a value it cannot write: a null where the type has no
/// <c>?</c>, and later an enum value that is none of its members and a union value that is none of its cases.
/// </summary>
/// <remarks>
/// <b>Undecided.</b> What generated code does here is an open decision, so this writes neither answer: generated code
/// makes no check of its own, and a null string reaches the writer, which refuses it as it does for any codec. Every
/// place the emitter reads a value that could be null goes through here and says where the value is, so the decision,
/// once made, is made in this file alone.
/// </remarks>
internal static class Refusals
{
    /// <summary>The expression for a value that must not be null, read at a position generated code can name.</summary>
    /// <param name="value">The expression that reads the value.</param>
    /// <param name="position">Where the value is, such as <c>Stream FileName's value</c>.</param>
    public static string NotNull(string value, string position)
    {
        _ = position;
        return value;
    }
}

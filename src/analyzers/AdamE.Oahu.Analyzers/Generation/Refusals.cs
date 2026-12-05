using System.Collections.Generic;

namespace AdamE.Oahu.Analyzers.Generation;

/// <summary>
/// The one place that says what generated code does with a value it cannot write: a null where the type has no
/// <c>?</c>, an enum value that is none of its enum's members, and a union value that is none of its union's cases.
/// </summary>
/// <remarks>
/// <b>Undecided.</b> What generated code does here is an open decision, so this writes no answer of its own. Generated
/// code makes no check: a null string reaches the writer, which refuses it as it does for any codec; a null record is
/// read as if it were there; and an enum value or a union value with no index is given the writer an index it refuses.
/// Every place the emitter reads a value that could be null, and both switches that can meet a value with no index, go
/// through here and say where the value is, so the decision, once made, is made in this file alone.
/// </remarks>
internal static class Refusals
{
    /// <summary>The expression for a value that must not be null, read at a position generated code can name.</summary>
    /// <param name="value">The expression that reads the value.</param>
    /// <param name="position">Where the value is, such as <c>Stream FileName's value</c>.</param>
    public static string NotNull(string value, Position position)
    {
        _ = position;
        return value;
    }

    /// <summary>
    /// The statements of the <c>default</c> arm of the switch that gives an enum's value its index, in a method that
    /// declares <c>int index</c> before the switch and writes it after.
    /// </summary>
    /// <param name="enumName">The enum's name.</param>
    /// <param name="value">The expression that reads the value.</param>
    public static IEnumerable<string> UndeclaredEnumValue(string enumName, string value)
    {
        _ = enumName;
        _ = value;
        return ["index = -1;", "break;"];
    }

    /// <summary>
    /// The statements of the <c>default</c> arm of the switch that writes a union's value by its case. A null reaches
    /// this arm too, when nothing refused it where it was read.
    /// </summary>
    /// <param name="unionName">The union's name.</param>
    /// <param name="value">The expression that reads the value.</param>
    /// <param name="writer">The name of the writer in scope.</param>
    /// <param name="cases">How many cases the union has.</param>
    public static IEnumerable<string> NotACase(string unionName, string value, string writer, int cases)
    {
        _ = unionName;
        _ = value;
        return [$"{writer}.WriteIndex(-1, {cases});", "break;"];
    }
}

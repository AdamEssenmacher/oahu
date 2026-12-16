namespace AdamE.Oahu.Wire;

/// <summary>Constants of Oahu's wire format, the same in every implementation of it.</summary>
public static class OahuFormat
{
    /// <summary>The largest nesting depth of a value: 64.</summary>
    /// <remarks>
    /// <para>
    /// A value's depth is the number of record and union values that enclose it, counting itself if it is one. A
    /// message whose value is a record is at depth 1, and a record in one of its fields, directly or inside a list or a
    /// nullable value, is at depth 2. Lists, nullable values, enums, strings and primitive values do not add depth.
    /// </para>
    /// <para>
    /// Records and unions count because they are the only kinds of value that can contain a value of their own type.
    /// Every record and union value counts, including a value of a record type that never contains itself.
    /// </para>
    /// <para>
    /// A union value and its selected case count as one level. The case's fields are at the union's depth.
    /// A field carrying a union case is declared with the union type and uses the union's encoding.
    /// </para>
    /// <para>
    /// A value at a depth greater than this is not valid in the format. <see cref="OahuWriter.EnterNested"/> refuses to
    /// write it, and <see cref="OahuReader.EnterNested"/> rejects it as malformed.
    /// </para>
    /// </remarks>
    public const int MaxNestingDepth = 64;

    // The number of bytes of a color: red, green, blue and alpha, one byte each.
    internal const int ColorSize = 4;

    // The DateOnly.DayNumber of 1970-01-01, the day a day's value counts from: the days from 0001-01-01.
    internal const int UnixEpochDayNumber = 719_162;

    // The tags of a keyed list's operations in a batch, each written as a variable-length integer.
    internal const byte InsertTag = 0;
    internal const byte RemoveTag = 1;
    internal const byte MoveTag = 2;
    internal const byte ReplaceTag = 3;
    internal const byte ClearTag = 4;
}

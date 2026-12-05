using System.Globalization;
using System.Runtime.CompilerServices;

namespace AdamE.Oahu;

/// <summary>
/// The checks of an argument that is a number. Each throws what the check of the same name on
/// <see cref="ArgumentOutOfRangeException"/> throws, with the same text, and writes the number with the invariant
/// culture.
/// </summary>
/// <remarks>
/// The runtime's checks write the number into the message as they throw, with the culture of the thread, and a
/// negative number is written with that culture's sign. A culture is the app's: reading it is code of the app, which
/// can throw or block, and Oahu's text would not be the same everywhere. So Oahu checks a number with these.
/// </remarks>
internal static class ArgumentRange
{
    private static CultureInfo Invariant => CultureInfo.InvariantCulture;

    /// <summary>Throws if <paramref name="value"/> is negative.</summary>
    public static void ThrowIfNegative(int value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if (value < 0)
            throw OutOfRange(paramName, value, "must be a non-negative value.");
    }

    /// <summary>Throws if <paramref name="value"/> is negative or zero.</summary>
    public static void ThrowIfNegativeOrZero(
        int value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if (value <= 0)
            throw OutOfRange(paramName, value, "must be a non-negative and non-zero value.");
    }

    /// <summary>Throws if <paramref name="value"/> is less than <paramref name="other"/>.</summary>
    public static void ThrowIfLessThan(
        int value, int other, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if (value < other)
            throw OutOfRange(paramName, value, string.Create(Invariant, $"must be greater than or equal to '{other}'."));
    }

    /// <summary>Throws if <paramref name="value"/> is greater than or equal to <paramref name="other"/>.</summary>
    public static void ThrowIfGreaterThanOrEqual(
        int value, int other, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if (value >= other)
            throw OutOfRange(paramName, value, string.Create(Invariant, $"must be less than '{other}'."));
    }

    // The value is kept as the runtime's checks keep it. The exception writes it into its message only when the
    // message is read, with the culture of whoever reads it.
    private static ArgumentOutOfRangeException OutOfRange(string? paramName, int value, string mustBe) =>
        new(paramName, value, string.Create(Invariant, $"{paramName} ('{value}') {mustBe}"));
}

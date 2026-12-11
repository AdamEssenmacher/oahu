using System.Globalization;

namespace AdamE.Oahu.Testing.Tests;

/// <summary>A culture whose formats throw when read, as the test's culture can.</summary>
internal sealed class UnreadableCulture() : CultureInfo(string.Empty)
{
    public override NumberFormatInfo NumberFormat
    {
        get => throw new InvalidOperationException("The culture's number format was read.");
        set => throw new InvalidOperationException("The culture's number format was set.");
    }

    public override DateTimeFormatInfo DateTimeFormat
    {
        get => throw new InvalidOperationException("The culture's date format was read.");
        set => throw new InvalidOperationException("The culture's date format was set.");
    }

    public override object? GetFormat(Type? formatType) =>
        throw new InvalidOperationException("The culture's format was read.");
}

/// <summary>
/// A UI culture whose name throws once it is in use, as the test's UI culture can. The runtime reads the UI culture's
/// name when it looks up the text of one of its own messages.
/// </summary>
internal sealed class UnreadableUICulture(Func<Exception>? reading = null) : CultureInfo(string.Empty)
{
    // The runtime reads Name while installing the culture. Only throw once it is in use, a new exception at each read.
    public override string Name => ReferenceEquals(CurrentUICulture, this)
        ? throw reading?.Invoke() ?? new FormatException("The UI culture's name was read.")
        : base.Name;
}

using System.Globalization;

namespace AdamE.Oahu.Tests.Hosting;

/// <summary>
/// A culture of the app's whose number format cannot be read. A number the native side sends can be negative, and
/// .NET formats a negative number with the current culture's sign: reading the culture is the app's code, which can
/// throw, as here, or block.
/// </summary>
internal sealed class UnreadableCulture() : CultureInfo(string.Empty)
{
    public override NumberFormatInfo NumberFormat
    {
        get => throw new InvalidOperationException("The culture's number format was read.");
        set => throw new InvalidOperationException("The culture's number format was set.");
    }

    /// <summary>
    /// Runs the action with a culture that cannot be read as the thread's culture and UI culture, and returns what
    /// it threw, or null.
    /// </summary>
    public static Exception? Run(Action action)
    {
        var culture = CurrentCulture;
        var uiCulture = CurrentUICulture;
        CurrentCulture = new UnreadableCulture();
        CurrentUICulture = new UnreadableCulture();
        try
        {
            action();
            return null;
        }
        catch (Exception thrown)
        {
            return thrown;
        }
        finally
        {
            CurrentCulture = culture;
            CurrentUICulture = uiCulture;
        }
    }

    public override object? GetFormat(Type? formatType) =>
        throw new InvalidOperationException("The culture's format was read.");
}

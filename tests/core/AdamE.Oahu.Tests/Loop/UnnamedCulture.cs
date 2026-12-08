using System.Globalization;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

/// <summary>
/// A UI culture of the app's whose name cannot be read. The runtime reads the UI culture's name as it makes the text of
/// a stack trace, so the text of a fault's trace cannot be made under it.
/// </summary>
internal sealed class UnnamedCulture(Func<Exception>? throws = null) : CultureInfo(string.Empty)
{
    private bool _unreadable;

    public override string Name =>
        _unreadable
            ? throw throws?.Invoke() ?? new InvalidOperationException("The culture's name was read.")
            : base.Name;

    /// <summary>
    /// Runs <paramref name="action"/> with the thread's UI culture one whose name cannot be read, and returns what it
    /// threw, or null. Reading the name throws what <paramref name="throws"/> makes, or an
    /// <see cref="InvalidOperationException"/>.
    /// </summary>
    public static Exception? Run(Action action, Func<Exception>? throws = null)
    {
        var before = CurrentUICulture;
        var unnamed = new UnnamedCulture(throws);

        // Making it the thread's culture reads the name, so it cannot be unreadable yet.
        CurrentUICulture = unnamed;
        try
        {
            unnamed._unreadable = true;
            return Record.Exception(action);
        }
        finally
        {
            unnamed._unreadable = false;
            CurrentUICulture = before;
        }
    }
}

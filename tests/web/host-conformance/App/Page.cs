using System.Runtime.InteropServices.JavaScript;

namespace AdamE.Oahu.Web.Conformance;

/// <summary>The functions the page gives the app's own C#, as <c>globalThis.conformance</c>.</summary>
internal static partial class Page
{
    [JSImport("globalThis.conformance.query")]
    internal static partial string Query();

    [JSImport("globalThis.conformance.note")]
    internal static partial void Note(string text);

    [JSImport("globalThis.conformance.turn")]
    internal static partial Task<string> Turn(
        [JSMarshalAs<JSType.Function>] Action change,
        [JSMarshalAs<JSType.Function<JSType.Number>>] Func<int> heard);
}

/// <summary>What Program.cs saw as it initialized Oahu.</summary>
internal static class Startup
{
    internal static Exception? Failure { get; set; }

    /// <summary>How many screens the host listed as open before the call.</summary>
    internal static int? OpenScreensBefore { get; set; }

    internal static SynchronizationContext? ContextBefore { get; set; }

    internal static SynchronizationContext? ContextAfter { get; set; }
}

internal sealed class Observer<T>(Action<T> onNext) : IObserver<T>
{
    public void OnCompleted()
    {
    }

    public void OnError(Exception error) => throw new InvalidOperationException("Unexpected error.", error);

    public void OnNext(T value) => onNext(value);
}

/// <summary>The fault pages' C#: an OnFault that tells the page, and the two ways the page raises a fault.</summary>
internal static class Faults
{
    private static readonly StateSource<int> s_source = new(0);
    private static IDisposable? s_subscription;

    internal static void Record(Exception fault)
    {
        Console.Out.WriteLine("OnFault ran");
        Page.Note("OnFault had " + fault.GetType().FullName);
    }

    /// <summary>
    /// An observer that throws is a fault: in a delivery turn, a later task of the browser, or, inside a call from the
    /// page, in the delivery that call ends with.
    /// </summary>
    internal static void RaiseInTurn()
    {
        s_subscription ??= s_source.Subscribe(new Observer<int>(static value =>
        {
            if (value != 0)
                throw new TimeZoneNotFoundException();
        }));
        s_source.Set(1);
    }
}

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AdamE.Oahu;
using AdamE.Oahu.Hosting;
using ReferenceApp;

internal static partial class Program
{
    private static int Main(string[] args) => args switch
    {
        [] => OahuScreens.Run(() => OahuScreens.Open<ICounterViewModel>(new Counter())),
        ["--check"] => CheckWindows(),
        ["--failed-open"] => CheckFailedOpen(),
        ["--exit"] => CheckExit(),
        ["--mismatch"] => CheckMismatch(),
        _ => 2,
    };

    [LibraryImport("oahu-gtk", EntryPoint = "oahu_counter_check")]
    private static partial void DriveWindows();

    [LibraryImport("oahu-gtk", EntryPoint = "oahu_counter_use_stale")]
    private static partial void UseStaleProvider();

    [LibraryImport("oahu-gtk", EntryPoint = "oahu_counter_fail_open")]
    private static partial void FailNextOpen();

    [LibraryImport("oahu-gtk", EntryPoint = "oahu_counter_creations")]
    private static partial int Creations();

    [LibraryImport("oahu-gtk", EntryPoint = "oahu_counter_detachments")]
    private static partial int Detachments();

    [LibraryImport("oahu-gtk", EntryPoint = "oahu_counter_succeeded")]
    private static partial int Succeeded();

    private static int CheckFailedOpen()
    {
        var model = new Counter();
        var trace = new List<OahuTraceEvent>();
        int result = OahuScreens.Run(() =>
        {
            FailNextOpen();
            try
            {
                OahuScreens.Open<ICounterViewModel>(model);
                throw new Exception("The failed screen opened.");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("Could not open the GTK window", StringComparison.Ordinal))
            {
                Require(OahuScreens.OpenScreens.Count == 0 && model.Count.Current == 42 && Detachments() == 1);
            }
            var retry = OahuScreens.Open<ICounterViewModel>(model);
            model.Reset();
            retry.Dispose();
            retry.Dispose();
            Require(OahuScreens.OpenScreens.Count == 0 && Detachments() == 2);
            OahuScreens.Exit();
        }, new OahuHostOptions { OnTrace = trace.Add });
        Require(result == 0 && trace.Count(e => e.Kind == OahuTraceKind.ScreenOpenFailed) == 1 &&
            trace.Count(e => e.Kind == OahuTraceKind.ScreenClosed) == 1);
        Console.WriteLine("PASS GTK failed open, retry and repeated close");
        return 0;
    }

    private static int CheckWindows()
    {
        var trace = new List<OahuTraceEvent>();
        var model = new Counter();
        var result = OahuScreens.Run(() =>
        {
            OahuScreens.Open<ICounterViewModel>(model);
            OahuScreens.Open<ICounterViewModel>(model);
            Require(OahuScreens.OpenScreens.Count == 2);
            DriveWindows();
        }, new OahuHostOptions { OnTrace = trace.Add, OnFailure = failure => throw failure.Exception });
        Require(result == 0 && Succeeded() != 0 && model.Count.Current == 42 && Detachments() == 2);
        var windows = trace.GroupBy(e => e.ScreenId).ToArray();
        Require(windows.Length == 2);
        foreach (var window in windows)
            Require(window.Select(e => e.Kind).SequenceEqual([OahuTraceKind.ScreenOpening,
                OahuTraceKind.ScreenOpened, OahuTraceKind.ScreenCloseRequested, OahuTraceKind.ScreenClosed]));
        Console.WriteLine("PASS GTK counter, two windows and teardown");
        return 0;
    }

    private static int CheckExit()
    {
        var trace = new List<OahuTraceEvent>();
        int result = OahuScreens.Run(() =>
        {
            OahuScreens.Open<ICounterViewModel>(new Counter());
            Require(OahuScreens.OpenScreens.Count == 1);
            OahuScreens.Exit(23);
        }, new OahuHostOptions { OnTrace = trace.Add });
        Require(result == 23 && Detachments() == 1);
        Require(trace.Select(e => e.Kind).SequenceEqual([OahuTraceKind.ScreenOpening,
            OahuTraceKind.ScreenOpened, OahuTraceKind.ScreenCloseRequested, OahuTraceKind.ScreenClosed]));
        Console.WriteLine("PASS GTK exit with a window still open");
        return 0;
    }

    private static int CheckMismatch()
    {
        var trace = new List<OahuTraceEvent>();
        int result = OahuScreens.Run(() =>
        {
            UseStaleProvider();
            try
            {
                OahuScreens.Open<ICounterViewModel>(new Counter());
                throw new Exception("A stale provider opened.");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("screen provider hash", StringComparison.Ordinal))
            {
                Require(OahuScreens.OpenScreens.Count == 0 && Creations() == 0);
                OahuScreens.Exit();
            }
        }, new OahuHostOptions { OnTrace = trace.Add });
        Require(result == 0 && trace.Select(e => e.Kind).SequenceEqual([OahuTraceKind.ScreenOpening, OahuTraceKind.ScreenOpenFailed]));
        Console.WriteLine("PASS GTK stale provider rejected before creation");
        return 0;
    }

    private static void Require(bool condition, [CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (!condition)
            throw new InvalidOperationException($"GTK counter check failed for {expression}.");
    }
}

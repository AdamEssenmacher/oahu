using System.Runtime.InteropServices;
using AdamE.Oahu;
using AdamE.Oahu.Hosting;
using ReferenceApp;

internal static partial class Program
{
    private static int Main(string[] args) => args switch
    {
        [] => OahuScreens.Run(() => OahuScreens.Open<ICounterViewModel>(new Counter())),
        ["--loop"] => CheckLoop(),
        ["--fault"] => CheckFault(afterShutdown: false),
        ["--late-fault"] => CheckFault(afterShutdown: true),
        ["--check"] => CheckWindows(),
        ["--failed-open"] => CheckFailedOpen(),
        ["--mismatch"] => CheckMismatch(),
        _ => 2,
    };

    [LibraryImport("oahu-qt", EntryPoint = "counter_check")]
    private static partial void DriveWindows();

    [LibraryImport("oahu-qt", EntryPoint = "counter_stale")]
    private static partial void UseStaleProvider();

    [LibraryImport("oahu-qt", EntryPoint = "counter_fail_next")]
    private static partial void FailNextOpen();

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
            catch (InvalidOperationException error) when (error.Message.Contains("Could not open the Qt window", StringComparison.Ordinal))
            {
                Require(OahuScreens.OpenScreens.Count == 0 && model.Count.Current == 42);
            }
            var retry = OahuScreens.Open<ICounterViewModel>(model);
            model.Reset();
            retry.Dispose();
            retry.Dispose();
            Require(OahuScreens.OpenScreens.Count == 0);
            OahuScreens.Exit();
        }, new OahuHostOptions { OnTrace = trace.Add });
        Require(result == 0 && trace.Count(e => e.Kind == OahuTraceKind.ScreenOpenFailed) == 1 &&
            trace.Count(e => e.Kind == OahuTraceKind.ScreenClosed) == 1);
        Console.WriteLine("PASS Qt failed open, retry and repeated close");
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
        Require(result == 0 && model.Count.Current == 42);
        var windows = trace.GroupBy(e => e.ScreenId).ToArray();
        Require(windows.Length == 2);
        foreach (var window in windows)
            Require(window.Select(e => e.Kind).SequenceEqual([OahuTraceKind.ScreenOpening,
                OahuTraceKind.ScreenOpened, OahuTraceKind.ScreenCloseRequested, OahuTraceKind.ScreenClosed]));
        Console.WriteLine("PASS Qt counter, two windows and teardown");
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
                Require(OahuScreens.OpenScreens.Count == 0);
                OahuScreens.Exit();
            }
        }, new OahuHostOptions { OnTrace = trace.Add });
        Require(result == 0 && trace.Select(e => e.Kind).SequenceEqual([OahuTraceKind.ScreenOpening, OahuTraceKind.ScreenOpenFailed]));
        Console.WriteLine("PASS Qt stale provider rejected before creation");
        return 0;
    }

    private static int CheckLoop()
    {
        var previous = SynchronizationContext.Current;
        var thread = Environment.CurrentManagedThreadId;
        var order = new List<int>();
        var state = new StateSource<int>(0);
        IDisposable? subscription = null;
        IOahuDispatcher? dispatcher = null;

        int result = OahuScreens.Run(() =>
        {
            dispatcher = (IOahuDispatcher)SynchronizationContext.Current!;
            Require(dispatcher.IsOnThread);
            subscription = state.Subscribe(new Observer(order));
            state.Set(1);
            Require(state.Current == 1 && order.SequenceEqual([0]));
            Require(dispatcher.TryPost(() => order.Add(2)));
            Task.Run(() =>
            {
                Require(!dispatcher.IsOnThread);
                Require(dispatcher.TryPost(() => order.Add(3)));
            }).GetAwaiter().GetResult();
            Require(order.SequenceEqual([0]));
            Require(dispatcher.TryPost(async () =>
            {
                await Task.Delay(10);
                Require(Environment.CurrentManagedThreadId == thread && order.SequenceEqual([0, 1, 2, 3]));
                subscription.Dispose();
                OahuScreens.Exit(17);
                Require(dispatcher.TryPost(() => order.Add(4)));
            }));
        });
        Require(result == 17 && ReferenceEquals(SynchronizationContext.Current, previous));
        Require(!dispatcher!.TryPost(() => throw new Exception("Post accepted after shutdown.")));
        Console.WriteLine("PASS Qt dispatcher, delivery, await and shutdown");
        return 0;
    }

    private static int CheckFault(bool afterShutdown)
    {
        var state = new StateSource<int>(0);
        var thread = Environment.CurrentManagedThreadId;
        var cause = new InvalidOperationException("deliberate failure");
        OahuScreens.Run(() =>
        {
            state.Set(1);
            if (afterShutdown)
                OahuScreens.Exit();
            else
                _ = Task.Run(() => state.ReportFault(cause));
        }, new OahuHostOptions
        {
            OnFault = error =>
            {
                if (ReferenceEquals(error, cause) && Environment.CurrentManagedThreadId != thread)
                    Console.Error.WriteLine("EXPECTED Qt worker fault");
            }
        });
        if (afterShutdown)
            Task.Run(() => state.ReportFault(cause)).GetAwaiter().GetResult();
        return 1;
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Qt conformance check failed.");
    }

    private sealed class Observer(List<int> values) : IObserver<int>
    {
        public void OnNext(int value) => values.Add(value);
        public void OnError(Exception error) => throw error;
        public void OnCompleted() => throw new InvalidOperationException();
    }
}

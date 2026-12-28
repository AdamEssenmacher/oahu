using AdamE.Oahu;
using Microsoft.UI.Dispatching;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var timeout = new Timer(_ => Environment.FailFast("WinUI dispatcher probe timed out."),
            null, TimeSpan.FromSeconds(30), Timeout.InfiniteTimeSpan);
        var controller = DispatcherQueueController.CreateOnCurrentThread();
        var queue = controller.DispatcherQueue;
        RejectInitialization(OahuScreens.Initialize);
        SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));

        OahuScreens.Initialize(new OahuHostOptions());
        OahuScreens.Initialize();
        RejectInitialization(() => OahuScreens.Initialize(new OahuHostOptions()));

        var state = new StateSource<int>(41);
        var values = new List<int>();
        using var subscription = state.Subscribe(new Observer(values.Add));
        var check = CheckAsync(queue, state, values);
        queue.RunEventLoop();
        check.GetAwaiter().GetResult();
        controller.ShutdownQueue();

        // A final change attempts a post to the closed queue. Refusal must not run a callback or fault the loop.
        Check(!queue.TryEnqueue(() => { }), "The dispatcher still accepted work after shutdown.");
        state.Set(44);
        Check(values is [41, 42, 43], "Delivery continued after shutdown.");
        Console.WriteLine("PASS WinUI initialization, deferred delivery, UI thread after await, grouped refresh, events, disposal and shutdown");
    }

    private static async Task CheckAsync(DispatcherQueue queue, StateSource<int> state, List<int> values)
    {
        try
        {
            var uiThread = Environment.CurrentManagedThreadId;
            state.Set(42);
            Check(state.Current == 42 && values is [41], "The change was not deferred.");
            await Task.Yield();
            Check(values is [41, 42], "The change was not delivered on the next turn.");

            await Task.Run(() => RejectInitialization(OahuScreens.Initialize));
            Check(uiThread == Environment.CurrentManagedThreadId, "The continuation left the UI thread.");
            state.Set(43);
            await Task.Yield();
            Check(values is [41, 42, 43], "The change after await was not delivered.");
            await CheckObservations();
        }
        finally
        {
            queue.EnqueueEventLoopExit();
        }
    }

    private static async Task CheckObservations()
    {
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, n => n * 2);
        var saved = new EventSource<int>();
        var events = new List<int>();
        var snapshots = new List<(int, int)>();
        using var view = OahuObservations.Attach(() => snapshots.Add((count.Current, doubled.Current)), group =>
        {
            group.Observe(count);
            group.Observe(doubled);
            group.Observe(saved, value =>
            {
                events.Add(value);
                if (value == 0) group.Dispose();
            });
        });
        Check(snapshots is [(1, 2)], "Expected one synchronous initial refresh.");
        count.Set(2);
        saved.Publish(2);
        saved.Publish(2);
        Check(snapshots.Count == 1 && events.Count == 0, "An observation ran inline.");
        await Task.Yield();
        Check(snapshots is [(1, 2), (2, 4)] && events is [2, 2], "Expected one refresh and two equal events.");

        count.Set(3);
        saved.Publish(0);
        saved.Publish(3);
        await Task.Yield();
        Check(snapshots.Count == 2 && events is [2, 2, 0], "Disposed observations received deferred work.");
    }

    private static void RejectInitialization(Action initialize)
    {
        try
        {
            initialize();
        }
        catch (InvalidOperationException)
        {
            return;
        }
        throw new InvalidOperationException("Initialize accepted an invalid call.");
    }

    private static void Check(bool holds, string message)
    {
        if (!holds)
            throw new InvalidOperationException(message);
    }

    private sealed class Observer(Action<int> receive) : IObserver<int>
    {
        public void OnNext(int value) => receive(value);
        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
    }
}

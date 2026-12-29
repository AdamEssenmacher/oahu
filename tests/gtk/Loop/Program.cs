using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AdamE.Oahu;
using AdamE.Oahu.Hosting;

internal static partial class Program
{
    private static int Main(string[] args) => args switch
    {
        ["--loop"] => CheckLoop(),
        ["--workers"] => CheckWorkers(),
        ["--exit-race"] => CheckExitRace(),
        ["--startup"] => CheckStartupFailure(),
        ["--fault"] or ["--late-fault"] or ["--callback-fault"] => CheckFault(args[0]),
        _ => 2
    };

    private static int CheckLoop()
    {
        var thread = Environment.CurrentManagedThreadId;
        var previous = new SynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(previous);
        Expect<InvalidOperationException>(() => OahuScreens.Exit());
        Task.Run(() => Expect<InvalidOperationException>(() => OahuScreens.Run(() => { })))
            .GetAwaiter().GetResult();

        var order = new List<int>();
        var state = new StateSource<int>(0);
        var failure = new OahuFailure(new Exception(), "Counter", "increment");
        OahuFailure? reported = null;
        IOahuDispatcher? dispatcher = null;
        var exit = OahuScreens.Run(() =>
        {
            var context = SynchronizationContext.Current!;
            dispatcher = (IOahuDispatcher)context;
            Require(dispatcher.IsOnThread && ReferenceEquals(context.CreateCopy(), context));
            Expect<InvalidOperationException>(() => OahuScreens.Run(() => { }));
            ((IOahuFailureSink)context).ReportFailure(failure);
            Require(ReferenceEquals(reported, failure));

            var subscription = state.Subscribe(new Observer(order));
            state.Set(1);
            Require(state.Current == 1 && order.SequenceEqual([0]));
            Require(dispatcher.TryPost(() => order.Add(2)));
            Task.Run(() =>
            {
                Require(!dispatcher.IsOnThread);
                Expect<NotSupportedException>(() => context.Send(_ => { }, null));
                Expect<InvalidOperationException>(() => OahuScreens.Exit());
                Require(dispatcher.TryPost(() => order.Add(3)));
            }).GetAwaiter().GetResult();
            Require(order.SequenceEqual([0]));

            Require(dispatcher.TryPost(async () =>
            {
                Require(order.SequenceEqual([0, 1, 2, 3]) && MainDepth() > 0);
                // A higher-priority GLib source must get a turn before the nested post.
                AddMarker();
                Require(dispatcher.TryPost(() =>
                {
                    Require(s_marker);
                    order.Add(4);
                }));
                Require(order.Count == 4);
                await Task.Yield();
                Require(order.SequenceEqual([0, 1, 2, 3, 4]));
                await Task.Delay(10);
                Require(Environment.CurrentManagedThreadId == thread && MainDepth() > 0);
                Require(ReferenceEquals(context, SynchronizationContext.Current));
                subscription.Dispose();
                OahuScreens.Exit(17);
                OahuScreens.Exit(42);
                Require(dispatcher.TryPost(() => order.Add(5)));
            }));
        }, new OahuHostOptions { OnFailure = value => reported = value });

        Require(exit == 17 && order.SequenceEqual([0, 1, 2, 3, 4, 5]));
        Require(ReferenceEquals(previous, SynchronizationContext.Current));
        Require(!dispatcher!.TryPost(() => throw new Exception("Accepted after shutdown.")));
        Expect<InvalidOperationException>(() => OahuScreens.Exit());
        Expect<InvalidOperationException>(() => OahuScreens.Run(() => { }));
        Console.WriteLine("PASS GLib thread, deferred state, FIFO, yield, await, failure and shutdown");
        return 0;
    }

    private static int CheckWorkers()
    {
        const int workers = 4, posts = 1000;
        var next = new int[workers];
        int delivered = 0;
        var tasks = new Task[workers];
        var exit = OahuScreens.Run(() =>
        {
            var dispatcher = (IOahuDispatcher)SynchronizationContext.Current!;
            for (int i = 0; i < workers; i++)
            {
                int worker = i;
                tasks[i] = Task.Run(() =>
                {
                    for (int j = 0; j < posts; j++)
                    {
                        int sequence = j;
                        Require(dispatcher.TryPost(() =>
                        {
                            Require(dispatcher.IsOnThread && next[worker]++ == sequence);
                            if (++delivered == workers * posts)
                                OahuScreens.Exit();
                        }));
                    }
                });
            }
        });
        Task.WaitAll(tasks);
        Require(exit == 0 && next.All(count => count == posts));
        Console.WriteLine("PASS 4000 callbacks from four producers, each in order and exactly once");
        return 0;
    }

    private static int CheckExitRace()
    {
        using var first = new ManualResetEventSlim();
        Task<int>? producer = null;
        int delivered = 0;
        int exit = OahuScreens.Run(() =>
        {
            var dispatcher = (IOahuDispatcher)SynchronizationContext.Current!;
            OahuScreens.Exit(23);
            producer = Task.Run(() =>
            {
                int accepted = 0;
                while (accepted < 10000)
                {
                    int index = accepted;
                    if (!dispatcher.TryPost(() =>
                    {
                        Require(dispatcher.IsOnThread && index == delivered++);
                        if (index == 0)
                            OahuScreens.Exit(42);
                    }))
                        break;
                    if (++accepted == 1)
                        first.Set();
                }
                return accepted;
            });
            // Guarantee at least one queued callback behind Exit before letting GLib run.
            first.Wait();
        });
        int accepted = producer!.GetAwaiter().GetResult();
        Require(exit == 23 && accepted > 0 && delivered == accepted);
        Require(ContextOwned(0) == 0 && ContextPending(0) == 0);
        Console.WriteLine("PASS worker racing exit, all accepted callbacks delivered and source removed");
        return 0;
    }

    private static int CheckStartupFailure()
    {
        var previous = SynchronizationContext.Current;
        var failure = new Exception("Startup failed.");
        IOahuDispatcher? dispatcher = null;
        int calls = 0;
        try
        {
            OahuScreens.Run(() =>
            {
                dispatcher = (IOahuDispatcher)SynchronizationContext.Current!;
                Require(dispatcher.TryPost(() => calls++));
                throw failure;
            });
            throw new Exception("Startup failure lost.");
        }
        catch (Exception error) when (ReferenceEquals(error, failure)) { }

        Require(calls == 1 && !dispatcher!.TryPost(() => calls++));
        Require(ReferenceEquals(previous, SynchronizationContext.Current));
        Require(ContextOwned(0) == 0 && ContextPending(0) == 0);
        // Constructing another Oahu loop also checks the thread registration was released.
        using var loop = new OahuLoop(dispatcher!, (IOahuFaultSink)dispatcher!, (IOahuFailureSink)dispatcher!);
        Console.WriteLine("PASS startup exception, accepted callback, GLib source and context cleanup");
        return 0;
    }

    private static int CheckFault(string mode)
    {
        var thread = Environment.CurrentManagedThreadId;
        var state = new StateSource<int>(0);
        var cause = new InvalidOperationException("deliberate failure");
        OahuScreens.Run(() =>
        {
            state.Set(1);
            if (mode == "--late-fault")
                OahuScreens.Exit();
            else if (mode == "--callback-fault")
                SynchronizationContext.Current!.Post(_ => throw cause, null);
            else
                _ = Task.Run(() => state.ReportFault(cause));
        }, new OahuHostOptions
        {
            OnFault = error =>
            {
                bool onUi = Environment.CurrentManagedThreadId == thread;
                if (ReferenceEquals(error, cause) && onUi == (mode == "--callback-fault"))
                    Console.Error.WriteLine("EXPECTED GLib " + mode);
            }
        });
        if (mode == "--late-fault")
            Task.Run(() => state.ReportFault(cause)).GetAwaiter().GetResult();
        return 1;
    }

    private static void Require(bool condition, [CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (!condition)
            throw new InvalidOperationException(expression);
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private sealed class Observer(List<int> values) : IObserver<int>
    {
        public void OnNext(int value) => values.Add(value);
        public void OnError(Exception error) => throw error;
        public void OnCompleted() => throw new InvalidOperationException();
    }

    private static bool s_marker;
    private static unsafe void AddMarker() => Require(AddIdle(-1, &Mark, 0, 0) != 0);

    [UnmanagedCallersOnly]
    private static int Mark(nint data)
    {
        s_marker = true;
        return 0;
    }

    private const string Library = "libglib-2.0.so.0";

    [LibraryImport(Library, EntryPoint = "g_idle_add_full")]
    private static unsafe partial uint AddIdle(int priority, delegate* unmanaged<nint, int> callback,
        nint data, nint destroy);

    [LibraryImport(Library, EntryPoint = "g_main_depth")]
    private static partial int MainDepth();

    [LibraryImport(Library, EntryPoint = "g_main_context_is_owner")]
    private static partial int ContextOwned(nint context);

    [LibraryImport(Library, EntryPoint = "g_main_context_pending")]
    private static partial int ContextPending(nint context);
}

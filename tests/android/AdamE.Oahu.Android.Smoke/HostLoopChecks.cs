using AdamE.Oahu.Hosting;
using Android.OS;

namespace AdamE.Oahu.Android.Smoke;

/// <summary>Checks of <see cref="OahuScreens"/>: the process's loop on the main thread.</summary>
/// <remarks>
/// Initializing creates the process's loop for good, so these checks run after every check that creates a loop of
/// its own on the main thread, and run once per process.
/// </remarks>
internal static class HostLoopChecks
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static bool OnMainThread => Looper.MainLooper!.IsCurrentThread;

    /// <summary>Checks that need no process loop: run them before <see cref="VerifyProcessLoopAsync"/>.</summary>
    internal static async Task VerifyBeforeInitializeAsync()
    {
        VerifyOwnLoopBlocksInitialize();
        VerifyFailureHandlerThrowIsFault();
        await VerifyThrowingActionIsFaultAsync();
        await VerifyOffThreadInitializeThrowsAsync("before initialization");
    }

    /// <summary>Creates the process's loop, and checks it.</summary>
    internal static async Task VerifyProcessLoopAsync()
    {
        var failures = new List<(Exception Failure, bool OnMain)>();
        var options = new OahuHostOptions
        {
            OnFailure = failure => failures.Add((failure, OnMainThread)),
            OnFault = static fault => throw new InvalidOperationException("Unexpected fault.", fault),
        };
        OahuScreens.Initialize(options);
        var host = OahuScreens.Host ?? throw new InvalidOperationException("Initialize created no host.");

        // Idempotence: the parameterless call is a no-op, and options after initialization are refused.
        OahuScreens.Initialize();
        if (!ReferenceEquals(OahuScreens.Host, host))
            throw new InvalidOperationException("A second Initialize replaced the host.");
        Expect<InvalidOperationException>(() => OahuScreens.Initialize(new OahuHostOptions()), "options after initialization");
        Expect<ArgumentNullException>(() => OahuScreens.Initialize(null!), "null options");
        await VerifyOffThreadInitializeThrowsAsync("after initialization");

        await VerifyPostsAsync(host);
        await VerifyFailuresAsync(failures);
    }

    // Code that installed a loop of its own on the main thread keeps it: Initialize throws, and works once it is gone.
    private static void VerifyOwnLoopBlocksInitialize()
    {
        var own = new AndroidMainThreadHost(null, static _ => { });
        using (new OahuLoop(own, own, own))
            Expect<InvalidOperationException>(OahuScreens.Initialize, "a loop the app created");
        if (OahuScreens.Host is not null)
            throw new InvalidOperationException("A refused Initialize kept a host.");
    }

    // A failure handler that throws is a fault: the fault handler runs with what it threw, then the process ends.
    private static void VerifyFailureHandlerThrowIsFault()
    {
        var steps = new List<string>();
        var thrown = new InvalidOperationException("The failure handler threw.");
        Exception? faulted = null;
        var host = new AndroidMainThreadHost(
            new OahuHostOptions
            {
                OnFailure = failure => { steps.Add("failure " + failure.Message); throw thrown; },
                OnFault = fault => { faulted = fault; steps.Add("fault " + OnMainThread); },
            },
            endProcess: fault => steps.Add("end " + ReferenceEquals(fault, faulted)));
        using (new OahuLoop(host, host, host))
            new HostProbeExporter().Run(HostProbeExporter.Throws, []);

        var expected = "failure " + HostProbeExporter.ThrowsMessage + "|fault True|end True";
        if (string.Join('|', steps) != expected || !ReferenceEquals(faulted, thrown))
            throw new InvalidOperationException("A throwing failure handler did not fault in order: " + string.Join('|', steps));
    }

    // A posted action that throws reaches the fault handler and then ends the process, and never the JVM.
    private static async Task VerifyThrowingActionIsFaultAsync()
    {
        var thrown = new InvalidOperationException("A posted action threw.");
        var ended = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var steps = new List<string>();
        var host = new AndroidMainThreadHost(
            new OahuHostOptions { OnFault = fault => steps.Add("fault " + ReferenceEquals(fault, thrown)) },
            endProcess: fault =>
            {
                steps.Add("end " + ReferenceEquals(fault, thrown));
                ended.TrySetResult(string.Join('|', steps));
            });
        if (!host.TryPost(() => throw thrown))
            throw new InvalidOperationException("The main looper refused a post.");
        if (await Within(ended.Task) != "fault True|end True")
            throw new InvalidOperationException("A throwing posted action did not fault in order: " + string.Join('|', steps));
    }

    private static async Task VerifyOffThreadInitializeThrowsAsync(string when)
    {
        var refused = await Task.Run(static () =>
        {
            try
            {
                OahuScreens.Initialize();
                return false;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        });
        if (!refused)
            throw new InvalidOperationException("Initialize off the main thread did not throw " + when + ".");
    }

    // A post runs on the main thread, in order, and never inside the call that posts it, from either thread.
    private static async Task VerifyPostsAsync(AndroidMainThreadHost host)
    {
        if (!host.IsOnThread || await Task.Run(() => host.IsOnThread))
            throw new InvalidOperationException("IsOnThread is not true exactly on the main thread.");

        var order = new List<int>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ranInline = false;
        bool posting = true;
        if (!host.TryPost(() => { ranInline |= posting; order.Add(1); }))
            throw new InvalidOperationException("The main looper refused a post.");
        posting = false;
        if (ranInline || order.Count != 0)
            throw new InvalidOperationException("A post on the main thread ran inside TryPost.");

        var backgroundRanOnMain = await Task.Run(() =>
        {
            var onMain = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!host.TryPost(() => { order.Add(2); onMain.TrySetResult(OnMainThread); }))
                throw new InvalidOperationException("The main looper refused a post from a worker.");
            // The main thread may run it before this TryPost returns, as IOahuDispatcher allows; it must not run here.
            return onMain.Task;
        });
        host.TryPost(() => { order.Add(3); done.TrySetResult(); });
        await Within(done.Task);

        if (!backgroundRanOnMain || string.Join(',', order) != "1,2,3")
            throw new InvalidOperationException("Posts did not run on the main thread in order: " + string.Join(',', order));
    }

    // A method that throws reaches OnFailure on the main thread, inside the call; one that throws after an await of a
    // worker's task resumes on the main thread first, and its failure arrives there later.
    private static async Task VerifyFailuresAsync(List<(Exception Failure, bool OnMain)> failures)
    {
        var exporter = new HostProbeExporter();
        exporter.Run(HostProbeExporter.Throws, []);
        if (failures.Count != 1 || failures[0].Failure.Message != HostProbeExporter.ThrowsMessage || !failures[0].OnMain)
            throw new InvalidOperationException("A method's failure did not reach OnFailure on the main thread.");

        exporter.Run(HostProbeExporter.ThrowsAfterAwait, []);
        var resumed = await Within(exporter.Resumed.Task);
        var deadline = DateTime.UtcNow + Timeout;
        while (failures.Count < 2 && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        if (!resumed)
            throw new InvalidOperationException("A method's code after an await did not resume on the main thread.");
        if (failures.Count != 2 || failures[1].Failure.Message != HostProbeExporter.ThrowsAfterAwaitMessage || !failures[1].OnMain)
            throw new InvalidOperationException("A failed Task did not reach OnFailure on the main thread.");
    }

    private static void Expect<TException>(Action call, string what)
        where TException : Exception
    {
        try
        {
            call();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException("Initialize did not throw " + typeof(TException).Name + " for " + what + ".");
    }

    private static async Task<T> Within<T>(Task<T> task)
    {
        await Within((Task)task);
        return await task;
    }

    private static async Task Within(Task task)
    {
        if (await Task.WhenAny(task, Task.Delay(Timeout)) != task)
            throw new TimeoutException("A posted action did not run within " + Timeout + ".");
        await task;
    }

    private sealed class HostProbeExporter() : OahuExporter("HostProbe", 2)
    {
        internal const int Throws = 0;
        internal const int ThrowsAfterAwait = 1;
        internal const string ThrowsMessage = "The method threw.";
        internal const string ThrowsAfterAwaitMessage = "The method threw after an await.";

        internal TaskCompletionSource<bool> Resumed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override IDisposable? OpenStream(int stream) => null;

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            switch (member)
            {
                case Throws:
                    Call(argument, static () => throw new InvalidOperationException(ThrowsMessage));
                    break;
                case ThrowsAfterAwait:
                    CallTask(argument, async () =>
                    {
                        await Task.Run(static () => Thread.Sleep(50));
                        Resumed.TrySetResult(OnMainThread);
                        throw new InvalidOperationException(ThrowsAfterAwaitMessage);
                    });
                    break;
            }
        }
    }
}

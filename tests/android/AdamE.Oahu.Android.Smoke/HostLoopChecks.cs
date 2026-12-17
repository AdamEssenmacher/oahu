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
    internal static async Task VerifyBeforeInitializeAsync(global::Android.Content.Context context)
    {
        VerifyOwnLoopBlocksInitialize(context);
        VerifyFailureHandlerThrowIsFault();
        await VerifyDefaultHandlersAsync();
        VerifyDescribeLimits();
        await VerifyRefusedPostsNeverRunAsync();
        await VerifyWorkerFaultAsync();
        await VerifyThrowingActionIsFaultAsync();
        await VerifyThrowingFaultHandlerFailsFastAsync();
        await VerifyOffThreadInitializeThrowsAsync("before initialization");
    }

    /// <summary>What the process loop's failure handler received, and whether on the main thread.</summary>
    internal static List<(Exception Failure, string? Contract, bool OnMain)> Failures { get; } = [];

    /// <summary>Creates the process's loop, and checks it.</summary>
    internal static async Task VerifyProcessLoopAsync()
    {
        var failures = Failures;
        var options = new OahuHostOptions
        {
            OnFailure = failure => failures.Add((failure.Exception, failure.ContractName, OnMainThread)),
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
    // CreateContainer, which initializes first, throws Initialize's exception, even when the owned it then disposes
    // throws too, and disposes it once. With no host yet, what owned threw goes to logcat. The overloads that take a
    // factory throw Initialize's exception too, and never run the factory.
    private static void VerifyOwnLoopBlocksInitialize(global::Android.Content.Context context)
    {
        var own = new AndroidMainThreadHost(null, static _ => { }, NoFailFast);
        var log = new List<string>();
        var ownedFailure = new NotSupportedException("owned threw");
        Exception? creation;
        Exception? initialization;
        Exception? container;
        Exception? mount;
        var factoryRan = false;
        Func<OahuScope, ISmokeGreeting> factory = _ =>
        {
            factoryRan = true;
            return new ContainerChecks.GreetingModel(log, "Hello");
        };
        using (new OahuLoop(own, own, own))
        {
            Expect<InvalidOperationException>(OahuScreens.Initialize, "a loop the app created");
            creation = ContainerChecks.Catch(() => OahuScreens.CreateContainer<ISmokeGreeting>(
                context, new ContainerChecks.GreetingModel(log, "Hello"), new ContainerChecks.Owned(log, ownedFailure)));
            initialization = ContainerChecks.Catch(OahuScreens.Initialize);
            container = ContainerChecks.Catch(() => OahuScreens.CreateContainer(context, factory));
            mount = ContainerChecks.Catch(() => OahuScreens.Mount(factory));
        }
        if (creation is not InvalidOperationException || string.Join('|', log) != "owned")
        {
            throw new InvalidOperationException(
                "CreateContainer on a thread with the app's own loop did not keep Initialize's exception and dispose " +
                "owned once: " + string.Join('|', log), creation);
        }

        // The overloads that take a factory initialize before they create the scope, so they throw Initialize's
        // exception and never run the factory.
        if (initialization is not InvalidOperationException ||
            container?.GetType() != initialization.GetType() || container.Message != initialization.Message ||
            mount?.GetType() != initialization.GetType() || mount.Message != initialization.Message)
        {
            throw new InvalidOperationException(
                "A factory overload on a thread with the app's own loop did not throw Initialize's exception: " +
                $"{container?.Message} / {mount?.Message} / {initialization?.Message}", container ?? mount);
        }
        if (factoryRan || string.Join('|', log) != "owned")
            throw new InvalidOperationException("A factory overload ran its factory when Initialize failed: " + string.Join('|', log));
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
                OnFailure = failure => { steps.Add("failure " + failure.Exception.Message); throw thrown; },
                OnFault = fault => { faulted = fault; steps.Add("fault " + OnMainThread); },
            },
            endProcess: fault => steps.Add("end " + ReferenceEquals(fault, faulted)),
            NoFailFast);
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
            },
            NoFailFast);
        if (!host.TryPost(() => throw thrown))
            throw new InvalidOperationException("The main looper refused a post.");
        if (await Within(ended.Task) != "fault True|end True")
            throw new InvalidOperationException("A throwing posted action did not fault in order: " + string.Join('|', steps));
    }

    // The logcat defaults call no virtual member of an exception, so one whose members throw or block cannot throw,
    // fault or hang inside them, and the fault default still ends the process once. They run on a worker here, so that
    // a regression that blocks fails the check by its timeout.
    private static async Task VerifyDefaultHandlersAsync()
    {
        var hostile = new HostileException();
        var ends = 0;
        var host = new AndroidMainThreadHost(null, _ => Interlocked.Increment(ref ends), NoFailFast);
        var described = await Within(Task.Run(() =>
        {
            ((IOahuFailureSink)host).ReportFailure(new OahuFailure(hostile, "ProbeViewModel", "save"));
            ((IOahuFaultSink)host).HandleFatalFault(hostile);
            return OahuExceptionDescription.Describe(new AggregateException(new ArgumentException("inner"), hostile));
        }));
        if (Volatile.Read(ref ends) != 1)
            throw new InvalidOperationException("The default fault handler did not end the process once.");
        if (hostile.Reads != 0)
            throw new InvalidOperationException("The default handlers called a virtual member of the exception.");

        var expected = typeof(AggregateException).FullName + "\n  inner 1: " + typeof(ArgumentException).FullName +
            "\n  inner 2: " + typeof(HostileException).FullName;
        if (described != expected)
            throw new InvalidOperationException("The default handlers did not list the inner exceptions: " + described);
    }

    // The inner exceptions the defaults list are bounded in depth, in count and in bytes, breadth first, with a notice
    // of what is left out.
    private static void VerifyDescribeLimits()
    {
        const string Omitted = " more inner exceptions not listed";
        Exception deep = new ArgumentException("leaf");
        for (var level = 0; level < 10; level++)
            deep = new InvalidOperationException("level", deep);
        var lines = OahuExceptionDescription.Describe(deep).Split('\n');
        if (lines.Length != 6 || !lines[4].StartsWith("  inner 1.1.1.1: ", StringComparison.Ordinal) ||
            !lines[5].EndsWith(" 1" + Omitted, StringComparison.Ordinal))
            throw new InvalidOperationException("The default handlers did not bound the depth: " + string.Join('|', lines));

        var wide = OahuExceptionDescription.Describe(
            new AggregateException(Enumerable.Range(0, 20).Select(static _ => new ArgumentException("wide"))));
        if (!wide.EndsWith(" 4" + Omitted, StringComparison.Ordinal) || wide.Split('\n').Length != 18)
            throw new InvalidOperationException("The default handlers did not bound the count: " + wide);

        // Fifteen aggregates of seventeen each, then a distinct cleanup failure: it is listed among the first level,
        // within the byte budget, and the rest is counted.
        var nested = new AggregateException(
            Enumerable.Range(0, 15)
                .Select(static _ => (Exception)new AggregateException(
                    Enumerable.Range(0, 17).Select(static _ => new ArgumentException("child"))))
                .Append(new CleanupFailedException()));
        var described = OahuExceptionDescription.Describe(nested);
        var bytes = System.Text.Encoding.UTF8.GetByteCount(described);
        if (bytes > OahuExceptionDescription.Budget ||
            !described.Contains("  inner 16: " + typeof(CleanupFailedException).FullName, StringComparison.Ordinal) ||
            !described.Contains(Omitted, StringComparison.Ordinal))
            throw new InvalidOperationException($"The default handlers did not keep a nested failure within budget ({bytes} bytes): " + described);

        // One over-long type name is cut with a marker.
        var longName = new GenericException<Tuple<Tuple<Tuple<Tuple<Tuple<Tuple<Tuple<Tuple<int>>>>>>>>>();
        var fullName = typeof(GenericException<Tuple<Tuple<Tuple<Tuple<Tuple<Tuple<Tuple<Tuple<int>>>>>>>>>).FullName!;
        var cut = OahuExceptionDescription.Describe(longName);
        if (System.Text.Encoding.UTF8.GetByteCount(fullName) <= OahuExceptionDescription.MaxNameBytes ||
            System.Text.Encoding.UTF8.GetByteCount(cut) > OahuExceptionDescription.MaxNameBytes ||
            !cut.EndsWith('\u2026') || !fullName.StartsWith(cut[..^1], StringComparison.Ordinal))
            throw new InvalidOperationException("The default handlers did not cut an over-long type name: " + cut);
    }

    private sealed class CleanupFailedException() : Exception("cleanup");

    private sealed class GenericException<T>() : Exception("generic");

    // A post the handler refuses, or that throws, takes its action back: it never runs, and does not take the run of
    // an accepted post, which runs its own action exactly once, in order.
    private static async Task VerifyRefusedPostsNeverRunAsync()
    {
        var handler = new Handler(Looper.MainLooper!);
        var mode = "accept";
        var host = new AndroidMainThreadHost(
            null,
            static _ => throw new InvalidOperationException("Unexpected fault."),
            NoFailFast,
            post: runnable => mode switch
            {
                "refuse" => false,
                "throw" => throw new InvalidOperationException("The post threw."),
                _ => handler.Post(runnable),
            });
        var ran = new List<string>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // All on the main thread, so nothing runs until the awaits below.
        var first = host.TryPost(() => ran.Add("first"));
        mode = "refuse";
        var refused = host.TryPost(() => ran.Add("refused"));
        mode = "throw";
        var threw = false;
        try
        {
            host.TryPost(() => ran.Add("threw"));
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        mode = "accept";
        var last = host.TryPost(() => { ran.Add("last"); done.TrySetResult(); });
        await Within(done.Task);
        // One more turn of the looper, so that a stray run would have run by now.
        await Task.Delay(100);

        if (!first || refused || !threw || !last || string.Join(',', ran) != "first,last")
            throw new InvalidOperationException("A refused post's action ran or took another's run: " + string.Join(',', ran));
    }

    // A fault raised on a worker runs OnFault on that worker and ends the process there, once, with nothing posted.
    private static async Task VerifyWorkerFaultAsync()
    {
        var calls = new List<string>();
        Exception? thrown = null;
        var host = new AndroidMainThreadHost(
            new OahuHostOptions { OnFault = _ => { lock (calls) calls.Add("fault " + System.Environment.CurrentManagedThreadId); } },
            endProcess: _ => { lock (calls) calls.Add("end " + System.Environment.CurrentManagedThreadId); },
            NoFailFast);
        using (new OahuLoop(host, host, host))
        {
            var source = new StateSource<int>(0);
            source.Set(1); // Binds the source to this loop.
            var posts = host.Posts;
            var worker = await Task.Run(() =>
            {
                try
                {
                    source.Set(2);
                }
                catch (OahuFaultException fault)
                {
                    // The source throws the fault to its caller as well.
                    thrown = fault;
                }

                return System.Environment.CurrentManagedThreadId;
            });
            var expected = "fault " + worker + "|end " + worker;
            if (string.Join('|', calls) != expected || host.Posts != posts || worker == System.Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("A worker's fault did not end on the worker: " + string.Join('|', calls));

            // The default handlers keep the message of Oahu's own fault, which Oahu wrote.
            var described = thrown is null ? "" : OahuExceptionDescription.Describe(thrown);
            if (!described.StartsWith(typeof(OahuFaultException).FullName + ": ", StringComparison.Ordinal) ||
                described.Length <= typeof(OahuFaultException).FullName!.Length + 2)
                throw new InvalidOperationException("The default handlers dropped the message of Oahu's own fault: " + described);
        }
    }

    // When the fault handler throws in the backstop, the process ends with a fail-fast that names both types, as the
    // loop does.
    private static async Task VerifyThrowingFaultHandlerFailsFastAsync()
    {
        var failedFast = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = false;
        var host = new AndroidMainThreadHost(
            new OahuHostOptions { OnFault = static _ => throw new NotSupportedException("The fault handler threw.") },
            endProcess: _ => ended = true,
            failFast: message => failedFast.TrySetResult(message));
        host.TryPost(static () => throw new ArithmeticException("A posted action threw."));
        var message = await Within(failedFast.Task);
        if (ended || !message.Contains(typeof(ArithmeticException).FullName!, StringComparison.Ordinal) ||
            !message.Contains(typeof(NotSupportedException).FullName!, StringComparison.Ordinal))
            throw new InvalidOperationException("A throwing fault handler did not fail fast naming both types: " + message);
    }

    private static void NoFailFast(string message) =>
        throw new InvalidOperationException("Unexpected fail-fast: " + message);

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
    private static async Task VerifyFailuresAsync(List<(Exception Failure, string? Contract, bool OnMain)> failures)
    {
        var exporter = new HostProbeExporter();
        exporter.Run(HostProbeExporter.Throws, []);
        if (failures.Count != 1 || failures[0].Failure.Message != HostProbeExporter.ThrowsMessage || !failures[0].OnMain)
            throw new InvalidOperationException("A method's failure did not reach OnFailure on the main thread.");

        exporter.Run(HostProbeExporter.ThrowsAfterAwait, []);
        if (exporter.Resumed.Task.IsCompleted)
            throw new InvalidOperationException("The method did not suspend at its await.");
        // Released on a worker after the call returned: without the main thread's context, the code after the await
        // would run on that worker, inside SetResult.
        await Task.Run(exporter.Gate.SetResult);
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

    // An exception whose own members throw: the app's code that the default handlers must not run.
    private sealed class HostileException() : Exception("unused")
    {
        private int _reads;

        internal int Reads => Volatile.Read(ref _reads);

        public override string Message => Read<string>();

        // Blocks for good: a default handler that reads it would never end the process.
        public override string? StackTrace => Read<string?>(block: true);

        public override string ToString() => Read<string>();

        private T Read<T>(bool block = false)
        {
            Interlocked.Increment(ref _reads);
            if (block)
                Thread.Sleep(System.Threading.Timeout.Infinite);
            throw new InvalidOperationException("A member of the exception was read.");
        }
    }

    private sealed class HostProbeExporter() : OahuExporter("HostProbe", 2)
    {
        internal const int Throws = 0;
        internal const int ThrowsAfterAwait = 1;
        internal const string ThrowsMessage = "The method threw.";
        internal const string ThrowsAfterAwaitMessage = "The method threw after an await.";

        internal TaskCompletionSource<bool> Resumed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Continuations run inside SetResult unless the awaiting code captured a context that posts them.
        internal TaskCompletionSource Gate { get; } = new();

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
                        await Gate.Task;
                        Resumed.TrySetResult(OnMainThread);
                        throw new InvalidOperationException(ThrowsAfterAwaitMessage);
                    });
                    break;
            }
        }
    }
}

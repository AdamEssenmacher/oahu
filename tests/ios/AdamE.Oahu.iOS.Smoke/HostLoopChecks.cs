using AdamE.Oahu.Apple;
using AdamE.Oahu.Hosting;
using Foundation;

namespace AdamE.Oahu.iOS.Smoke;

/// <summary>Checks of <see cref="OahuScreens"/>: the process's loop on the main thread.</summary>
/// <remarks>
/// Initializing creates the process's loop for good, so the checks that need no process loop run first, and all of
/// them run once per process. Each prints a line starting with <c>PASS</c> or <c>FAIL</c>.
/// </remarks>
internal static class HostLoopChecks
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    // Reading the log store back is the one wait here on another process, the log daemon: on a hosted runner's
    // simulator, just booted, the entries were not all read back within ten seconds, twice in a day.
    private static readonly TimeSpan LogTimeout = TimeSpan.FromSeconds(60);

    private static bool OnMainThread => NSThread.IsMain;

    /// <summary>Runs every check, in order, and says whether all passed.</summary>
    internal static async Task<bool> RunAsync()
    {
        var passed = true;
        passed &= await Check("Initialize refuses a worker thread before initialization", () => VerifyOffThreadInitializeThrowsAsync("before initialization"));
        passed &= await Check("Initialize refuses a main thread with a loop of its own, also through the factory overloads", VerifyOwnLoopBlocksInitialize);
        passed &= await Check("a throwing failure handler is a fault", VerifyFailureHandlerThrowIsFault);
        passed &= await Check("the default handlers read no virtual member and end the process once", VerifyDefaultHandlersAsync);
        passed &= await Check("the default handlers write a long description as numbered entries the log keeps whole", VerifyLongDescriptionAsync);
        passed &= await Check("a fault on a worker runs OnFault and ends there, once", VerifyWorkerFaultAsync);
        passed &= await Check("a throwing posted action is a fault", VerifyThrowingActionIsFaultAsync);
        passed &= await Check("a throwing fault handler fails fast naming both types", VerifyThrowingFaultHandlerFailsFastAsync);

        // Creates the process's loop, so it comes after every check that creates a loop of its own on the main thread.
        var failures = new List<(Exception Failure, string? Contract, bool OnMain)>();
        AppleMainThreadHost? host = null;
        passed &= await Check("options are taken only by the call that creates the loop", () => VerifyInitialize(failures, out host));
        if (host is null)
            return false;
        passed &= await Check("Initialize refuses a worker thread after initialization", () => VerifyOffThreadInitializeThrowsAsync("after initialization"));
        passed &= await Check("TryPost never runs inline and keeps order", () => VerifyPostsAsync(host));
        passed &= await Check("a failure reaches OnFailure on the main thread, and code after await resumes there", () => VerifyFailuresAsync(failures));
        passed &= await ContainerChecks.RunAsync(failures);
        passed &= await PlatformChecks.RunAsync(failures);
        passed &= await MountChecks.RunAsync(failures);
        return passed;
    }

    internal static Task<bool> Check(string name, Action check) =>
        Check(name, () =>
        {
            check();
            return Task.CompletedTask;
        });

    internal static async Task<bool> Check(string name, Func<Task> check)
    {
        try
        {
            await check();
            Console.WriteLine("PASS " + name);
            return true;
        }
        catch (Exception failure)
        {
            Console.WriteLine("FAIL " + name + ": " + failure);
            return false;
        }
    }

    // The process's loop: the parameterless call is then a no-op, and options after initialization are refused.
    private static void VerifyInitialize(List<(Exception Failure, string? Contract, bool OnMain)> failures, out AppleMainThreadHost? created)
    {
        created = null;
        var options = new OahuHostOptions
        {
            OnFailure = failure => failures.Add((failure.Exception, failure.ContractName, OnMainThread)),
            OnFault = static fault => throw new InvalidOperationException("Unexpected fault.", fault),
        };
        OahuScreens.Initialize(options);
        var host = OahuScreens.Host ?? throw new InvalidOperationException("Initialize created no host.");

        OahuScreens.Initialize();
        if (!ReferenceEquals(OahuScreens.Host, host))
            throw new InvalidOperationException("A second Initialize replaced the host.");
        Expect<InvalidOperationException>(() => OahuScreens.Initialize(new OahuHostOptions()), "options after initialization");
        Expect<ArgumentNullException>(() => OahuScreens.Initialize(null!), "null options");
        created = host;
    }

    // Code that installed a loop of its own on the main thread keeps it: Initialize throws, and the host it made
    // takes no handle to itself, so nothing roots it. A handle count is exact where a collection check on a
    // conservatively scanned stack is not. The overloads that take a factory initialize before they create the scope,
    // so they throw Initialize's exception and never run the factory.
    private static void VerifyOwnLoopBlocksInitialize()
    {
        var own = new AppleMainThreadHost(null, static _ => { }, NoFailFast);
        var factoryRan = false;
        Func<OahuScope, ISmokeGreeting> factory = _ =>
        {
            factoryRan = true;
            return new ContainerChecks.GreetingModel([], "Hello");
        };
        Exception? initialization;
        Exception? container;
        Exception? mount;
        using (new OahuLoop(own, own, own))
        {
            var handles = AppleMainThreadHost.Handles;
            Expect<InvalidOperationException>(OahuScreens.Initialize, "a loop the app created");
            Expect<InvalidOperationException>(OahuScreens.Initialize, "a loop the app created, a second time");
            if (AppleMainThreadHost.Handles != handles)
                throw new InvalidOperationException("A refused Initialize left its host rooted by a handle.");
            initialization = ContainerChecks.Catch(OahuScreens.Initialize);
            container = ContainerChecks.Catch(() => OahuScreens.CreateContainer(factory));
            mount = ContainerChecks.Catch(() => OahuScreens.Mount(factory));
        }

        if (initialization is not InvalidOperationException ||
            container?.GetType() != initialization.GetType() || container.Message != initialization.Message ||
            mount?.GetType() != initialization.GetType() || mount.Message != initialization.Message)
        {
            throw new InvalidOperationException(
                "A factory overload on a thread with the app's own loop did not throw Initialize's exception: " +
                $"{container?.Message} / {mount?.Message} / {initialization?.Message}", container ?? mount);
        }
        if (factoryRan)
            throw new InvalidOperationException("A factory overload ran its factory when Initialize failed.");
        if (OahuScreens.Host is not null)
            throw new InvalidOperationException("A refused Initialize kept a host.");
    }

    // A failure handler that throws is a fault: the fault handler runs with what it threw, then the process ends.
    private static void VerifyFailureHandlerThrowIsFault()
    {
        var steps = new List<string>();
        var thrown = new InvalidOperationException("The failure handler threw.");
        Exception? faulted = null;
        var host = new AppleMainThreadHost(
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

    // A posted action that throws reaches the fault handler and then ends the process, and never leaves the callback.
    private static async Task VerifyThrowingActionIsFaultAsync()
    {
        var thrown = new InvalidOperationException("A posted action threw.");
        var ended = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var steps = new List<string>();
        var host = new AppleMainThreadHost(
            new OahuHostOptions { OnFault = fault => steps.Add("fault " + ReferenceEquals(fault, thrown)) },
            endProcess: fault =>
            {
                steps.Add("end " + ReferenceEquals(fault, thrown));
                ended.TrySetResult(string.Join('|', steps));
            },
            NoFailFast);
        if (!host.TryPost(() => throw thrown))
            throw new InvalidOperationException("The main queue refused a post.");
        if (await Within(ended.Task, "the posted action's fault and the end") != "fault True|end True")
            throw new InvalidOperationException("A throwing posted action did not fault in order: " + string.Join('|', steps));
    }

    // The unified log defaults call no virtual member of an exception, so one whose members throw or block cannot
    // throw, fault or hang inside them, and the fault default still ends the process once. They run on a worker here,
    // so that a regression that blocks fails the check by its timeout.
    private static async Task VerifyDefaultHandlersAsync()
    {
        var hostile = new HostileException();
        var ends = 0;
        var host = new AppleMainThreadHost(null, _ => Interlocked.Increment(ref ends), NoFailFast);
        var described = await Within(Task.Run(() =>
        {
            ((IOahuFailureSink)host).ReportFailure(new OahuFailure(hostile, "ProbeViewModel", "save"));
            ((IOahuFaultSink)host).HandleFatalFault(hostile);
            return OahuExceptionDescription.Describe(new AggregateException(new ArgumentException("inner"), hostile));
        }), "the default handlers on a worker");
        if (Volatile.Read(ref ends) != 1)
            throw new InvalidOperationException("The default fault handler did not end the process once.");
        if (hostile.Reads != 0)
            throw new InvalidOperationException("The default handlers called a virtual member of the exception.");

        var expected = typeof(AggregateException).FullName + "\n  inner 1: " + typeof(ArgumentException).FullName +
            "\n  inner 2: " + typeof(HostileException).FullName;
        if (described != expected)
            throw new InvalidOperationException("The default handlers did not list the inner exceptions: " + described);
    }

    // The unified log cuts an entry at about 1 KB. A description longer than that, as of an AggregateException with
    // many inner exceptions, is written as entries numbered 1/n to n/n, none cut, that put back together give the
    // whole description, its notice of the inner exceptions left out included.
    private static async Task VerifyLongDescriptionAsync()
    {
        // The description lists 16 inner exceptions of each and stops near its budget with a notice of the rest.
        var aggregate = new AggregateException(Enumerable.Range(0, 16).Select(static _ =>
            (Exception)new AggregateException(Enumerable.Range(0, 16).Select(static _ => new ArgumentOutOfRangeException()))));
        var expected = "ProbeViewModel.save failed: " + OahuExceptionDescription.Describe(aggregate);
        if (System.Text.Encoding.UTF8.GetByteCount(expected) < 2500 ||
            !expected.EndsWith("more inner exceptions not listed", StringComparison.Ordinal))
            throw new InvalidOperationException("The description is too short to need several entries: " + expected.Length);

        using var store = OSLog.OSLogStore.CreateStore(OSLog.OSLogStoreScope.CurrentProcessIdentifier, out var error) ??
            throw new InvalidOperationException("The log store did not open: " + error?.LocalizedDescription);
        using var start = store.GetPosition(NSDate.Now.AddSeconds(-1));
        AppleMainThreadHost.LogFailure(new OahuFailure(aggregate, "ProbeViewModel", "save"));

        // A timeout says how many reads finished and what the last one held, which tells entries that never came
        // from a read that never returned.
        var entries = new List<string>();
        var reads = 0;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            // The time left is read once, before a read starts, so a limit that passed during the pause is not
            // taken for a read that did not return.
            var left = LogTimeout - waited.Elapsed;
            if (left <= TimeSpan.Zero)
                throw new TimeoutException($"Timed out after {LogTimeout} waiting for the numbered log entries: {reads} reads, the last with {entries.Count} entries" + (entries.Count > 0 ? " of " + Total(entries[0]) : string.Empty) + ".");
            var read = Task.Run(() => ReadEntries(store, start));
            if (await Task.WhenAny(read, Task.Delay(left)) != read)
                throw new TimeoutException($"Timed out after {LogTimeout} waiting for the numbered log entries: a read did not return in the {left} that was left, after {reads} that did, the last with {entries.Count} entries.");
            entries = await read;
            reads++;
            if (entries.Count > 0 && entries.Count == Total(entries[0]))
                break;
            await Task.Delay(50);
        }

        var rebuilt = new System.Text.StringBuilder();
        for (var index = 0; index < entries.Count; index++)
        {
            var prefix = (index + 1) + "/" + entries.Count + " ";
            var entry = entries[index];
            if (!entry.StartsWith(prefix, StringComparison.Ordinal) || entry.Contains("<\u2026>", StringComparison.Ordinal) ||
                System.Text.Encoding.UTF8.GetByteCount(entry) > LogEntries.MaxEntryBytes)
                throw new InvalidOperationException("Log entry " + (index + 1) + " is out of order, cut or too long: " + entry);
            if (rebuilt.Length > 0 && rebuilt.Length < expected.Length && expected[rebuilt.Length] == '\n')
                rebuilt.Append('\n');
            rebuilt.Append(entry, prefix.Length, entry.Length - prefix.Length);
        }

        if (entries.Count < 3 || rebuilt.ToString() != expected)
            throw new InvalidOperationException($"The {entries.Count} log entries do not give the whole description.");

        static int Total(string entry) =>
            entry.IndexOf(' ', StringComparison.Ordinal) is var space and > 0 && entry.IndexOf('/', StringComparison.Ordinal) is var slash and > 0 &&
            slash < space && int.TryParse(entry.AsSpan(slash + 1, space - slash - 1), out var total) ? total : -1;
    }

    // The host's entries since the position whose text starts with a number, as the long description's do.
    private static List<string> ReadEntries(OSLog.OSLogStore store, OSLog.OSLogPosition start)
    {
        var entries = new List<string>();
        using var predicate = NSPredicate.FromFormat(
            "subsystem == %@ AND category == %@", new NSObject[] { new NSString(AppleMainThreadHost.LogSubsystem), new NSString(AppleMainThreadHost.LogCategory) });
        using var enumerator = store.GetEntriesEnumerator(default(OSLog.OSLogEnumeratorOptions), start, predicate, out var error) ??
            throw new InvalidOperationException("The log entries could not be read: " + error?.LocalizedDescription);
        while (enumerator.NextObject() is OSLog.OSLogEntry entry)
        {
            if (char.IsAsciiDigit(entry.ComposedMessage.FirstOrDefault()))
                entries.Add(entry.ComposedMessage);
        }

        return entries;
    }

    // A fault raised on a worker runs OnFault on that worker and ends the process there, once, with nothing posted.
    private static async Task VerifyWorkerFaultAsync()
    {
        var calls = new List<string>();
        var host = new AppleMainThreadHost(
            new OahuHostOptions { OnFault = _ => { lock (calls) calls.Add("fault " + Environment.CurrentManagedThreadId); } },
            endProcess: _ => { lock (calls) calls.Add("end " + Environment.CurrentManagedThreadId); },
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
                catch (OahuFaultException)
                {
                    // The source throws the fault to its caller as well.
                }

                return Environment.CurrentManagedThreadId;
            });
            var expected = "fault " + worker + "|end " + worker;
            if (string.Join('|', calls) != expected || host.Posts != posts || worker == Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("A worker's fault did not end on the worker: " + string.Join('|', calls));
        }
    }

    // When the fault handler throws in the backstop, the process ends with a fail-fast that names both types, as the
    // loop does.
    private static async Task VerifyThrowingFaultHandlerFailsFastAsync()
    {
        var failedFast = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = false;
        var host = new AppleMainThreadHost(
            new OahuHostOptions { OnFault = static _ => throw new NotSupportedException("The fault handler threw.") },
            endProcess: _ => ended = true,
            failFast: message => failedFast.TrySetResult(message));
        host.TryPost(static () => throw new ArithmeticException("A posted action threw."));
        var message = await Within(failedFast.Task, "the fail-fast");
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
    private static async Task VerifyPostsAsync(AppleMainThreadHost host)
    {
        if (!host.IsOnThread || await Task.Run(() => host.IsOnThread))
            throw new InvalidOperationException("IsOnThread is not true exactly on the main thread.");

        var order = new List<int>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ranInline = false;
        var posting = true;
        if (!host.TryPost(() => { ranInline |= posting; order.Add(1); }))
            throw new InvalidOperationException("The main queue refused a post.");
        posting = false;
        if (ranInline || order.Count != 0)
            throw new InvalidOperationException("A post on the main thread ran inside TryPost.");

        var backgroundRanOnMain = await Task.Run(() =>
        {
            var onMain = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!host.TryPost(() => { order.Add(2); onMain.TrySetResult(OnMainThread); }))
                throw new InvalidOperationException("The main queue refused a post from a worker.");
            // The main thread may run it before this TryPost returns, as IOahuDispatcher allows; it must not run here.
            return onMain.Task;
        });
        host.TryPost(() => { order.Add(3); done.TrySetResult(); });
        await Within(done.Task, "the last of three posts");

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
        var resumed = await Within(exporter.Resumed.Task, "the method to resume after its await");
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

    internal static async Task<T> Within<T>(Task<T> task, string awaited)
    {
        await Within((Task)task, awaited);
        return await task;
    }

    internal static async Task Within(Task task, string awaited)
    {
        if (await Task.WhenAny(task, Task.Delay(Timeout)) != task)
            throw new TimeoutException("Timed out after " + Timeout + " waiting for " + awaited + ".");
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

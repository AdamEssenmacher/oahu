using System.Runtime.ExceptionServices;
using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

/// <summary>What a <see cref="FakeDispatcher"/> does with an action posted to it.</summary>
internal enum PostMode
{
    /// <summary>Queues it, and returns true.</summary>
    Queues,

    /// <summary>Returns false, as a dispatcher whose run loop stopped does.</summary>
    Refuses,

    /// <summary>Throws.</summary>
    Throws,

    /// <summary>Runs it at once and returns true, as MAUI's BeginInvokeOnMainThread does on the UI thread.</summary>
    RunsInline,
}

/// <summary>
/// A dispatcher for the thread that creates it: it records each posted action, and runs them only when a test asks.
/// </summary>
internal sealed class FakeDispatcher : IOahuDispatcher
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly Lock _gate = new();
    private readonly Queue<Action> _posted = new();

    public PostMode Mode { get; set; }

    public Action? BeforePost { get; set; }

    /// <summary>Runs inside <see cref="TryPost"/> once the action is queued, before it returns.</summary>
    public Action? AfterQueue { get; set; }

    /// <summary>Runs inside <see cref="IsOnThread"/>, before it answers.</summary>
    public Action? CheckingThread { get; set; }

    /// <summary>How many posts were refused or threw.</summary>
    public int Refusals { get; private set; }

    /// <summary>
    /// Makes <see cref="IsOnThread"/> true on every thread, as a host's dispatcher that breaks its contract could. Set it
    /// before the threads that read it start.
    /// </summary>
    public bool OnEveryThread { get; set; }

    public bool IsOnThread
    {
        get
        {
            CheckingThread?.Invoke();
            return OnEveryThread || Environment.CurrentManagedThreadId == _threadId;
        }
    }

    public int PostedCount
    {
        get
        {
            lock (_gate)
                return _posted.Count;
        }
    }

    public bool TryPost(Action action)
    {
        BeforePost?.Invoke();
        bool inline;
        lock (_gate)
        {
            switch (Mode)
            {
                case PostMode.Refuses:
                    Refusals++;
                    return false;
                case PostMode.Throws:
                    Refusals++;
                    throw new InvalidOperationException("The run loop has stopped.");
                case PostMode.Queues:
                    _posted.Enqueue(action);
                    inline = false;
                    break;
                default:
                    inline = true;
                    break;
            }
        }

        if (inline)
            action();
        else
            AfterQueue?.Invoke();
        return true;
    }

    /// <summary>
    /// Runs posted actions in order, including those posted while they run, until none is left. Like a run loop, it
    /// stops at an action that throws and lets the exception go; the actions after it stay posted.
    /// </summary>
    public void RunPosted()
    {
        while (TryTake(out var action))
            action();
    }

    /// <summary>Runs the first posted action, on the calling thread.</summary>
    public void RunNext()
    {
        Assert.True(TryTake(out var action), "Nothing is posted.");
        action();
    }

    private bool TryTake(out Action action)
    {
        lock (_gate)
            return _posted.TryDequeue(out action!);
    }
}

/// <summary>
/// A fault sink that records each fault it is asked to end the app with, with the thread it was asked on and the
/// fault's stack trace then, instead of ending the process.
/// </summary>
internal sealed class RecordingFaultSink : IOahuFaultSink
{
    private readonly Lock _gate = new();
    private readonly List<(Exception Fault, int ThreadId, string? Trace)> _faults = [];

    // The test that made the sink: what the check of each fault is recorded for.
    private readonly string? _test = RuleFaults.CurrentTest;
    private int _taken;

    /// <summary>When set, <see cref="HandleFatalFault"/> records the fault, then throws.</summary>
    public bool Throws { get; set; }

    /// <summary>Runs inside <see cref="HandleFatalFault"/>, after the fault is recorded.</summary>
    public Action? Handling { get; set; }

    /// <summary>Each fault the sink was asked to end the app with, in order.</summary>
    public IReadOnlyList<Exception> Faults
    {
        get
        {
            lock (_gate)
                return [.. _faults.Select(handled => handled.Fault)];
        }
    }

    /// <summary>
    /// The oldest fault no test has taken yet: the sink was asked to end the app with it, and an app would have ended
    /// inside that call.
    /// </summary>
    public Exception TakeEnd()
    {
        lock (_gate)
        {
            Assert.True(_taken < _faults.Count, "The sink was not asked to end the app.");
            return _faults[_taken++].Fault;
        }
    }

    /// <summary>How many faults no test has taken yet.</summary>
    public int EndsLeft
    {
        get
        {
            lock (_gate)
                return _faults.Count - _taken;
        }
    }

    /// <summary>The thread the sink was asked to end the app on, with the fault.</summary>
    public int ThreadOf(Exception fault)
    {
        lock (_gate)
            return _faults.Single(handled => ReferenceEquals(handled.Fault, fault)).ThreadId;
    }

    public string? TraceWhenReported(Exception fault)
    {
        lock (_gate)
            return _faults.Single(handled => ReferenceEquals(handled.Fault, fault)).Trace;
    }

    public void HandleFatalFault(Exception cause)
    {
        // The fault first, then its trace, as a host's sink logs it: reading the trace makes its text, which reads the
        // thread's UI culture, and that can throw. So the fault is recorded and checked before the trace is read.
        int recorded;
        lock (_gate)
        {
            recorded = _faults.Count;
            _faults.Add((cause, Environment.CurrentManagedThreadId, null));
        }

        RuleFaults.Check(cause, _test);
        var trace = cause.StackTrace;
        lock (_gate)
            _faults[recorded] = (cause, Environment.CurrentManagedThreadId, trace);
        Handling?.Invoke();
        if (Throws)
            throw new InvalidOperationException("The crash reporter is gone.");
    }
}

/// <summary>A failure sink that records each failure, with where it came from and the thread it was reported on.</summary>
internal sealed class RecordingFailureSink : IOahuFailureSink
{
    private readonly Lock _gate = new();
    private readonly List<(OahuFailure Failure, int ThreadId)> _failures = [];

    /// <summary>When set, <see cref="ReportFailure"/> records the failure, then throws.</summary>
    public bool Throws { get; set; }

    /// <summary>Runs inside <see cref="ReportFailure"/>, after the failure is recorded.</summary>
    public Action<Exception>? Reporting { get; set; }

    /// <summary>What each failure threw, in the order reported.</summary>
    public IReadOnlyList<Exception> Failures
    {
        get
        {
            lock (_gate)
                return [.. _failures.Select(failure => failure.Failure.Exception)];
        }
    }

    /// <summary>Each failure as the sink was given it, with its contract and member, in the order reported.</summary>
    public IReadOnlyList<OahuFailure> Reports
    {
        get
        {
            lock (_gate)
                return [.. _failures.Select(failure => failure.Failure)];
        }
    }

    public int ThreadOf(Exception failure)
    {
        lock (_gate)
            return _failures.Single(reported => ReferenceEquals(reported.Failure.Exception, failure)).ThreadId;
    }

    public void ReportFailure(OahuFailure failure)
    {
        lock (_gate)
            _failures.Add((failure, Environment.CurrentManagedThreadId));
        Reporting?.Invoke(failure.Exception);
        if (Throws)
            throw new InvalidOperationException("The failure log is gone.");
    }
}

/// <summary>
/// A loop for the calling thread over a <see cref="FakeDispatcher"/>, a <see cref="RecordingFaultSink"/>, which
/// records what would have ended the process, and a <see cref="RecordingFailureSink"/>. Create it on the test's
/// thread.
/// </summary>
internal sealed class LoopHarness : IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<string> _failFasts = [];

    public LoopHarness(Action<OahuTraceEvent>? onTrace = null)
    {
        Loop = new OahuLoop(Dispatcher, Sink, Failures) { OnTrace = onTrace };
        Loop.FailFast = message =>
        {
            lock (_gate)
                _failFasts.Add(message);
        };
    }

    public FakeDispatcher Dispatcher { get; } = new();

    public RecordingFaultSink Sink { get; } = new();

    public RecordingFailureSink Failures { get; } = new();

    public OahuLoop Loop { get; }

    public IReadOnlyList<string> FailFasts
    {
        get
        {
            lock (_gate)
                return [.. _failFasts];
        }
    }

    /// <summary>Runs as the harness is disposed, before the loop is: for a test of a helper to fail there.</summary>
    public Action? Disposing { get; set; }

    public void Dispose()
    {
        try
        {
            Disposing?.Invoke();
        }
        finally
        {
            Loop.Dispose();
        }
    }

    /// <summary>
    /// Stops the loop from another thread, as a worker's post that the dispatcher refuses does. Only the loop's own
    /// thread can dispose it, so this is how another thread ends it. The dispatcher queues again afterwards.
    /// </summary>
    public void StopOnAWorker()
    {
        var mode = Dispatcher.Mode;
        Dispatcher.Mode = PostMode.Refuses;
        OtherThread.Run(() => Loop.Post(static () => { }));
        Dispatcher.Mode = mode;
    }
}

/// <summary>
/// What a sink that breaks the rule throws or posts instead of ending the app by a call: an exception that carries the
/// fault.
/// </summary>
internal sealed class ThrownEnd(Exception fault) : Exception("The end of the app, thrown instead of ended by a call.", fault);

/// <summary>An entry that logs its name when it runs, then does what the test gives it.</summary>
internal sealed class LoggingEntry(string name, List<string> log, Action? then = null) : IOahuLoopEntry
{
    public void Run()
    {
        log.Add(name);
        then?.Invoke();
    }
}

/// <summary>An entry that counts its runs and allocates nothing.</summary>
internal sealed class CountingEntry : IOahuLoopEntry
{
    public int Runs { get; private set; }

    public void Run() => Runs++;
}

/// <summary>
/// A loop made on a thread of its own, which first runs what the test gives it there, and is disposed on that thread
/// when this is: only the thread that made a loop disposes it. What that thread throws, as it makes the loop, runs what
/// it was given, or disposes the loop, is thrown on the test's thread, never left to end the test process.
/// </summary>
internal sealed class LoopElsewhere : IDisposable
{
    private readonly ManualResetEventSlim _ready = new();
    private readonly ManualResetEventSlim _done = new();
    private readonly Thread _thread;
    private LoopHarness? _harness;
    private ExceptionDispatchInfo? _thrown;
    private ExceptionDispatchInfo? _thrownAtTheEnd;

    public LoopElsewhere(Action first)
        : this(static () => new LoopHarness(), first)
    {
    }

    /// <summary>Makes the loop with <paramref name="create"/>, for a test of this class to fail there.</summary>
    internal LoopElsewhere(Func<LoopHarness> create, Action first)
    {
        _thread = new Thread(() =>
        {
            try
            {
                _harness = create();
                first();
            }
            catch (Exception exception)
            {
                _thrown = ExceptionDispatchInfo.Capture(exception);
            }
            finally
            {
                _ready.Set();
            }

            if (_harness is null)
                return;

            _done.Wait();
            try
            {
                _harness.Dispose();
            }
            catch (Exception exception)
            {
                _thrownAtTheEnd = ExceptionDispatchInfo.Capture(exception);
            }
        })
        {
            // So that a test that never disposes this, such as a cancelled one, does not keep the process alive.
            IsBackground = true,
        };
        _thread.Start();
        _ready.Wait();
        if (_thrown is { } thrown)
        {
            // The loop is ended on its thread first, and what the test gave it is what fails the test. If ending the
            // loop threw too, both do, so that neither is lost.
            _done.Set();
            _thread.Join();
            if (_thrownAtTheEnd is { } end)
                throw new AggregateException(thrown.SourceException, end.SourceException);
            thrown.Throw();
        }
    }

    public LoopHarness Harness => _harness!;

    public void Dispose()
    {
        _done.Set();
        _thread.Join();
        var thrown = _thrownAtTheEnd;
        _thrownAtTheEnd = null;
        thrown?.Throw();
    }
}

/// <summary>
/// The synchronization context a UI thread has, of its platform's own. It posts nothing: an awaiter queues a
/// continuation to the thread pool rather than run it inline on a thread that has one.
/// </summary>
internal sealed class UIThreadContext : SynchronizationContext
{
    /// <summary>Runs <paramref name="action"/> with this context on the calling thread, then restores the caller's.</summary>
    public static void Run(Action action)
    {
        var callers = Current;
        SetSynchronizationContext(new UIThreadContext());
        try
        {
            action();
        }
        finally
        {
            SetSynchronizationContext(callers);
        }
    }

    public override void Post(SendOrPostCallback d, object? state) =>
        throw new InvalidOperationException("Nothing posts to the UI thread's context in these tests.");

    public override SynchronizationContext CreateCopy() => this;
}

/// <summary>The threads that posted to a <see cref="FakeDispatcher"/>, by their managed ids, in the order posted.</summary>
internal sealed class PostingThreads
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<int> _threads = new();

    public PostingThreads(FakeDispatcher dispatcher) =>
        dispatcher.BeforePost = () => _threads.Enqueue(Environment.CurrentManagedThreadId);

    public IReadOnlyList<int> Threads => [.. _threads];
}

internal static class OtherThread
{
    /// <summary>Runs <paramref name="action"/> on a new thread and waits for it; rethrows what it throws.</summary>
    public static void Run(Action action)
    {
        ExceptionDispatchInfo? thrown = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                thrown = ExceptionDispatchInfo.Capture(exception);
            }
        });
        thread.Start();
        thread.Join();
        thrown?.Throw();
    }

    /// <summary>Runs <paramref name="action"/> on a new thread, waits for it, and returns what it threw, if anything.</summary>
    public static Exception? Catch(Action action)
    {
        try
        {
            Run(action);
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }
}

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

    /// <summary>Runs inside <see cref="IsOnThread"/>, before it answers.</summary>
    public Action? CheckingThread { get; set; }

    /// <summary>How many posts were refused or threw.</summary>
    public int Refusals { get; private set; }

    public bool IsOnThread
    {
        get
        {
            CheckingThread?.Invoke();
            return Environment.CurrentManagedThreadId == _threadId;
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
                    return true;
            }
        }

        action();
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
/// A fault sink that records each fault, with the thread it was reported on and its stack trace then, and each end of
/// the app it was asked for, instead of ending the process.
/// </summary>
internal sealed class RecordingFaultSink : IOahuFaultSink
{
    private readonly Lock _gate = new();
    private readonly List<(Exception Fault, int ThreadId, string? Trace)> _reports = [];
    private readonly List<(OahuFaultException End, int ThreadId)> _ends = [];
    private int _taken;

    /// <summary>When set, <see cref="ReportFault"/> records the fault, then throws.</summary>
    public bool Throws { get; set; }

    /// <summary>When set, <see cref="EndApp"/> records the end of the app, then throws.</summary>
    public bool EndThrows { get; set; }

    /// <summary>Runs inside <see cref="ReportFault"/>, after the fault is recorded.</summary>
    public Action? Reporting { get; set; }

    /// <summary>Runs inside <see cref="EndApp"/>, after the end of the app is recorded.</summary>
    public Action? Ending { get; set; }

    /// <summary>Each end of the app the sink was asked for, in order.</summary>
    public IReadOnlyList<OahuFaultException> Ends
    {
        get
        {
            lock (_gate)
                return [.. _ends.Select(end => end.End)];
        }
    }

    /// <summary>The thread the sink was asked to end the app on.</summary>
    public int EndThreadOf(OahuFaultException end)
    {
        lock (_gate)
            return _ends.Single(asked => ReferenceEquals(asked.End, end)).ThreadId;
    }

    /// <summary>The oldest end of the app no test has taken yet. An app would have ended inside that call.</summary>
    public OahuFaultException TakeEnd()
    {
        lock (_gate)
        {
            Assert.True(_taken < _ends.Count, "The sink was not asked to end the app.");
            return _ends[_taken++].End;
        }
    }

    /// <summary>How many ends of the app no test has taken yet.</summary>
    public int EndsLeft
    {
        get
        {
            lock (_gate)
                return _ends.Count - _taken;
        }
    }

    public IReadOnlyList<Exception> Faults
    {
        get
        {
            lock (_gate)
                return [.. _reports.Select(report => report.Fault)];
        }
    }

    public int ThreadOf(Exception fault)
    {
        lock (_gate)
            return _reports.Single(report => ReferenceEquals(report.Fault, fault)).ThreadId;
    }

    public string? TraceWhenReported(Exception fault)
    {
        lock (_gate)
            return _reports.Single(report => ReferenceEquals(report.Fault, fault)).Trace;
    }

    public void ReportFault(Exception exception)
    {
        lock (_gate)
            _reports.Add((exception, Environment.CurrentManagedThreadId, exception.StackTrace));
        Reporting?.Invoke();
        if (Throws)
            throw new InvalidOperationException("The crash reporter is gone.");
    }

    public void EndApp(OahuFaultException end)
    {
        lock (_gate)
            _ends.Add((end, Environment.CurrentManagedThreadId));
        Ending?.Invoke();
        if (EndThrows)
            throw new InvalidOperationException("The app would not end.");
    }
}

/// <summary>A failure sink that records each failure, with the thread it was reported on.</summary>
internal sealed class RecordingFailureSink : IOahuFailureSink
{
    private readonly Lock _gate = new();
    private readonly List<(Exception Failure, int ThreadId)> _failures = [];

    /// <summary>When set, <see cref="ReportFailure"/> records the failure, then throws.</summary>
    public bool Throws { get; set; }

    /// <summary>Runs inside <see cref="ReportFailure"/>, after the failure is recorded.</summary>
    public Action<Exception>? Reporting { get; set; }

    public IReadOnlyList<Exception> Failures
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
            return _failures.Single(reported => ReferenceEquals(reported.Failure, failure)).ThreadId;
    }

    public void ReportFailure(Exception exception)
    {
        lock (_gate)
            _failures.Add((exception, Environment.CurrentManagedThreadId));
        Reporting?.Invoke(exception);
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
    private readonly List<OahuFaultException> _endedItself = [];
    private readonly List<(string Message, Exception Exception)> _failFasts = [];

    public LoopHarness()
    {
        Loop = new OahuLoop(Dispatcher, Sink, Failures);
        Loop.EndProcessItself = end =>
        {
            lock (_gate)
                _endedItself.Add(end);
        };
        Loop.FailFast = (message, exception) =>
        {
            lock (_gate)
                _failFasts.Add((message, exception));
        };
    }

    public FakeDispatcher Dispatcher { get; } = new();

    public RecordingFaultSink Sink { get; } = new();

    public RecordingFailureSink Failures { get; } = new();

    public OahuLoop Loop { get; }

    /// <summary>Each end of the app the loop would have ended the process with itself, as its sink threw.</summary>
    public IReadOnlyList<OahuFaultException> EndedItself
    {
        get
        {
            lock (_gate)
                return [.. _endedItself];
        }
    }

    public IReadOnlyList<(string Message, Exception Exception)> FailFasts
    {
        get
        {
            lock (_gate)
                return [.. _failFasts];
        }
    }

    public void Dispose() => Loop.Dispose();
}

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

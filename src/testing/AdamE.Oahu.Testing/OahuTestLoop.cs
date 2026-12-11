using System.Diagnostics;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Testing;

/// <summary>
/// The UI thread of a unit test: it makes the thread that creates it the loop's thread, and runs the work posted to
/// that thread only when the test asks.
/// </summary>
/// <remarks>
/// Creating one makes the calling thread the UI thread: it creates that thread's <see cref="OahuLoop"/>, with itself as
/// the loop's dispatcher, fault sink and failure sink. Work posted from any thread waits for a run, which runs it on this thread in
/// the order posted. During a run the thread's <see cref="SynchronizationContext"/> is one that posts to the test loop,
/// so the code after an <see langword="await"/> inside a run resumes in it; outside a run the thread keeps its own
/// context. A run throws what the work throws. The test loop ends if a run times out, queued work throws, or this
/// loop's first-fault diagnostic escapes a run, including from the test's own call. It drops the rest of the queue
/// and all later posts, and disposes the underlying <see cref="OahuLoop"/> on this thread before returning control to
/// the test, which frees the thread for another loop. Posting may happen on any thread. Call the other operations on
/// this thread outside a run, <see cref="Dispose"/> included: the thread that creates the test loop ends it. The one
/// exception is a <see cref="Dispose"/> of a test loop that has already ended, which returns on any thread, as an
/// <see langword="async"/> test's teardown can make after a run timed out or threw the first fault. After a refusal
/// on another thread, the next test loop created on the owner thread outside this test loop's runs disposes it if
/// the thread still records it as its test loop.
/// <para>
/// A failure, a method or an edit called through an exporter that threw, or a method whose <see cref="Task"/> failed,
/// does not end a run:
/// the test loop records it, and the test takes it with <see cref="TakeFailures"/> to assert on it.
/// <see cref="Finish"/> throws if a failure was never taken.
/// </para>
/// </remarks>
public sealed class OahuTestLoop : IDisposable
{
    private readonly Host _host;

    private const string AbandonedMessage =
        "Dispose was called on a thread other than the one that created the test loop, and the test loop has not " +
        "ended. Dispose it on its creating thread outside a run. If that thread still records this test loop, " +
        "the next test loop created there outside one of its runs will dispose it. Keep the test method synchronous, " +
        "and give its async code to Run(Func<Task>).";

    private const string ObservedMessage =
        " The inner exception carries the loop's first fault, if recorded, and any untaken failures. " +
        "Multiple exceptions are aggregated with the fault first. The refusal leaves them available to the owning thread.";

    // Given to every AggregateException built here. Its default message reads the thread's UI culture, which is the
    // test's and can throw. Every default message of the runtime's does, so each exception built here has its own
    // message, and none has a part that the runtime adds to Message from its own text as Message is read, except an
    // argument exception's parameter name and an ArgumentOutOfRangeException's "Actual value was" line.
    private const string AggregateMessage = "The test loop recorded multiple exceptions.";

    // The most recent test loop created on this thread can be recovered after a refused Dispose. While its Loop is
    // registered, the host keeps the test loop alive. Directly disposing Loop frees the thread for a new loop, so
    // this record is weak and the next successful constructor replaces it.
    [ThreadStatic]
    private static WeakReference<OahuTestLoop>? t_current;

    // Guards _queue, _over, _disposedElsewhere and _abandoned, and is pulsed when work is queued. No user code runs,
    // and nothing is thrown, under it.
    private readonly object _gate = new();
    private readonly Queue<Action> _queue = new();
    private bool _over;

    // A Dispose on another thread, of a test loop that was over: Finish then finds the test loop disposed, as it would
    // after a Dispose on the test loop's thread.
    private bool _disposedElsewhere;

    // A Dispose on another thread was refused while this test loop was live.
    private bool _abandoned;

    // The test loop's thread only.
    private bool _faultThrown;
    private bool _ended;
    private bool _running;

    private TimeSpan _runTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Makes the calling thread the UI thread of a test: creates its loop.</summary>
    /// <remarks>
    /// If this thread still records a test loop whose <see cref="Dispose"/> was refused on another thread, this
    /// constructor disposes that test loop first, unless called inside one of its runs.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The calling thread already has a loop that is not disposed, other than such a test loop, or is creating one.
    /// </exception>
    public OahuTestLoop()
    {
        var previous = CurrentOnThread;
        if (previous is not null && previous.IsAbandonedHere)
            previous.End();

        _host = new Host(this);
        try
        {
            Loop = new OahuLoop(_host, _host, _host);
        }
        catch (InvalidOperationException alreadyHasALoop) when (CurrentOnThread is not null)
        {
            // A live wrapper can outlast a directly disposed Loop. Core knows why construction failed.
            throw new InvalidOperationException(
                alreadyHasALoop.Message + " If the existing loop belongs to an OahuTestLoop, dispose that test loop " +
                "on this thread outside a run.",
                alreadyHasALoop);
        }

        t_current = new WeakReference<OahuTestLoop>(this);
    }

    // The thread's test loop, if its record is alive.
    private static OahuTestLoop? CurrentOnThread =>
        t_current is not null && t_current.TryGetTarget(out var current) ? current : null;

    /// <summary>The loop of the test loop's thread, which sources on that thread bind to.</summary>
    public OahuLoop Loop { get; }

    /// <summary>How long a run may last. Ten seconds unless set.</summary>
    /// <remarks>
    /// The deadline is checked between pieces of work and while waiting. One delivery turn is one piece. At the deadline
    /// the run throws an <see cref="OahuFaultException"/> for the loop's first fault if one was recorded, or a
    /// <see cref="TimeoutException"/> otherwise. Either ends the test loop and disposes its loop on the test loop's
    /// thread.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero or negative.</exception>
    public TimeSpan RunTimeout
    {
        get => _runTimeout;
        set
        {
            if (value <= TimeSpan.Zero)
                throw NotPositive(value);
            _runTimeout = value;
        }
    }

    /// <summary>Runs queued work, including work it queues, until the queue is empty.</summary>
    /// <exception cref="OahuFaultException">
    /// The loop faulted. The run throws the loop's first fault once it has run the work that was queued before the
    /// fault was raised, or at its deadline.
    /// </exception>
    /// <exception cref="TimeoutException">The run reached <see cref="RunTimeout"/> without a loop fault.</exception>
    /// <exception cref="InvalidOperationException">Called on another thread, or inside a run.</exception>
    /// <exception cref="ObjectDisposedException">The test loop is over.</exception>
    public void RunPosted() => Run(() => { });

    /// <summary>Calls <paramref name="action"/> as the UI thread, then runs queued work until the queue is empty.</summary>
    /// <exception cref="OahuFaultException">
    /// The loop faulted. The run throws the loop's first fault once it has run the work that was queued before the
    /// fault was raised, or at its deadline.
    /// </exception>
    /// <exception cref="TimeoutException">The run reached <see cref="RunTimeout"/> without a loop fault.</exception>
    /// <exception cref="InvalidOperationException">Called on another thread, or inside a run.</exception>
    /// <exception cref="ObjectDisposedException">The test loop is over.</exception>
    public void Run(Action action)
    {
        if (action is null)
            throw NullArgument(nameof(action));
        CheckRun();
        InRun(() =>
        {
            var clock = Stopwatch.StartNew();
            action();
            RunQueued(clock, until: null);
        });
    }

    /// <summary>
    /// Starts <paramref name="asyncCode"/> as the UI thread, then runs queued work, waiting for more to arrive, until the
    /// task has ended and the queue is empty. Then it throws what the task threw, as itself, or an
    /// <see cref="OperationCanceledException"/> if it was canceled.
    /// </summary>
    /// <remarks>
    /// Async code that returns a <see cref="ValueTask"/> is given as an async lambda that awaits it, such as
    /// <c>async () => await model.SaveAsync()</c>. A lambda that only calls it is taken by <see cref="Run(Action)"/>, which
    /// does not wait for it and does not see it fail. If the run ends early, it stops waiting for the task and leaves
    /// the task itself running.
    /// </remarks>
    /// <exception cref="OahuFaultException">
    /// The loop faulted. The run throws the loop's first fault once it has run the work that was queued before the
    /// fault was raised, or at its deadline.
    /// </exception>
    /// <exception cref="TimeoutException">The run reached <see cref="RunTimeout"/> without a loop fault.</exception>
    /// <exception cref="InvalidOperationException">Called on another thread, or inside a run.</exception>
    /// <exception cref="ObjectDisposedException">The test loop is over.</exception>
    public void Run(Func<Task> asyncCode)
    {
        if (asyncCode is null)
            throw NullArgument(nameof(asyncCode));
        CheckRun();
        InRun(() =>
        {
            var clock = Stopwatch.StartNew();
            var task = asyncCode() ?? throw new InvalidOperationException("The async code returned no task.");

            // When the task ends, a marker is queued behind the work already queued; the run ends once it has run and
            // the queue is empty.
            using var stopWaiting = new CancellationTokenSource();
            var markerRan = false;
            task.ContinueWith(
                _ => Enqueue(() => markerRan = true),
                stopWaiting.Token,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            try
            {
                RunQueued(clock, until: () => markerRan);
            }
            finally
            {
                // Detach the marker from a task that may never complete after a timeout, disposal or a fault.
                stopWaiting.Cancel();
            }

            ThrowWhatItThrew(task);
        });
    }

    // A task cancelled without an exception has one made for it as it is awaited, with the runtime's default message,
    // which reads the UI culture. If that throws, the run throws a cancellation with its own message in its place,
    // with what the culture threw inside, whatever its type.
    private static void ThrowWhatItThrew(Task task)
    {
        try
        {
            task.GetAwaiter().GetResult();
        }
        catch (Exception thrown) when (task.IsCanceled && !IsTheTasksCancellation(task, thrown))
        {
            throw new TaskCanceledException("A task was canceled.", thrown);
        }
    }

    // What awaiting a cancelled task threw is its cancellation if it is the one the runtime made for it, which names
    // the task, or the task's own, which every await throws as the same object. Anything else was thrown while the
    // runtime made one, by the UI culture. A culture that throws one cancellation object at every read is taken for
    // the task's own.
    private static bool IsTheTasksCancellation(Task task, Exception thrown)
    {
        if (thrown is TaskCanceledException made && ReferenceEquals(made.Task, task))
            return true;
        if (thrown is not OperationCanceledException)
            return false;

        try
        {
            task.GetAwaiter().GetResult();
        }
        catch (Exception again)
        {
            return ReferenceEquals(again, thrown);
        }

        return false;
    }

    /// <summary>
    /// Returns the failures the loop has reported since the last call, in the order reported, and forgets them.
    /// </summary>
    /// <remarks>
    /// Each is one report to the loop's <see cref="IOahuFailureSink"/>, as
    /// <see cref="IOahuFailureSink.ReportFailure"/> was given it. That member says which exception is reported for a
    /// method or an edit called through an exporter that threw, for a method whose <see cref="Task"/> failed or was
    /// cancelled, and for a callback on the screen's token that threw. It is not always what awaiting the
    /// <see cref="Task"/> throws: a fault the loop already reported, which the method let go, is not reported, and the
    /// first other exception of the <see cref="Task"/> is; and once the screen's token is cancelled, the same holds for
    /// a cancellation from a method that takes the token. Any thread, at any time.
    /// </remarks>
    /// <returns>The failures, oldest first. Empty if there are none.</returns>
    public IReadOnlyList<Exception> TakeFailures() => _host.TakeFailures();

    /// <summary>
    /// Ends the test loop, as <see cref="Dispose"/> does, then throws the loop's first fault if no run threw it, or
    /// throws if a failure was never taken, or if work was still queued. It runs no queued work.
    /// </summary>
    /// <exception cref="OahuFaultException">The loop faulted, and no run threw its first fault.</exception>
    /// <exception cref="InvalidOperationException">
    /// A failure was recorded and <see cref="TakeFailures"/> never took it: the failure is the inner exception, or an
    /// <see cref="AggregateException"/> of them if there were several. Or work was queued and never run; or it was
    /// called on another thread, or inside a run.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The test loop was finished or disposed.</exception>
    public void Finish()
    {
        CheckThreadAndNotRunning(nameof(Finish));
        if (_ended || DisposedElsewhere)
            throw Over();

        bool left;
        lock (_gate)
        {
            left = _queue.Count > 0;

            // Under the same lock, so that a post from another thread is either checked here or dropped as one after
            // the end.
            Drop();
        }

        End();

        if (!_faultThrown && Loop.GetFirstFault() is { } first)
            throw first;

        var failures = TakeFailures();
        if (failures.Count > 0)
        {
            throw new InvalidOperationException(
                $"The test loop finished with {failures.Count} failure(s) the test never took: a method or an edit " +
                "called through an exporter threw, or a method's task failed or was cancelled. The inner exception " +
                "is what it threw. Fix it, or call TakeFailures and assert on the failure the test expects.",
                failures.Count == 1 ? failures[0] : new AggregateException(AggregateMessage, failures));
        }

        if (left)
        {
            throw new InvalidOperationException(
                "Work was posted to the test loop and never run. Run it with RunPosted or Run before Finish.");
        }
    }

    /// <summary>
    /// Ends the test loop without checking: drops what is queued and disposes the loop, on the test loop's thread. After
    /// <see cref="Finish"/>, after a run that ended the test loop, or a second time, it ends nothing more and returns, on
    /// any thread.
    /// </summary>
    /// <remarks>
    /// It runs none of <see cref="Finish"/>'s checks, so a test that fails and disposes the test loop as it unwinds, as a
    /// <see langword="using"/> declaration does, keeps its own exception. That holds on the thread that created the test
    /// loop. A test method that is <see langword="async"/> and awaits outside a run can resume on another thread, where
    /// this throws if the test loop has not ended, and that exception then takes the place of the test's own. Keep the
    /// test method synchronous, and run its async code inside <see cref="Run(Func{Task})"/>.
    /// After a refusal, the next test loop created on the owner thread outside this test loop's runs disposes it if
    /// the thread still records it. If you disposed <see cref="Loop"/> directly and created another test loop,
    /// dispose this instance explicitly on its creating thread outside a run.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Called on another thread, or inside a run, on a test loop that has not ended. When refused on another thread,
    /// the exception carries the loop's first fault, if recorded, and any untaken failures. A single exception is the
    /// inner exception. Several form an <see cref="AggregateException"/> with the fault first. The refusal consumes
    /// none of them, even if a run on the owning thread is already throwing the same fault.
    /// </exception>
    public void Dispose()
    {
        // A test loop that is over had its loop disposed on its own thread: by Finish or Dispose, by a run that timed out
        // or threw the loop's first fault, or by queued work that threw. On another thread, where an async test can
        // resume after that, only the run's context is left to let go of, which is safe on any thread. On the test
        // loop's own thread the end is completed as before, and a second end changes nothing. Either way the test loop
        // counts as disposed from then on. A refusal on a live test loop marks it for recovery by its owner thread.
        if (!IsOnThread)
        {
            if (!DisposeElsewhere())
                throw Abandoned();

            _host.Detach();
            return;
        }

        CheckThreadAndNotRunning(nameof(Dispose));
        if (_ended)
            return;

        End();
    }

    private bool IsOver
    {
        get
        {
            lock (_gate)
                return _over;
        }
    }

    private bool DisposedElsewhere
    {
        get
        {
            lock (_gate)
                return _disposedElsewhere;
        }
    }

    // Records a dispose on another thread, under the lock that ends the test loop: as a dispose if the test loop is
    // over, and as a refusal that abandons it otherwise.
    private bool DisposeElsewhere()
    {
        lock (_gate)
        {
            if (!_over)
            {
                _abandoned = true;
                return false;
            }

            _disposedElsewhere = true;
            return true;
        }
    }

    // On the test loop's thread: whether a dispose on another thread abandoned this test loop, and its end is left to
    // finish here. Not inside one of its runs, which the test is still in.
    private bool IsAbandonedHere
    {
        get
        {
            if (_running)
                return false;

            lock (_gate)
                return _abandoned;
        }
    }

    // Disposes the loop on the test loop's thread, which frees the thread for another test loop.
    private void DisposeLoop()
    {
        if (ReferenceEquals(CurrentOnThread, this))
            t_current = null;
        Loop.Dispose();
    }

    private bool IsOnThread => _host.IsOnThread;

    private void CheckRun()
    {
        CheckThreadAndNotRunning("A run");
        if (IsOver)
            throw Over();
    }

    // The context is the test loop's for the length of the run, and the caller's again afterwards.
    private void InRun(Action body)
    {
        var callers = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_host);
        _running = true;
        try
        {
            body();
        }
        catch (OahuFaultException fault) when (Loop.IsFirstFaultDiagnostic(fault))
        {
            // The first fault reached the test, whether the host or the test itself threw the diagnostic.
            _faultThrown = true;
            Drop();
            // The run has ended even if it never reached the posted fault. Dispose the loop on its own thread, which
            // frees the thread for another loop.
            DisposeLoop();
            throw;
        }
        finally
        {
            _running = false;
            SynchronizationContext.SetSynchronizationContext(callers);
        }
    }

    private void CheckThreadAndNotRunning(string what)
    {
        if (!IsOnThread)
            throw new InvalidOperationException(what + " must be called on the thread that created the test loop.");
        if (_running)
            throw new InvalidOperationException(what + " cannot be called inside a run of the test loop.");
    }

    // Runs queued work until the queue is empty and, if until is given, until it returns true; waits for work to arrive
    // while it is false. The clock started before the test's own call.
    private void RunQueued(Stopwatch clock, Func<bool>? until)
    {
        while (true)
        {
            Action? next = null;
            lock (_gate)
            {
                while (true)
                {
                    // The time is checked before each piece of work is taken, also after a wait.
                    var left = RunTimeout - clock.Elapsed;
                    if (left <= TimeSpan.Zero || _queue.TryDequeue(out next))
                        break;
                    if (until is null || until())
                        return;
                    Monitor.Wait(_gate, (int)Math.Ceiling(Math.Min(left.TotalMilliseconds, int.MaxValue)));
                }
            }

            if (next is null)
            {
                if (Loop.GetFirstFault() is { } first)
                    throw first;
                throw TimedOut();
            }

            var ran = false;
            try
            {
                next();
                ran = true;
            }
            finally
            {
                // Queued work threw: the test loop is over, as the app would be, and its loop is disposed here.
                if (!ran)
                {
                    Drop();
                    DisposeLoop();
                }
            }
        }
    }

    // No object name: the exception would add it to Message in the runtime's text, which reads the UI culture, as
    // Message is read. The message says what is over.
    private static ObjectDisposedException Over() =>
        new(null, "The test loop is over. Posted work threw, a run timed out, a run threw this loop's " +
            "first-fault diagnostic, or the loop was finished or disposed.");

    // The text of the runtime's check, which reads the UI culture as it throws. A time span is written with no culture.
    private static ArgumentOutOfRangeException NotPositive(TimeSpan value) =>
        new(nameof(value), value, "value ('" + value + "') must be greater than '" + TimeSpan.Zero + "'.");

    // The text of the runtime's check, which reads the UI culture as it throws. The parameter's name is kept, as a
    // test checks it, though the exception adds it to Message in the runtime's text, which reads the UI culture, as
    // Message is read.
    private static ArgumentNullException NullArgument(string paramName) => new(paramName, "Value cannot be null.");

    // A run that timed out ends the test loop and disposes its loop here, as queued work that threw does. What the run
    // was waiting for may still post, and is dropped.
    private TimeoutException TimedOut()
    {
        Drop();
        DisposeLoop();
        return new("The test loop's run lasted longer than its RunTimeout of " + RunTimeout + ".");
    }

    private void ThrowFirstFault() => throw Loop.GetFirstFault()!;

    // A run on the owning thread may already be throwing the recorded fault. A refusal on another thread can
    // carry it too. Reading the fault and failures leaves them available even if nobody observes the refusal.
    private InvalidOperationException Abandoned()
    {
        var observed = new List<Exception>();
        if (Loop.GetFirstFault() is { } first)
            observed.Add(first);
        observed.AddRange(_host.PeekFailures());

        return observed.Count switch
        {
            0 => new InvalidOperationException(AbandonedMessage),
            1 => new InvalidOperationException(AbandonedMessage + ObservedMessage, observed[0]),
            _ => new InvalidOperationException(AbandonedMessage + ObservedMessage,
                new AggregateException(AggregateMessage, observed)),
        };
    }

    private void Enqueue(Action action)
    {
        lock (_gate)
        {
            if (_over)
                return;
            _queue.Enqueue(action);
            Monitor.Pulse(_gate);
        }
    }

    private void Drop()
    {
        lock (_gate)
        {
            _over = true;
            _queue.Clear();
        }
    }

    private void End()
    {
        _ended = true;
        Drop();
        _host.Detach();
        DisposeLoop();
    }

    // The loop's dispatcher and fault sink, and the context of a run: kept out of the public surface.
    private sealed class Host(OahuTestLoop owner)
        : SynchronizationContext, IOahuDispatcher, IOahuFaultSink, IOahuFailureSink
    {
        private readonly Thread _thread = Thread.CurrentThread;
        private readonly List<Exception> _failures = [];
        private volatile OahuTestLoop? _owner = owner;

        public bool IsOnThread => ReferenceEquals(Thread.CurrentThread, _thread);

        // An incomplete await can retain this context after Finish or Dispose.
        public void Detach() => _owner = null;

        // Always true, and never throws: after the end, the work is dropped.
        public bool TryPost(Action action)
        {
            _owner?.Enqueue(action);
            return true;
        }

        // A test's process goes on after a fault. The end of the app is queued instead, behind the work already
        // queued, and the run that reaches it throws the loop's first fault to the test, from the run and never
        // through the code that raised the fault.
        public void HandleFatalFault(Exception cause)
        {
            var testLoop = _owner;
            testLoop?.Enqueue(testLoop.ThrowFirstFault);
        }

        // Recorded also after the end: a test may still take it.
        public void ReportFailure(Exception exception)
        {
            lock (_failures)
                _failures.Add(exception);
        }

        // The failures nobody has taken, left in place.
        public IReadOnlyList<Exception> PeekFailures()
        {
            lock (_failures)
                return _failures.Count == 0 ? [] : _failures.ToArray();
        }

        public IReadOnlyList<Exception> TakeFailures()
        {
            lock (_failures)
            {
                if (_failures.Count == 0)
                    return [];

                var taken = _failures.ToArray();
                _failures.Clear();
                return taken;
            }
        }

        public override void Post(SendOrPostCallback d, object? state) => _owner?.Enqueue(() => d(state));

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (!IsOnThread)
                throw new NotSupportedException("The test loop's context cannot send from another thread.");
            d(state);
        }

        public override SynchronizationContext CreateCopy() => this;
    }
}

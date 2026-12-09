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
/// this thread outside a run.
/// <see cref="Dispose"/> can also end the test loop from another thread.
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

    // Guards _queue and _closed, and is pulsed when work is queued. No user code runs, and nothing is
    // thrown, under it.
    private readonly object _gate = new();
    private readonly Queue<Action> _queue = new();
    private Closed _closed;

    // The test loop's thread only, except _ended, which Dispose reads and End writes on any thread.
    private bool _faultThrown;
    private volatile bool _ended;
    private bool _running;

    private TimeSpan _runTimeout = TimeSpan.FromSeconds(10);

    // Run by an end and by Finish on the thread that calls them, at the last step before either takes the queue lock,
    // when set. The tests of an end that overlaps another set it, by reflection and before they start another thread,
    // to know for certain that a thread has got that far: a thread's state says only that it waits, not for what.
    private Action? BeforeTheLock { get; set; }

    /// <summary>Makes the calling thread the UI thread of a test: creates its loop.</summary>
    /// <exception cref="InvalidOperationException">The calling thread already has a loop that is not disposed.</exception>
    public OahuTestLoop()
    {
        _host = new Host(this);
        Loop = new OahuLoop(_host, _host, _host);
    }

    /// <summary>The loop of the test loop's thread, which sources on that thread bind to.</summary>
    public OahuLoop Loop { get; }

    /// <summary>How long a run may last. Ten seconds unless set.</summary>
    /// <remarks>
    /// The deadline is checked between pieces of work and while waiting. One delivery turn is one piece. If another
    /// thread has disposed the test loop by the time of the check, the run throws an <see cref="ObjectDisposedException"/>.
    /// Otherwise, at the deadline it throws the loop's first fault if one was recorded, or a <see cref="TimeoutException"/>.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero or negative.</exception>
    public TimeSpan RunTimeout
    {
        get => _runTimeout;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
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
        ArgumentNullException.ThrowIfNull(action);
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
        ArgumentNullException.ThrowIfNull(asyncCode);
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

            task.GetAwaiter().GetResult();
        });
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
    /// <exception cref="ObjectDisposedException">
    /// The test loop was finished or disposed, also when a dispose on another thread has begun to end it: Finish then
    /// finishes that end before it throws, and checks nothing.
    /// </exception>
    public void Finish()
    {
        CheckThreadAndNotRunning(nameof(Finish));
        bool endBegun, left;
        BeforeTheLock?.Invoke();
        lock (_gate)
        {
            // Decided and closed in one step: an end begun on another thread, whose close has emptied the queue,
            // is never taken for a test loop with nothing left. A close by a run is not an end: its checks follow.
            endBegun = _closed == Closed.ByEnd;
            left = !endBegun && _queue.Count > 0;

            // Under the same lock, so that a post from another thread is either checked here or dropped as one after
            // the end.
            Drop(Closed.ByEnd);
        }

        End();
        if (endBegun)
            throw Over();

        if (!_faultThrown && Loop.GetFirstFault() is { } first)
            throw first;

        var failures = TakeFailures();
        if (failures.Count > 0)
        {
            throw new InvalidOperationException(
                $"The test loop finished with {failures.Count} failure(s) the test never took: a method or an edit " +
                "called through an exporter threw, or a method's task failed or was cancelled. The inner exception " +
                "is what it threw. Fix it, or call TakeFailures and assert on the failure the test expects.",
                failures.Count == 1 ? failures[0] : new AggregateException(failures));
        }

        if (left)
        {
            throw new InvalidOperationException(
                "Work was posted to the test loop and never run. Run it with RunPosted or Run before Finish.");
        }
    }

    /// <summary>
    /// Ends the test loop without checking: drops what is queued and disposes the loop. After <see cref="Finish"/>, or a
    /// second time, it ends nothing more. It ends the test loop on any thread, so that a test that fails after it left
    /// the test loop's thread keeps its own exception.
    /// </summary>
    /// <remarks>
    /// On another thread, disposing the loop posts a drop of what the loop holds to the test loop's thread, which the
    /// test loop never runs. Its thread drops what the loop holds instead, by disposing the loop there, the next time a
    /// run, <see cref="Finish"/> or <see cref="Dispose"/> on that thread finds the test loop over: a run under way
    /// does before it throws. The same holds when the loop itself was disposed on another thread. A thread that does
    /// none of these again drops what the loop holds at its next use of Oahu that checks, such as creating another
    /// test loop.
    /// <para>
    /// It returns only once the test loop has ended, also while a dispose on another thread is ending it: a call that
    /// finds the test loop not yet ended ends it itself, and ending it again changes nothing. So work still queued
    /// when a dispose returns never runs. Work that a run on the test loop's thread has already taken is not queued
    /// any more: it runs, and it may start after a dispose on another thread has returned. If that work returns, the
    /// run then throws; if it throws, the run throws what it threw.
    /// </para>
    /// <para>
    /// What a call does after the end is exact once the end has completed: this method or <see cref="Finish"/> has
    /// returned, and the call begins after that, on the thread where it returned or on one that joined that thread. A
    /// call that overlaps an end still in progress on another thread races it: nothing deadlocks, no fault is lost, no
    /// work still queued starts once the end has returned, and nothing throws other than what is documented. Which
    /// overlapping call throws, and what, is not specified.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">Called inside a run.</exception>
    public void Dispose()
    {
        // Checked first: inside a run it throws whether or not an end on another thread has finished. When one has, this
        // thread still lets go of the loop and what it holds first, as a run under way does before it throws.
        if (IsOnThread && _running)
        {
            if (_ended)
                DropHere();
            throw new InvalidOperationException("Dispose cannot be called inside a run of the test loop.");
        }

        if (_ended)
        {
            DropHere();
            return;
        }

        End();
    }

    private bool IsOnThread => _host.IsOnThread;

    private void CheckRun()
    {
        CheckThreadAndNotRunning("A run");
        bool over;
        lock (_gate)
            over = _closed != Closed.Open;
        if (over)
        {
            DropHere();
            throw Over();
        }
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
            Drop(Closed.ByRun);
            // The run has ended even if it never reached the posted fault. Dispose the loop on its own thread, which
            // frees the thread for another loop.
            Loop.Dispose();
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
            bool over;
            lock (_gate)
            {
                while (true)
                {
                    // Disposal ends the run even if its deadline passed while work was running.
                    over = _closed != Closed.Open;
                    if (over)
                        break;

                    // The time is checked before each piece of work is taken, also after a wait.
                    var left = RunTimeout - clock.Elapsed;
                    if (left <= TimeSpan.Zero || _queue.TryDequeue(out next))
                        break;
                    if (until is null || until())
                        return;
                    Monitor.Wait(_gate, (int)Math.Ceiling(Math.Min(left.TotalMilliseconds, int.MaxValue)));
                }
            }

            if (over)
            {
                DropHere();
                throw Over();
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
                    Drop(Closed.ByRun);
                    DropHere();
                }
            }
        }
    }

    private static ObjectDisposedException Over() =>
        new(nameof(OahuTestLoop), "The test loop is over. Posted work threw, a run timed out, a run threw this loop's " +
            "first-fault diagnostic, or the loop was finished or disposed.");

    // A run that timed out ends the test loop and disposes its loop here, as queued work that threw does. What the run
    // was waiting for may still post, and is dropped.
    private TimeoutException TimedOut()
    {
        Drop(Closed.ByRun);
        DropHere();
        return new("The test loop's run lasted longer than its RunTimeout of " + RunTimeout + ".");
    }

    private void ThrowFirstFault() => throw Loop.GetFirstFault()!;

    private void Enqueue(Action action)
    {
        lock (_gate)
        {
            if (_closed != Closed.Open)
                return;
            _queue.Enqueue(action);
            Monitor.Pulse(_gate);
        }
    }

    // A close by an end stays one, whatever closes it again; a run's close becomes an end's once an end closes it.
    private void Drop(Closed by)
    {
        lock (_gate)
        {
            if (by == Closed.ByEnd || _closed == Closed.Open)
                _closed = by;
            _queue.Clear();
            Monitor.PulseAll(_gate);
        }
    }

    // Once the test loop is over: disposes the loop. On the test loop's thread that drops what the loop holds and
    // frees the thread for another loop, also after a dispose on another thread, whose posted drop the test loop never
    // runs, and also when the loop itself was disposed there. As WPF's dispatcher runs a shutdown asked for on another
    // thread on its own thread, the end is finished on the thread that owns what the loop holds. On another thread,
    // the loop is disposed already, and this does nothing.
    private void DropHere() => Loop.Dispose();

    // Ended last, once all of it is done: a call that finds the test loop ended returns at once, so it must find
    // nothing left to do. Until then, a call on any thread that overlaps another's end does it all again. Each step
    // is safe to repeat, also after another end has finished: Drop clears under the gate, Detach sets null, and the
    // loop's own Dispose ends it once.
    private void End()
    {
        BeforeTheLock?.Invoke();
        Drop(Closed.ByEnd);
        _host.Detach();
        Loop.Dispose();
        _ended = true;
    }

    // Why the queue is closed: by a run, as queued work that threw, a timeout or a thrown first fault close it, after
    // which Finish still checks; or by an end, Finish's or Dispose's on any thread, after which Finish throws.
    private enum Closed
    {
        Open,
        ByRun,
        ByEnd,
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

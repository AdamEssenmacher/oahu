using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Testing;

/// <summary>
/// A loop for a unit test: it stands in for the UI thread on the test's own thread, so that a test runs a view model's
/// delivery turns and the work posted to that thread when it chooses, and sees the faults they raise.
/// </summary>
/// <remarks>
/// <para>
/// Create it on the test's thread and dispose it when the test ends. It creates the thread's <see cref="OahuLoop"/>, so
/// a thread has one test loop at a time. Nothing posted to the thread runs until the test runs the test loop. While it
/// runs work, it installs a <see cref="SynchronizationContext"/> of its own, so the code after an
/// <see langword="await"/> in that work is posted back to it.
/// </para>
/// <para>
/// A fault raised on the loop fails the test: the run that reaches its end of the app throws it. <see cref="Run()"/>,
/// <see cref="RunUntil(Task, TimeSpan?)"/>, <see cref="ThrowIfFaulted"/> and <see cref="TakeFault"/> are for the test's
/// own code on the test loop's thread; <see cref="Dispose"/> may be called on any thread.
/// </para>
/// </remarks>
public sealed class OahuTestLoop : IDisposable
{
    // Threads. The contract:
    // 1. One thread runs work: the thread that created the test loop. It is kept as its Thread object and compared by
    //    reference, not by managed thread id, which the runtime reuses.
    // 2. Run, RunUntil, ThrowIfFaulted and TakeFault are called only on that thread, and not from inside work the test
    //    loop is running. Otherwise they throw InvalidOperationException.
    // 3. Exactly three things may happen on any thread: posting work (the dispatcher's TryPost, the context's Post),
    //    reporting a fault (the sink), and Dispose. Dispose is refused from inside work the test loop is running.
    //    Checking which thread the caller is on reads nothing shared.
    // 4. One lock, _gate, guards exactly the queue of posted work, the faults not yet thrown or taken and the list of
    //    taken ones, and the disposed flag. It is pulsed when work is posted or the test loop is disposed. Everything
    //    else is touched only by the test's thread.
    // 5. Faults are compared by reference, never with Equals.
    // 6. The context overrides Post, Send and CreateCopy, and nothing else. Send runs the callback on the test loop's
    //    thread, as posted work is run when no run is in progress; on any other thread it throws NotSupportedException.
    //    A copy is the context itself. Async void operations are not tracked.
    // 7. After Dispose, a post is accepted and dropped, and a fault reported is dropped. So nothing can make the loop
    //    end the test process: a fault raised before Dispose is thrown by Dispose; one raised after fails no test.

    // The last test loop created on the calling thread: how a second one names the first. Weak, so that an idle thread
    // does not keep a disposed test loop; one not disposed is kept by its loop, which the thread holds.
    [ThreadStatic]
    private static WeakReference<OahuTestLoop>? t_current;

    private readonly Thread _thread = Thread.CurrentThread;
    private readonly string _createdAt;
    private readonly Host _host;
    private readonly OahuLoop _loop;

    private readonly object _gate = new();
    private readonly Queue<Action> _posted = new();
    private readonly List<Exception> _faults = []; // raised, and neither thrown nor taken
    private readonly List<Exception> _taken = []; // taken, or thrown by ThrowIfFaulted, before their end of the app ran
    private bool _disposed;

    private bool _running; // whether the test loop is running work now

    /// <summary>
    /// Creates the test loop of the calling thread, and with it the thread's <see cref="OahuLoop"/>, its dispatcher, its
    /// fault sink and its <see cref="SynchronizationContext"/>.
    /// </summary>
    /// <remarks>
    /// The compiler fills in the three parameters with where the test loop is created; leave them out. A message about
    /// this test loop names the file and line, and the member when it is not a constructor.
    /// </remarks>
    /// <param name="createdBy">The member that creates the test loop.</param>
    /// <param name="createdInFile">The source file that creates the test loop.</param>
    /// <param name="createdOnLine">The line that creates the test loop.</param>
    /// <exception cref="InvalidOperationException">
    /// The thread has a test loop that is not disposed: the message names where it was created, and it is left as it
    /// is. Or the thread has another <see cref="OahuLoop"/>, and the message is that loop's.
    /// </exception>
    public OahuTestLoop(
        [CallerMemberName] string createdBy = "",
        [CallerFilePath] string createdInFile = "",
        [CallerLineNumber] int createdOnLine = 0)
    {
        if (t_current is { } last && last.TryGetTarget(out var earlier) &&
            ReferenceEquals(OahuLoop.ForCurrentThread, earlier._loop))
        {
            throw new InvalidOperationException(
                "This thread already has an Oahu test loop, " + earlier._createdAt + ". A thread has one test loop " +
                "at a time: dispose each one when its test ends, and do not make a test that has one async.");
        }

        _createdAt = "created at " + createdInFile + ":line " + createdOnLine +
            (createdBy is ".ctor" or ".cctor" ? "" : ", in " + createdBy);
        _host = new Host(this);
        _loop = new OahuLoop(_host, _host);
        t_current = new WeakReference<OahuTestLoop>(this);
    }

    /// <summary>The loop the test loop runs. The core's tests use it to queue entries.</summary>
    internal OahuLoop Loop => _loop;

    /// <summary>The dispatcher the loop posts to. The core's tests use it to post work as the loop does.</summary>
    internal IOahuDispatcher Dispatcher => _host;

    /// <summary>How long a run may take, and the default timeout of RunUntil: 10 seconds. Tests of the core shorten it.</summary>
    internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

    private bool IsOnThread => ReferenceEquals(Thread.CurrentThread, _thread);

    /// <summary>
    /// Runs the delivery turns and other work posted to the test loop's thread, in the order posted, until none is left,
    /// including work posted while it runs. It never waits for a task.
    /// </summary>
    /// <exception cref="OahuFaultException">The end of the app for a fault: the fault is the inner exception.</exception>
    /// <exception cref="TimeoutException">Work was still queued 10 seconds after the run started.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called from another thread, or from inside work the test loop is running.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    public void Run()
    {
        CheckUse();
        RunPosted(DeadlineAfter(Timeout), Timeout, task: null);
    }

    /// <summary>
    /// Runs <paramref name="work"/> under the test loop's context, as the UI thread would, then does what
    /// <see cref="Run()"/> does. It never waits for a task, even one <paramref name="work"/> returns.
    /// </summary>
    /// <param name="work">The work to run, such as a call to a view model.</param>
    /// <exception cref="OahuFaultException">The end of the app for a fault: the fault is the inner exception.</exception>
    /// <exception cref="TimeoutException">Work was still queued 10 seconds after the run started.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called from another thread, or from inside work the test loop is running.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    public void Run(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        CheckUse();
        var deadline = DeadlineAfter(Timeout);
        RunOne(work);
        RunPosted(deadline, Timeout, task: null);
    }

    /// <summary>
    /// Starts <paramref name="work"/> under the test loop's context, as the UI thread would, then does what
    /// <see cref="RunUntil(Task, TimeSpan?)"/> does with the task it returns. It waits only for what that task waits
    /// for: an asynchronous call the work starts and does not await may not have finished.
    /// </summary>
    /// <param name="work">The work to start, such as a call to a view model's <see langword="async"/> method.</param>
    /// <param name="timeout">How long it may take, from the call: any positive time. The default is 10 seconds.</param>
    /// <exception cref="TimeoutException">The time ran out before the task completed or the posted work ran out.</exception>
    /// <exception cref="OahuFaultException">The end of the app for a fault: the fault is the inner exception.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called from another thread, or from inside work the test loop is running; or <paramref name="work"/> returned
    /// <see langword="null"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed, also while it waits.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is not positive.</exception>
    [SuppressMessage(
        "ApiDesign",
        "RS0026:Do not add multiple public overloads with optional parameters",
        Justification = "The two overloads are added together, and a task and a delegate never bind to the same one.")]
    public void RunUntil(Func<Task> work, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        var limit = CheckTimeout(timeout);
        CheckUse();
        var deadline = DeadlineAfter(limit);
        Task? task = null;
        RunOne(() => task = work());
        RunUntil(task ?? throw new InvalidOperationException("The work returned no task."), deadline, limit);
    }

    /// <summary>
    /// Runs the posted work until <paramref name="task"/> has completed and no work is left, then throws what awaiting
    /// the task would if it failed or was cancelled.
    /// </summary>
    /// <remarks>
    /// It guarantees nothing about other code that awaits the same task: such code may not have run when this returns.
    /// To be sure code after an <see langword="await"/> has run, await the task inside the work passed to
    /// <see cref="RunUntil(Func{Task}, TimeSpan?)"/>. The time is checked between pieces of work.
    /// </remarks>
    /// <param name="task">The task to wait for.</param>
    /// <param name="timeout">How long it may take, from the call: any positive time. The default is 10 seconds.</param>
    /// <exception cref="TimeoutException">
    /// The time ran out before the task completed or the posted work ran out. When the task failed, its exception is
    /// thrown instead.
    /// </exception>
    /// <exception cref="OahuFaultException">The end of the app for a fault: the fault is the inner exception.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called from another thread, or from inside work the test loop is running.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed, also while it waits.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is not positive.</exception>
    [SuppressMessage(
        "ApiDesign",
        "RS0026:Do not add multiple public overloads with optional parameters",
        Justification = "The two overloads are added together, and a task and a delegate never bind to the same one.")]
    public void RunUntil(Task task, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        var limit = CheckTimeout(timeout);
        CheckUse();
        RunUntil(task, DeadlineAfter(limit), limit);
    }

    /// <summary>
    /// Throws, once, the end of the app for the oldest fault that no run has thrown and the test has not taken. Its end
    /// of the app then throws nothing. With no such fault, it does nothing.
    /// </summary>
    /// <remarks>The loop stays faulted, as <see cref="TakeFault"/> says.</remarks>
    /// <exception cref="OahuFaultException">The end of the app for a fault: the fault is the inner exception.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called from another thread, or from inside work the test loop is running.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    public void ThrowIfFaulted()
    {
        CheckUse();
        if (Take() is { } fault)
            throw EndOfApp(fault);
    }

    /// <summary>
    /// Takes the oldest fault that no run has thrown and the test has not taken, so that it does not fail the test: its
    /// end of the app then throws nothing.
    /// </summary>
    /// <remarks>
    /// The loop stays faulted: taking the fault does not undo it. A faulted loop delivers nothing more, so sources set
    /// afterwards reach no observer, and nothing is thrown for that. Create a new test loop to go on.
    /// </remarks>
    /// <returns>The fault.</returns>
    /// <exception cref="InvalidOperationException">
    /// No fault is waiting; or called from another thread, or from inside work the test loop is running.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    public Exception TakeFault()
    {
        CheckUse();
        return Take() ?? throw new InvalidOperationException("No fault is waiting to be taken.");
    }

    /// <summary>
    /// Disposes the loop and frees the thread for another test loop. Work still queued is dropped and never runs. Any
    /// thread; disposing again does nothing.
    /// </summary>
    /// <exception cref="OahuFaultException">
    /// A fault was neither thrown nor taken: its end of the app, or for several, one exception whose inner exception is
    /// an <see cref="AggregateException"/> of them. The test loop is disposed all the same.
    /// </exception>
    public void Dispose()
    {
        // Inside work the test loop is running, a throw from here would be caught as a fault of the turn and lost.
        if (IsOnThread && (_running || _loop.IsTurnRunning))
        {
            throw new InvalidOperationException(
                "An Oahu test loop cannot be disposed from inside work it is running, such as an observer in a " +
                "delivery turn. Dispose it from the test itself.");
        }

        Exception[] faults;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _posted.Clear();
            faults = [.. _faults];

            // Thrown from here, so a run on the test's thread that is reaching the end of the app of one of them does
            // not throw it too.
            _taken.AddRange(faults);
            _faults.Clear();

            // Under the lock, so that the dispatcher accepts and drops work only once its loop is disposed: a loop that
            // is still alive never has a turn that was taken and will not run.
            _loop.Dispose();
            Monitor.PulseAll(_gate);
        }

        if (faults is [var fault])
            throw EndOfApp(fault);
        if (faults.Length > 1)
        {
            throw new OahuFaultException(
                "The Oahu test loop was disposed with " + faults.Length + " faults that were neither thrown nor taken. " +
                "The first: " + OahuLoop.Describe(faults[0]),
                new AggregateException(faults));
        }
    }

    // As the loop's own end of the app for the fault.
    private static OahuFaultException EndOfApp(Exception fault) =>
        new("An Oahu fault ended the app: " + OahuLoop.Describe(fault), fault);

    private static long DeadlineAfter(TimeSpan limit) =>
        Environment.TickCount64 + (long)Math.Ceiling(limit.TotalMilliseconds);

    // A task that failed throws its own exception instead. A fault that was waiting to be thrown is the inner
    // exception, so that the timeout does not hide it.
    private static TimeoutException TimedOut(TimeSpan limit, Task? task, Exception? fault, string state)
    {
        if (task is { IsCompleted: true, IsCompletedSuccessfully: false })
            task.GetAwaiter().GetResult();

        return new(
            (task is { IsCompleted: false } ? "The task did not complete" : "The run did not end") + " within " + limit +
            ", and " + state + "." + (fault is null ? "" : " A fault was raised: it is the inner exception."),
            fault);
    }

    private TimeSpan CheckTimeout(TimeSpan? timeout)
    {
        if (timeout is { } value)
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero, nameof(timeout));
        return timeout ?? Timeout;
    }

    private void CheckUse()
    {
        if (!IsOnThread)
        {
            throw new InvalidOperationException(
                "An Oahu test loop is used only on the thread that created it, as a UI thread is. Run asynchronous " +
                "work with RunUntil(Func<Task>) rather than awaiting it in the test.");
        }

        if (_running || _loop.IsTurnRunning)
        {
            throw new InvalidOperationException(
                "An Oahu test loop cannot be used from inside work it is running, such as an observer in a delivery " +
                "turn. Call it from the test itself.");
        }

        bool disposed;
        lock (_gate)
            disposed = _disposed;
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    private Exception? Take()
    {
        lock (_gate)
        {
            if (_faults.Count == 0)
                return null;
            var fault = _faults[0];
            _faults.RemoveAt(0);
            _taken.Add(fault);
            return fault;
        }
    }

    private void RunUntil(Task task, long deadline, TimeSpan limit)
    {
        // The task's own state says when it has completed; the continuation only wakes the wait. Code that awaited the
        // task earlier has usually been posted by then, but not always, so the documentation promises nothing about it.
        using var registration = new CancellationTokenSource();
        task.ContinueWith(
            _ =>
            {
                lock (_gate)
                    Monitor.PulseAll(_gate);
            },
            registration.Token,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        try
        {
            WaitFor(task, deadline, limit);
        }
        finally
        {
            // Detaches the continuation, so that a task that outlives a run that failed does not keep the test loop.
            registration.Cancel();
        }

        task.GetAwaiter().GetResult();
    }

    // Nothing is thrown under the lock here or in RunPosted: a caller's exception filter would run before the lock is
    // released, and could wait for a thread that posts to the test loop.
    private void WaitFor(Task task, long deadline, TimeSpan limit)
    {
        while (true)
        {
            RunPosted(deadline, limit, task);
            bool disposed;
            Exception? fault = null;
            lock (_gate)
            {
                disposed = _disposed;
                if (!disposed)
                {
                    if (_posted.Count > 0)
                        continue;
                    if (task.IsCompleted)
                        return;

                    var remaining = deadline - Environment.TickCount64;
                    if (remaining > 0)
                    {
                        // Clamped, so that any positive timeout works: Monitor.Wait takes no more than int.MaxValue ms.
                        Monitor.Wait(_gate, (int)Math.Min(remaining, int.MaxValue));
                        continue;
                    }

                    fault = _faults.Count > 0 ? _faults[0] : null;
                }
            }

            ObjectDisposedException.ThrowIf(disposed, this);
            throw TimedOut(limit, task, fault, "no work posted to the Oahu test loop was left to run");
        }
    }

    // Runs posted work until none is left. The deadline is checked between pieces of work.
    private void RunPosted(long deadline, TimeSpan limit, Task? task)
    {
        while (true)
        {
            Action? action = null;
            Exception? fault = null;
            bool disposed;
            lock (_gate)
            {
                // When another thread disposed the test loop during the run, the work still queued was dropped.
                disposed = _disposed;
                if (!disposed)
                {
                    if (_posted.Count == 0)
                        return;
                    if (Environment.TickCount64 < deadline)
                        action = _posted.Dequeue();
                    else
                        fault = _faults.Count > 0 ? _faults[0] : null;
                }
            }

            ObjectDisposedException.ThrowIf(disposed, this);
            if (action is null)
            {
                throw TimedOut(
                    limit, task, fault, "work posted to the Oahu test loop was still queued when the time ran out");
            }

            RunOne(action);
        }
    }

    // Runs one piece of work under the test loop's context, as the UI thread runs posted work.
    private void RunOne(Action work)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_host);
        _running = true;
        try
        {
            work();
        }
        catch (OahuFaultException end) when (IsEndOfTakenFault(end))
        {
            // The test took this fault, so its end of the app does not fail the test.
        }
        finally
        {
            _running = false;
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    // Whether the exception is the end of the app for a fault the test took. A fault not taken whose end of the app
    // runs counts as thrown.
    private bool IsEndOfTakenFault(OahuFaultException end)
    {
        // Only this loop's own end of the app: an OahuFaultException the work throws itself, such as one it caught from
        // ThrowIfFaulted, is the work's exception.
        if (end.InnerException is not { } fault || !_loop.IsEndOfApp(end))
            return false;

        lock (_gate)
        {
            var taken = _taken.FindIndex(each => ReferenceEquals(each, fault));
            if (taken >= 0)
            {
                _taken.RemoveAt(taken);
                return true;
            }

            var waiting = _faults.FindIndex(each => ReferenceEquals(each, fault));
            if (waiting >= 0)
                _faults.RemoveAt(waiting);
            return false;
        }
    }

    /// <summary>
    /// The test loop's dispatcher, fault sink and context: work and the code after an <see langword="await"/> are posted
    /// to the test loop, to run on the test's thread when the test runs it.
    /// </summary>
    private sealed class Host(OahuTestLoop owner) : SynchronizationContext, IOahuDispatcher, IOahuFaultSink
    {
        public bool IsOnThread => owner.IsOnThread;

        public bool TryPost(Action action)
        {
            lock (owner._gate)
            {
                if (owner._disposed)
                    return true;
                owner._posted.Enqueue(action);
                Monitor.PulseAll(owner._gate);
                return true;
            }
        }

        public void ReportFault(Exception exception)
        {
            lock (owner._gate)
            {
                if (!owner._disposed)
                    owner._faults.Add(exception);
            }
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            ArgumentNullException.ThrowIfNull(d);
            TryPost(() => d(state));
        }

        public override void Send(SendOrPostCallback d, object? state)
        {
            ArgumentNullException.ThrowIfNull(d);
            if (!owner.IsOnThread)
            {
                throw new NotSupportedException(
                    "An Oahu test loop's context cannot run work for another thread. Post the work instead.");
            }

            // Inside a run the callback is already under the test loop's context. Between runs it is run as posted
            // work is, so that it has the context and cannot run the test loop from inside itself.
            if (owner._running)
                d(state);
            else
                owner.RunOne(() => d(state));
        }

        // A copy must post to the same test loop: the base class returns a plain context, which runs on the pool.
        public override SynchronizationContext CreateCopy() => this;
    }
}

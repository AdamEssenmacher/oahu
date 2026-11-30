using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Testing;

/// <summary>
/// A loop for a unit test: it stands in for the UI thread on the test's own thread, so that a test can run a view
/// model's delivery turns and the work posted to that thread when it chooses, and see the faults they raise.
/// </summary>
/// <remarks>
/// <para>
/// <b>Creating it.</b> Create it on the test's thread, at the start of the test, and dispose it when the test ends,
/// for example with a <see langword="using"/> declaration. It creates the <see cref="OahuLoop"/> of that thread, so the
/// rule of one loop per thread applies: creating a test loop on a thread whose loop is not disposed throws. When that
/// loop is a test loop, the message names the test, file and line that created it, which finds a test that forgot to
/// dispose its loop on a thread another test now uses.
/// </para>
/// <para>
/// <b>Running work.</b> Nothing posted to the test loop's thread runs until the test asks. <see cref="Run()"/> runs the
/// posted work, delivery turns and the code after an <see langword="await"/> alike, in the order it was posted, until
/// none is left. <see cref="Run(Action)"/> runs code first as the UI thread would, then does the same.
/// <see cref="Run(Func{Task}, TimeSpan?)"/> and <see cref="RunUntil(Task, TimeSpan?)"/> run posted work until a task
/// completes, and fail with a <see cref="TimeoutException"/> rather than hang if it does not.
/// </para>
/// <para>
/// <b>Its context.</b> While it runs work, the test loop installs a <see cref="SynchronizationContext"/> of its own,
/// and restores the one the thread had afterwards. So the code after an <see langword="await"/> in that work is posted
/// back to the test loop, and runs on the test's thread the next time the test runs posted work.
/// </para>
/// <para>
/// <b>Faults.</b> A fault ends the app, and in a test it fails the test. When a fault is raised, the loop posts the end
/// of the app to its thread. The test loop runs it like any posted work, so the run that reaches it throws an
/// <see cref="OahuFaultException"/> whose <see cref="Exception.InnerException"/> is the fault. A test that expects a
/// fault catches that exception, or takes the fault with <see cref="TakeFault"/> before the next run, and then that
/// fault's end of the app throws nothing. <see cref="Dispose"/> throws for a fault that was neither thrown nor taken.
/// </para>
/// <para>
/// <b>Threads.</b> The test loop is used only on the thread that created it, as a UI thread is, except
/// <see cref="Dispose"/> and <see cref="IsFaulted"/>, which work on any thread. Work may be posted to it from any
/// thread, as the code after an <see langword="await"/> that completes elsewhere is.
/// </para>
/// </remarks>
public sealed class OahuTestLoop : IDisposable
{
    private static readonly TimeSpan s_defaultTimeout = TimeSpan.FromSeconds(10);

    // The test loop of the calling thread, if it created one: how a new test loop names the one a test left behind.
    [ThreadStatic]
    private static OahuTestLoop? t_current;

    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly string _createdBy;
    private readonly Context _context;
    private readonly Host _host;
    private readonly OahuLoop _loop;

    // Guards _posted, _faults, _taken and _disposed, and is pulsed when work is posted or a task completes.
    private readonly object _gate = new();
    private readonly Queue<Action> _posted = new();

    // Faults raised and not yet thrown or taken, and faults taken whose end of the app has not run yet.
    private readonly List<Exception> _faults = [];
    private readonly List<Exception> _taken = [];

    private bool _disposed;

    /// <summary>Creates the test loop of the calling thread, and with it the thread's <see cref="OahuLoop"/>.</summary>
    /// <remarks>
    /// The three parameters are filled in by the compiler with where the test loop is created. Leave them out: they are
    /// how the message for a test loop that was never disposed names the test that created it.
    /// </remarks>
    /// <param name="createdBy">The member that creates the test loop, usually the test.</param>
    /// <param name="createdInFile">The source file that creates the test loop.</param>
    /// <param name="createdOnLine">The line that creates the test loop.</param>
    /// <exception cref="InvalidOperationException">
    /// The calling thread already has a loop that is not disposed. When it is a test loop, the message names where it
    /// was created.
    /// </exception>
    public OahuTestLoop(
        [CallerMemberName] string createdBy = "",
        [CallerFilePath] string createdInFile = "",
        [CallerLineNumber] int createdOnLine = 0)
    {
        // Checked before the loop is created, so that a test loop left behind is named; any other loop on the thread
        // makes the loop's constructor throw its own message.
        if (t_current is { } earlier && ReferenceEquals(OahuLoop.ForCurrentThread, earlier._loop))
        {
            throw new InvalidOperationException(
                "This thread already has an Oahu test loop that was not disposed. It was created by " +
                earlier._createdBy + ". A thread has at most one loop: dispose each test loop when its test ends, " +
                "for example with a using declaration.");
        }

        _createdBy = createdBy + " at " + createdInFile + ":line " + createdOnLine;
        _context = new Context(this);
        _host = new Host(this);
        _loop = new OahuLoop(_host, _host);
        t_current = this;
    }

    /// <summary>
    /// Whether a fault has been raised on the loop. A faulted loop delivers nothing more. Any thread.
    /// </summary>
    public bool IsFaulted => _loop.IsFaulted;

    /// <summary>The loop the test loop runs. The core's tests use it to queue entries.</summary>
    internal OahuLoop Loop => _loop;

    /// <summary>The dispatcher the loop posts its turns to. The core's tests use it to post work as the loop does.</summary>
    internal IOahuDispatcher Dispatcher => _host;

    /// <summary>
    /// Runs the work posted to the test loop's thread, in the order it was posted, until none is left. Work posted
    /// while it runs, such as a turn queued by an observer or the code after an <see langword="await"/>, runs too.
    /// </summary>
    /// <exception cref="OahuFaultException">
    /// A fault was raised, and its end of the app ran. The fault is the <see cref="Exception.InnerException"/>. The
    /// work posted after it has not run.
    /// </exception>
    /// <exception cref="InvalidOperationException">The caller is not on the thread that created the test loop.</exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    public void Run()
    {
        CheckUsable();
        RunPosted();
    }

    /// <summary>
    /// Runs <paramref name="work"/> on the test loop's thread as the UI thread would, with the test loop's
    /// <see cref="SynchronizationContext"/> installed, then runs the posted work until none is left, as
    /// <see cref="Run()"/> does.
    /// </summary>
    /// <param name="work">The work to run, such as a call to a view model.</param>
    /// <exception cref="OahuFaultException">A fault was raised, and its end of the app ran.</exception>
    /// <exception cref="InvalidOperationException">The caller is not on the thread that created the test loop.</exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    public void Run(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        CheckUsable();
        RunOne(work);
        RunPosted();
    }

    /// <summary>
    /// Starts <paramref name="work"/> on the test loop's thread as the UI thread would, then runs the posted work until
    /// the task it returns has completed and no work is left, as <see cref="RunUntil(Task, TimeSpan?)"/> does.
    /// </summary>
    /// <remarks>
    /// The code after each <see langword="await"/> in <paramref name="work"/> is posted back to the test loop, so it
    /// runs on the test's thread. This is how a test runs a view model's <see langword="async"/> method. A lambda that
    /// returns a task, such as <c>() =&gt; viewModel.SearchAsync()</c>, runs this overload and waits for the task; to start
    /// a task without waiting, use a lambda with a body with <see cref="Run(Action)"/>.
    /// </remarks>
    /// <param name="work">The work to start, such as a call to a view model's <see langword="async"/> method.</param>
    /// <param name="timeout">How long to wait for the task. The default is 10 seconds.</param>
    /// <exception cref="TimeoutException">The task did not complete in time.</exception>
    /// <exception cref="OahuFaultException">A fault was raised, and its end of the app ran.</exception>
    /// <exception cref="InvalidOperationException">The caller is not on the thread that created the test loop.</exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is not positive.</exception>
    public void Run(Func<Task> work, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        CheckTimeout(timeout);
        CheckUsable();
        Task? task = null;
        RunOne(() => task = work());
        RunUntil(task ?? throw new InvalidOperationException("The work returned no task."), timeout);
    }

    /// <summary>
    /// Runs the posted work until <paramref name="task"/> has completed and no work is left. If the task failed or was
    /// cancelled, it then throws what awaiting the task would.
    /// </summary>
    /// <remarks>
    /// Between runs it waits for work to be posted or for the task to complete, and it fails rather than hang when
    /// neither happens in time. Start the task inside <see cref="Run(Action)"/>, so that the code after its
    /// <see langword="await"/>s is posted back to the test loop.
    /// </remarks>
    /// <param name="task">The task to wait for.</param>
    /// <param name="timeout">How long to wait for the task. The default is 10 seconds.</param>
    /// <exception cref="TimeoutException">The task did not complete in time.</exception>
    /// <exception cref="OahuFaultException">A fault was raised, and its end of the app ran.</exception>
    /// <exception cref="InvalidOperationException">The caller is not on the thread that created the test loop.</exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is not positive.</exception>
    public void RunUntil(Task task, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        CheckTimeout(timeout);
        CheckUsable();

        var limit = timeout ?? s_defaultTimeout;
        var deadline = Environment.TickCount64 + (long)Math.Ceiling(limit.TotalMilliseconds);
        if (!task.IsCompleted)
        {
            task.ContinueWith(
                static (_, state) => ((OahuTestLoop)state!).Wake(),
                this,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        while (true)
        {
            RunPosted();
            if (task.IsCompleted)
                break;

            lock (_gate)
            {
                while (_posted.Count == 0 && !task.IsCompleted)
                {
                    var remaining = deadline - Environment.TickCount64;
                    if (remaining <= 0)
                    {
                        throw new TimeoutException(
                            "The task did not complete within " + limit + ". The test loop ran all the work posted " +
                            "to its thread, and none of it completed the task. It may be waiting for something that " +
                            "never happens.");
                    }

                    Monitor.Wait(_gate, TimeSpan.FromMilliseconds(remaining));
                }
            }
        }

        RunPosted();
        task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Takes the oldest fault raised on the loop that has not been thrown or taken yet, so that it does not fail the
    /// test. Its end of the app, when it runs, then throws nothing.
    /// </summary>
    /// <remarks>
    /// A fault raised during a run is thrown by that run, inside the end of the app, before the test can take it. Take
    /// a fault raised outside a run, such as one raised on another thread, before the next run.
    /// </remarks>
    /// <returns>The fault: an <see cref="OahuFaultException"/> for a rule the loop checks, or the exception that broke a
    /// rule, such as one thrown by an observer.</returns>
    /// <exception cref="InvalidOperationException">
    /// No fault is waiting to be taken, or the caller is not on the thread that created the test loop.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    public Exception TakeFault()
    {
        CheckUsable();
        lock (_gate)
        {
            if (_faults.Count == 0)
            {
                throw new InvalidOperationException(
                    "No fault is waiting to be taken: none was raised on the test loop, or each one was thrown or " +
                    "taken already.");
            }

            var fault = _faults[0];
            _faults.RemoveAt(0);
            _taken.Add(fault);
            return fault;
        }
    }

    /// <summary>
    /// Disposes the loop and frees the thread for another loop. The work still posted is dropped and never runs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It may be called on any thread. Afterwards, work posted to the test loop is dropped, and a fault raised on its
    /// loop ends the process, as a fault after a loop is disposed ends the app. Disposing it again does nothing.
    /// </para>
    /// </remarks>
    /// <exception cref="OahuFaultException">
    /// A fault was raised and was neither thrown by a run nor taken. Its <see cref="Exception.InnerException"/> is the
    /// fault, or an <see cref="AggregateException"/> of the faults when there are several. The test loop is disposed all
    /// the same.
    /// </exception>
    public void Dispose()
    {
        Exception[] untaken;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _posted.Clear();
            untaken = [.. _faults];
            _faults.Clear();
            _taken.Clear();
        }

        _loop.Dispose();
        if (ReferenceEquals(t_current, this))
            t_current = null;

        if (untaken.Length == 1)
        {
            throw new OahuFaultException(
                "The test loop was disposed with a fault that was neither thrown nor taken: " + Describe(untaken[0]),
                untaken[0]);
        }

        if (untaken.Length > 1)
        {
            throw new OahuFaultException(
                "The test loop was disposed with " + untaken.Length + " faults that were neither thrown nor taken. " +
                "The first is " + Describe(untaken[0]),
                new AggregateException(untaken));
        }
    }

    // The fault's type and message. A fault whose Message throws is described by its type alone.
    private static string Describe(Exception fault)
    {
        var type = fault.GetType().FullName ?? fault.GetType().Name;
        try
        {
            return type + ": " + fault.Message;
        }
        catch (Exception)
        {
            return type;
        }
    }

    private static void CheckTimeout(TimeSpan? timeout)
    {
        if (timeout is { } value)
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero, nameof(timeout));
    }

    private bool IsOnThread => Environment.CurrentManagedThreadId == _threadId;

    private void CheckUsable()
    {
        if (!IsOnThread)
        {
            throw new InvalidOperationException(
                "An Oahu test loop is used only on the thread that created it, as a UI thread is, and this is another " +
                "thread. A test that awaits outside the test loop may go on on another thread: run asynchronous work " +
                "with Run(Func<Task>) instead.");
        }

        lock (_gate)
            ObjectDisposedException.ThrowIf(_disposed, this);
    }

    // Any thread. False once the test loop is disposed, and the work is dropped.
    private bool Post(Action action)
    {
        lock (_gate)
        {
            if (_disposed)
                return false;
            _posted.Enqueue(action);
            Monitor.PulseAll(_gate);
            return true;
        }
    }

    private void Wake()
    {
        lock (_gate)
            Monitor.PulseAll(_gate);
    }

    private void ReportFault(Exception fault)
    {
        lock (_gate)
            _faults.Add(fault);
    }

    private void RunPosted()
    {
        while (true)
        {
            Action? action;
            lock (_gate)
            {
                if (!_posted.TryDequeue(out action))
                    return;
            }

            RunOne(action);
        }
    }

    // Runs one piece of work under the test loop's context, as the UI thread runs posted work.
    private void RunOne(Action work)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_context);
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
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    // Whether the exception is the end of the app for a fault the test took. The end of the app for a fault not taken
    // counts as thrown, so Dispose does not throw for that fault again.
    private bool IsEndOfTakenFault(OahuFaultException end)
    {
        if (end.InnerException is not { } fault)
            return false;

        lock (_gate)
        {
            var taken = _taken.FindIndex(each => ReferenceEquals(each, fault));
            if (taken >= 0)
            {
                _taken.RemoveAt(taken);
                return true;
            }

            var untaken = _faults.FindIndex(each => ReferenceEquals(each, fault));
            if (untaken >= 0)
                _faults.RemoveAt(untaken);
            return false;
        }
    }

    /// <summary>The dispatcher and fault sink of the test loop's <see cref="OahuLoop"/>.</summary>
    private sealed class Host(OahuTestLoop owner) : IOahuDispatcher, IOahuFaultSink
    {
        public bool IsOnThread => owner.IsOnThread;

        public bool TryPost(Action action) => owner.Post(action);

        public void ReportFault(Exception exception) => owner.ReportFault(exception);
    }

    /// <summary>
    /// The context the test loop installs while it runs work: it posts to the test loop, so the code after an
    /// <see langword="await"/> runs on the test's thread when the test runs posted work.
    /// </summary>
    private sealed class Context(OahuTestLoop owner) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            ArgumentNullException.ThrowIfNull(d);
            owner.Post(() => d(state));
        }

        public override void Send(SendOrPostCallback d, object? state)
        {
            ArgumentNullException.ThrowIfNull(d);
            if (!owner.IsOnThread)
            {
                throw new NotSupportedException(
                    "The Oahu test loop's context cannot send from another thread, because the test's thread runs " +
                    "work only when the test asks. Post the work instead.");
            }

            d(state);
        }

        public override SynchronizationContext CreateCopy() => this;
    }
}

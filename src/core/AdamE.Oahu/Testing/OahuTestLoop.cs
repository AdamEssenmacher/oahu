using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Testing;

/// <summary>
/// A loop for a unit test: it stands in for the UI thread on the test's own thread, so that a test can run a view
/// model's delivery turns and the work posted to that thread when it chooses, and see the faults they raise.
/// </summary>
/// <remarks>
/// <para>
/// <b>Creating it.</b> Create it on the test's thread and dispose it when the test ends. It creates the
/// <see cref="OahuLoop"/> of that thread, so the rule of one loop per thread applies. A test loop that was never
/// disposed is found by the next test loop created on its thread: that one disposes it, frees the thread, and throws
/// once, naming where the forgotten test loop was created. The test loop after that is created as usual.
/// </para>
/// <para>
/// <b>Running work.</b> Nothing posted to the test loop's thread runs until the test asks. <see cref="Run()"/> runs the
/// posted work, delivery turns and the code after an <see langword="await"/> alike, in the order it was posted, until
/// none is left. <see cref="Run(Action)"/> runs code first as the UI thread would, then does the same. Neither waits
/// for a task. <see cref="RunUntil(Task, TimeSpan?)"/> and <see cref="RunUntil(Func{Task}, TimeSpan?)"/> run posted work
/// until a task completes. Each of them fails with a <see cref="TimeoutException"/> rather than hang: when the task
/// does not complete in time, and when posted work keeps posting more for that long.
/// </para>
/// <para>
/// Work the test loop runs cannot run posted work itself: <see cref="Run()"/> and <see cref="RunUntil(Task, TimeSpan?)"/>
/// called from inside it, such as from an observer in a delivery turn, throw. A UI thread runs nothing else inside a
/// delivery turn, so a test loop does not either.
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
/// fault catches that exception, or takes the fault with <see cref="TakeFault"/> or <see cref="TryTakeFault"/>.
/// <see cref="ThrowIfFaulted"/> throws a fault no run has thrown yet, and <see cref="Dispose"/> throws for a fault that
/// was neither thrown nor taken. An exception from <see langword="async"/> <see langword="void"/> work, which ends the
/// app on a UI thread, is treated alike: the run that reaches it throws it, and if none does,
/// <see cref="ThrowIfFaulted"/> or <see cref="Dispose"/> does.
/// </para>
/// <para>
/// <b>Threads.</b> The test loop is used only on the thread that created it, as a UI thread is, except
/// <see cref="Dispose"/> and <see cref="IsFaulted"/>, which work on any thread. Work may be posted to it from any
/// thread, as the code after an <see langword="await"/> that completes elsewhere is.
/// </para>
/// </remarks>
public sealed class OahuTestLoop : IDisposable
{
    // Faults raised on test loops after they were disposed, waiting for the next test loop created on any thread to
    // throw them. Guarded by itself.
    private static readonly List<Exception> s_late = [];

    // The test loop of the calling thread, if it created one: how a new test loop finds the one a test left behind.
    [ThreadStatic]
    private static OahuTestLoop? t_current;

    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly string _createdAt;
    private readonly Context _context;
    private readonly Host _host;
    private readonly OahuLoop _loop;

    // Guards the fields below it, and is pulsed when work is posted or a task completes.
    private readonly object _gate = new();
    private readonly Queue<Action> _posted = new();

    // Faults raised and not yet thrown or taken, and faults taken whose end of the app has not run yet.
    private readonly List<Exception> _faults = [];
    private readonly List<Exception> _taken = [];

    // Exceptions from async void work, posted and not yet thrown by a run or by ThrowIfFaulted.
    private readonly List<ExceptionDispatchInfo> _unthrown = [];

    // The faults Dispose threw, so that the end of the app for one of them is not recorded as a late fault as well.
    private Exception[] _thrownByDispose = [];

    private bool _disposed;

    // Whether the test loop is running work now. The test loop's thread only.
    private bool _running;

    /// <summary>Creates the test loop of the calling thread, and with it the thread's <see cref="OahuLoop"/>.</summary>
    /// <remarks>
    /// The three parameters are filled in by the compiler with where the test loop is created. Leave them out: they are
    /// how a message about this test loop names where it was created. The member is left out of the message when it is
    /// a constructor; created in a field initializer, the member is the field.
    /// </remarks>
    /// <param name="createdBy">The member that creates the test loop, usually the test.</param>
    /// <param name="createdInFile">The source file that creates the test loop.</param>
    /// <param name="createdOnLine">The line that creates the test loop.</param>
    /// <exception cref="InvalidOperationException">
    /// The calling thread has a test loop that was never disposed. This one disposes it, names where it was created,
    /// and carries the faults it had not thrown as the <see cref="Exception.InnerException"/>; the next test loop
    /// created on the thread does not throw for it. Or the thread has an <see cref="OahuLoop"/> that is not disposed and
    /// was not created by a test loop.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// A fault was raised on a test loop, on any thread, after it was disposed. The message names where that test loop
    /// was created, and the <see cref="Exception.InnerException"/> is the fault, or an <see cref="AggregateException"/>
    /// of the faults when there are several. Each such fault is thrown once.
    /// </exception>
    public OahuTestLoop(
        [CallerMemberName] string createdBy = "",
        [CallerFilePath] string createdInFile = "",
        [CallerLineNumber] int createdOnLine = 0)
    {
        ThrowLateFaults();

        // Checked before the loop is created, so that a test loop left behind is named; any other loop on the thread
        // makes the loop's constructor throw its own message.
        if (t_current is { } earlier && ReferenceEquals(OahuLoop.ForCurrentThread, earlier._loop))
        {
            var unthrown = earlier.DisposeCore() is var (faults, exceptions) ? [.. faults, .. exceptions] : (Exception[])[];
            throw new InvalidOperationException(
                "This thread had an Oahu test loop that was not disposed. It was " + earlier._createdAt + ". It is " +
                "disposed now, so the next test loop created on this thread works. Dispose each test loop when its " +
                "test ends, as the documentation of OahuTestLoop shows.",
                unthrown switch
                {
                    [] => null,
                    [var one] => one,
                    _ => new AggregateException(unthrown),
                });
        }

        _createdAt = "created at " + createdInFile + ":line " + createdOnLine +
            (createdBy is "" or ".ctor" or ".cctor" ? "" : ", in " + createdBy);
        _context = new Context(this);
        _host = new Host(this);
        _loop = new OahuLoop(_host, _host)
        {
            // The loop calls this only when it cannot post the end of the app, which for a test loop means it is
            // disposed. Recorded, the fault fails the next test loop created instead of ending the test process.
            EndOnNewThread = RecordLateFault,
        };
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
    /// How long a run may take, and the default timeout of <see cref="RunUntil(Task, TimeSpan?)"/>: 10 seconds. Only
    /// the core's tests change it, to see a run time out quickly.
    /// </summary>
    internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Runs the work posted to the test loop's thread, in the order it was posted, until none is left. Work posted
    /// while it runs, such as a turn queued by an observer or the code after an <see langword="await"/>, runs too. It
    /// does not wait for any task.
    /// </summary>
    /// <remarks>
    /// Posted work that keeps posting more, such as an entry that queues another each time it runs, would keep it
    /// running forever. It fails instead, once it has run for 10 seconds and work is still left.
    /// </remarks>
    /// <exception cref="OahuFaultException">
    /// A fault was raised, and its end of the app ran. The fault is the <see cref="Exception.InnerException"/>. The
    /// work posted after it has not run.
    /// </exception>
    /// <exception cref="TimeoutException">Work was still left after 10 seconds.</exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the thread that created the test loop, or is inside work the test loop is running.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    public void Run()
    {
        CheckCanRun();
        RunPosted(DeadlineAfter(Timeout), Timeout, task: null);
    }

    /// <summary>
    /// Runs <paramref name="work"/> on the test loop's thread as the UI thread would, with the test loop's
    /// <see cref="SynchronizationContext"/> installed, then runs the posted work until none is left, as
    /// <see cref="Run()"/> does. It does not wait for any task.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A lambda that returns a task, such as <c>() =&gt; viewModel.SearchAsync()</c>, binds to this method: the task is
    /// started and discarded, and the run ends when no posted work is left, whether or not the task has completed. To
    /// wait for the task, use <see cref="RunUntil(Func{Task}, TimeSpan?)"/>.
    /// </para>
    /// <para>
    /// An <see langword="async"/> lambda passed here is an <see langword="async"/> <see langword="void"/> method, as an
    /// event handler is. An exception it throws after its first <see langword="await"/> is posted to the test loop, as
    /// it would be to a UI thread, and the run that reaches it throws it, or else <see cref="ThrowIfFaulted"/> or
    /// <see cref="Dispose"/> does.
    /// </para>
    /// </remarks>
    /// <param name="work">The work to run, such as a call to a view model.</param>
    /// <exception cref="OahuFaultException">A fault was raised, and its end of the app ran.</exception>
    /// <exception cref="TimeoutException">Posted work was still left 10 seconds after the run started.</exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the thread that created the test loop, or is inside work the test loop is running.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    public void Run(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        CheckCanRun();
        var deadline = DeadlineAfter(Timeout);
        RunOne(work);
        RunPosted(deadline, Timeout, task: null);
    }

    /// <summary>
    /// Starts <paramref name="work"/> on the test loop's thread as the UI thread would, then runs the posted work until
    /// the task it returns has completed and no work is left, as <see cref="RunUntil(Task, TimeSpan?)"/> does.
    /// </summary>
    /// <remarks>
    /// The code after each <see langword="await"/> in <paramref name="work"/> is posted back to the test loop, so it
    /// runs on the test's thread. This is how a test runs a view model's <see langword="async"/> method.
    /// </remarks>
    /// <param name="work">The work to start, such as a call to a view model's <see langword="async"/> method.</param>
    /// <param name="timeout">How long to wait for the task, from the call. The default is 10 seconds.</param>
    /// <exception cref="TimeoutException">
    /// The task did not complete in time, or it did and posted work was still left when the time ran out.
    /// </exception>
    /// <exception cref="OahuFaultException">A fault was raised, and its end of the app ran.</exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the thread that created the test loop, or is inside work the test loop is running, or
    /// <paramref name="work"/> returned <see langword="null"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is not positive.</exception>
    [SuppressMessage(
        "ApiDesign",
        "RS0026:Do not add multiple public overloads with optional parameters",
        Justification = "The two overloads are added together, and a task and a delegate never bind to the same one.")]
    public void RunUntil(Func<Task> work, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        CheckTimeout(timeout);
        CheckCanRun();
        var limit = timeout ?? Timeout;
        var deadline = DeadlineAfter(limit);
        Task? task = null;
        RunOne(() => task = work());
        WaitFor(task ?? throw new InvalidOperationException("The work returned no task."), deadline, limit);
    }

    /// <summary>
    /// Runs the posted work until <paramref name="task"/> has completed and no work is left. If the task failed or was
    /// cancelled, it then throws what awaiting the task would.
    /// </summary>
    /// <remarks>
    /// Between runs it waits for work to be posted or for the task to complete. It fails rather than hang, both when
    /// neither happens in time and when posted work keeps posting more until the time runs out. Start the task inside
    /// <see cref="Run(Action)"/>, so that the code after its <see langword="await"/>s is posted back to the test loop.
    /// </remarks>
    /// <param name="task">The task to wait for.</param>
    /// <param name="timeout">How long to wait for the task, from the call. The default is 10 seconds.</param>
    /// <exception cref="TimeoutException">
    /// The task did not complete in time, or it did and posted work was still left when the time ran out.
    /// </exception>
    /// <exception cref="OahuFaultException">A fault was raised, and its end of the app ran.</exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the thread that created the test loop, or is inside work the test loop is running.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is not positive.</exception>
    [SuppressMessage(
        "ApiDesign",
        "RS0026:Do not add multiple public overloads with optional parameters",
        Justification = "The two overloads are added together, and a task and a delegate never bind to the same one.")]
    public void RunUntil(Task task, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        CheckTimeout(timeout);
        CheckCanRun();
        var limit = timeout ?? Timeout;
        WaitFor(task, DeadlineAfter(limit), limit);
    }

    /// <summary>
    /// Takes the oldest fault raised on the loop that has not been thrown or taken yet, so that it does not fail the
    /// test. Its end of the app, when it runs, then throws nothing.
    /// </summary>
    /// <remarks>
    /// A fault raised during a run is thrown by that run, inside the end of the app, before the test can take it. Take
    /// a fault raised outside a run, such as one raised on another thread, before the next run. When no fault may be
    /// waiting, use <see cref="TryTakeFault"/>, which does not throw.
    /// </remarks>
    /// <returns>The fault: an <see cref="OahuFaultException"/> for a rule the loop checks, or the exception that broke a
    /// rule, such as one thrown by an observer.</returns>
    /// <exception cref="InvalidOperationException">
    /// No fault is waiting to be taken, or the caller is not on the thread that created the test loop.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    public Exception TakeFault()
    {
        if (TryTakeFault(out var fault))
            return fault;

        throw new InvalidOperationException(
            "No fault is waiting to be taken: none was raised on the test loop, or each one was thrown or taken " +
            "already.");
    }

    /// <summary>
    /// Takes the oldest fault raised on the loop that has not been thrown or taken yet, as <see cref="TakeFault"/>
    /// does, or says that there is none.
    /// </summary>
    /// <param name="fault">The fault taken, or <see langword="null"/> when none was waiting.</param>
    /// <returns>Whether a fault was taken.</returns>
    /// <exception cref="InvalidOperationException">The caller is not on the thread that created the test loop.</exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    public bool TryTakeFault([NotNullWhen(true)] out Exception? fault)
    {
        CheckUsable();
        lock (_gate)
        {
            if (_faults.Count == 0)
            {
                fault = null;
                return false;
            }

            fault = _faults[0];
            _faults.RemoveAt(0);
            _taken.Add(fault);
            return true;
        }
    }

    /// <summary>
    /// Throws the oldest fault that no run has thrown and the test has not taken, as the run that reaches its end of
    /// the app would; or else the oldest exception from <see langword="async"/> <see langword="void"/> work that no run
    /// has thrown. Otherwise it does nothing.
    /// </summary>
    /// <remarks>
    /// Each one is thrown once: afterwards no run throws it, and <see cref="Dispose"/> does not throw for it. It lets a
    /// test check for faults before it ends, where an exception from <see cref="Dispose"/> could replace the test's own
    /// failure, as the documentation of <see cref="Dispose"/> says.
    /// </remarks>
    /// <exception cref="OahuFaultException">
    /// The end of the app for a fault: the fault is the <see cref="Exception.InnerException"/>.
    /// </exception>
    /// <exception cref="Exception">An exception from <see langword="async"/> <see langword="void"/> work, as it was thrown.</exception>
    /// <exception cref="InvalidOperationException">The caller is not on the thread that created the test loop.</exception>
    /// <exception cref="ObjectDisposedException">The test loop is disposed.</exception>
    public void ThrowIfFaulted()
    {
        CheckUsable();
        ExceptionDispatchInfo unthrown;
        lock (_gate)
        {
            if (_faults.Count > 0)
            {
                var fault = _faults[0];
                _faults.RemoveAt(0);
                _taken.Add(fault);
                throw new OahuFaultException("An Oahu fault ended the app: " + Describe(fault), fault);
            }

            if (_unthrown.Count == 0)
                return;
            unthrown = _unthrown[0];
            _unthrown.RemoveAt(0);
        }

        unthrown.Throw();
    }

    /// <summary>
    /// Disposes the loop and frees the thread for another loop. The work still posted is dropped and never runs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It may be called on any thread. Afterwards, work posted to the test loop is dropped. A fault raised on its loop
    /// afterwards does not end the test process, as a fault after a loop is disposed ends an app: the next test loop
    /// created, on any thread, throws it. Disposing it again does nothing.
    /// </para>
    /// <para>
    /// An exception thrown from <see cref="Dispose"/> inside a <see langword="using"/> block replaces an exception
    /// already leaving the block, such as a failed assertion, so the test reports the fault and not its own failure.
    /// To see both, keep the test loop in a field of the test class and dispose it in the class's own
    /// <see cref="IDisposable.Dispose"/>, where the test framework reports both, or call <see cref="ThrowIfFaulted"/>
    /// before the test's assertions.
    /// </para>
    /// </remarks>
    /// <exception cref="OahuFaultException">
    /// A fault was raised and was neither thrown nor taken, or an exception from <see langword="async"/>
    /// <see langword="void"/> work was posted and not thrown. Its <see cref="Exception.InnerException"/> is that
    /// exception, or an <see cref="AggregateException"/> of them when there are several. The test loop is disposed all
    /// the same.
    /// </exception>
    public void Dispose()
    {
        if (DisposeCore() is not var (faults, exceptions))
            return;

        Exception[] unthrown = [.. faults, .. exceptions];
        if (unthrown.Length == 1)
        {
            throw new OahuFaultException(
                (faults.Length == 1
                    ? "The test loop was disposed with a fault that was neither thrown nor taken: "
                    : "The test loop was disposed with an exception from async void work that no run threw: ") +
                Describe(unthrown[0]),
                unthrown[0]);
        }

        if (unthrown.Length > 1)
        {
            throw new OahuFaultException(
                "The test loop was disposed with " + unthrown.Length +
                (exceptions.Length == 0 ? " faults" : " faults and exceptions from async void work") +
                " that were neither thrown nor taken. The first is " + Describe(unthrown[0]),
                new AggregateException(unthrown));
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

    private static long DeadlineAfter(TimeSpan limit) =>
        Environment.TickCount64 + (long)Math.Ceiling(limit.TotalMilliseconds);

    // Throws, once, the faults raised on test loops after they were disposed. Any thread.
    private static void ThrowLateFaults()
    {
        Exception[] late;
        lock (s_late)
        {
            if (s_late.Count == 0)
                return;
            late = [.. s_late];
            s_late.Clear();
        }

        if (late.Length == 1)
            throw late[0];

        throw new OahuFaultException(
            late.Length + " faults were raised on Oahu test loops after they were disposed. The first: " +
            late[0].Message,
            new AggregateException(late));
    }

    private bool IsOnThread => Environment.CurrentManagedThreadId == _threadId;

    private void CheckUsable()
    {
        if (!IsOnThread)
        {
            throw new InvalidOperationException(
                "An Oahu test loop is used only on the thread that created it, as a UI thread is, and this is another " +
                "thread. A test that awaits outside the test loop may go on on another thread: run asynchronous work " +
                "with RunUntil(Func<Task>) instead.");
        }

        lock (_gate)
            ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void CheckCanRun()
    {
        CheckUsable();
        if (_running || _loop.IsTurnRunning)
        {
            throw new InvalidOperationException(
                "An Oahu test loop cannot run posted work from inside work it is running, such as an observer in a " +
                "delivery turn. A UI thread runs nothing else inside a delivery turn, so the test loop does not " +
                "either: what is posted runs after the work running now. Call Run and RunUntil from the test itself.");
        }
    }

    // Disposes the test loop, and returns what it had not thrown: the faults, and the exceptions from async void work.
    // Null when it was disposed already.
    private (Exception[] Faults, Exception[] Exceptions)? DisposeCore()
    {
        Exception[] faults;
        Exception[] exceptions;
        lock (_gate)
        {
            if (_disposed)
                return null;
            _disposed = true;
            _posted.Clear();
            faults = [.. _faults];
            exceptions = [.. _unthrown.Select(each => each.SourceException)];
            _thrownByDispose = faults;
            _faults.Clear();
            _taken.Clear();
            _unthrown.Clear();
        }

        _loop.Dispose();
        if (ReferenceEquals(t_current, this))
            t_current = null;
        return (faults, exceptions);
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

    // Any thread. Posts the exception an async void method posts to its context, and keeps it, so that it is thrown by
    // ThrowIfFaulted or Dispose if no run throws it.
    private void PostException(SendOrPostCallback throwIt, ExceptionDispatchInfo exception)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                RecordLate(
                    "An exception from async void work was posted to an Oahu test loop after it was disposed",
                    exception.SourceException);
                return;
            }

            _unthrown.Add(exception);
        }

        Post(() =>
        {
            // Thrown already by ThrowIfFaulted when it is no longer kept.
            lock (_gate)
            {
                if (!_unthrown.Remove(exception))
                    return;
            }

            throwIt(exception);
        });
    }

    private void Wake()
    {
        lock (_gate)
            Monitor.PulseAll(_gate);
    }

    private void ReportFault(Exception fault)
    {
        lock (_gate)
        {
            // A fault raised after disposal is recorded by RecordLateFault instead.
            if (!_disposed)
                _faults.Add(fault);
        }
    }

    private void RecordLateFault(OahuFaultException end)
    {
        var fault = end.InnerException ?? end;
        lock (_gate)
        {
            if (Array.Exists(_thrownByDispose, each => ReferenceEquals(each, fault)))
                return;
        }

        RecordLate("A fault was raised on an Oahu test loop after it was disposed", fault);
    }

    private void RecordLate(string what, Exception exception)
    {
        var late = new OahuFaultException(
            what + ", so it fails the next test loop created instead. That test loop was " + _createdAt +
            ". The fault: " + Describe(exception),
            exception);
        lock (s_late)
            s_late.Add(late);
    }

    private void WaitFor(Task task, long deadline, TimeSpan limit)
    {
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
            RunPosted(deadline, limit, task);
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

        RunPosted(deadline, limit, task);
        task.GetAwaiter().GetResult();
    }

    // Runs posted work until none is left, and fails if work is still left when the deadline passes.
    private void RunPosted(long deadline, TimeSpan limit, Task? task)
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
            if (Environment.TickCount64 < deadline)
                continue;

            lock (_gate)
            {
                if (_posted.Count == 0)
                    return;
            }

            throw new TimeoutException(task is { IsCompleted: false }
                ? "The task did not complete within " + limit + ". The test loop was still running work posted to " +
                  "its thread when the time ran out: something may post work forever, such as a loop of " +
                  "await Task.Yield(), or an observer that changes what it observes on every delivery."
                : "The work posted to the test loop's thread did not run out within " + limit + ": each time the " +
                  "test loop ran it, more was posted. Something may post work forever, such as a loop of " +
                  "await Task.Yield(), or an observer that changes what it observes on every delivery.");
        }
    }

    // Runs one piece of work under the test loop's context, as the UI thread runs posted work.
    private void RunOne(Action work)
    {
        var previous = SynchronizationContext.Current;
        var wasRunning = _running;
        SynchronizationContext.SetSynchronizationContext(_context);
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
            _running = wasRunning;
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

            // An async void method posts the exception that leaves it to its context with this state, to be thrown on
            // the context's thread, where on a UI thread it ends the app.
            if (state is ExceptionDispatchInfo exception)
                owner.PostException(d, exception);
            else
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

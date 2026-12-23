using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Blazor;

/// <summary>
/// The dispatcher, failure sink and fault sink of the loop of the browser's thread. Created on that thread, by
/// <see cref="OahuScreens"/>, and kept for the life of the page.
/// </summary>
/// <remarks>
/// <para>
/// The queued actions wait here, and the host itself is the one work item it queues on the .NET thread pool: a
/// <b>drain</b>, which runs the actions that were queued when it started. At most one drain is scheduled at a time. An
/// action posted while a drain runs schedules the next one and waits for it.
/// </para>
/// <para>
/// A drain ends with the actions given to <see cref="TryRunAfterDrain"/>, once all of its posted actions have run. The
/// components' renders are run there, so that a render reads what the whole drain settled on. They run in the order the
/// components were created, so an ancestor renders before its descendants, and can remove one that has nothing to show.
/// After them, a mount view that was removed gives back its use of the view model.
/// </para>
/// <para>
/// On single-threaded WebAssembly the pool has no thread of its own. Queuing a work item asks the browser for a later
/// task of its event loop, and the pool runs its work items there, on the one thread. The pool runs several work items
/// in one such task while its time slice lasts, so a drain that a drain scheduled is a later work item, and not always
/// a later task. Blazor's own dispatcher cannot take the pool's place: on WebAssembly its <c>InvokeAsync</c> runs the
/// action inside the call.
/// </para>
/// </remarks>
internal sealed class BlazorMainThreadHost : IOahuDispatcher, IOahuFaultSink, IOahuFailureSink, IThreadPoolWorkItem
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly Action<OahuFailure> _onFailure;
    private readonly Action<Exception>? _onFault;
    private readonly Action<Exception> _endProcess;
    private readonly Action<string> _failFast;
    private readonly Func<IThreadPoolWorkItem, bool> _schedule;

    // A browser has one thread, and the lock is then free. IOahuDispatcher asks for a post from any thread to be safe,
    // and the tests post from others.
    private readonly Lock _lock = new();

    // The queued actions, and whether a drain that has not started is scheduled for them. Under _lock.
    private readonly Queue<Action> _actions = new();
    private bool _drainScheduled;

    // What runs at the end of a drain, and whether one is running its posted actions, so that its end is still to come.
    // Under _lock.
    private readonly List<(long Order, Action Action)> _afterDrain = [];
    private bool _draining;

    internal BlazorMainThreadHost(OahuHostOptions? options)
        : this(options, OahuLoop.EndProcess, Environment.FailFast)
    {
    }

    /// <summary>
    /// Creates the host on the loop's thread, with the call that ends the process after a fault, and the fail-fast that
    /// ends it when a fault handler throws.
    /// </summary>
    /// <remarks>
    /// Only a test passes calls that return, or a <paramref name="schedule"/> in place of the thread pool's queue. It
    /// must run the work item later, on the loop's thread, and never inside the call; false says it refused it.
    /// </remarks>
    internal BlazorMainThreadHost(
        OahuHostOptions? options,
        Action<Exception> endProcess,
        Action<string> failFast,
        Func<IThreadPoolWorkItem, bool>? schedule = null)
    {
        _onFailure = options?.OnFailure ?? LogFailure;
        _onFault = options?.OnFault;
        _endProcess = endProcess;
        _failFast = failFast;
        _schedule = schedule ?? (static drain => ThreadPool.UnsafeQueueUserWorkItem(drain, preferLocal: false));
    }

    public bool IsOnThread => Environment.CurrentManagedThreadId == _threadId;

    /// <summary>Whether a posted action is queued, or a drain is running its posted actions.</summary>
    /// <remarks>
    /// An Oahu source that has changed and not yet delivered has its delivery in the loop's queue, and the loop then has
    /// a turn posted or running. So while this is false, no change of an Oahu source is undelivered. A
    /// state that is not Oahu's own and delivers by other means than this loop is not covered.
    /// </remarks>
    internal bool HasPostedWork
    {
        get
        {
            lock (_lock)
                return _draining || _actions.Count > 0;
        }
    }

    /// <remarks>
    /// False, or an exception, only when the pool does not take the drain the action needs: the action is then not
    /// queued and never runs. A page that goes away does not tell the host, so the host never stops taking work by
    /// itself.
    /// </remarks>
    public bool TryPost(Action action)
    {
        lock (_lock)
        {
            // Scheduled before the action is queued, so a refusal leaves nothing to take back. The drain needs the
            // lock, so it cannot start before the action is queued.
            if (!TryScheduleDrain())
                return false;
            _actions.Enqueue(action);
            return true;
        }
    }

    /// <summary>
    /// Runs the action at the end of the drain that is running, after the last of its posted actions, or, outside a
    /// drain, at the end of the next one. An action given by one that runs at a drain's end waits for the next drain.
    /// </summary>
    /// <param name="order">Its place at that end: lower first, and in the order given among equals.</param>
    /// <param name="action">What to run.</param>
    /// <returns>
    /// False, or an exception, only when the pool does not take the drain the action needs, as for
    /// <see cref="TryPost"/>. While a drain runs its posted actions, the action is always taken.
    /// </returns>
    internal bool TryRunAfterDrain(long order, Action action)
    {
        lock (_lock)
        {
            if (!_draining && !TryScheduleDrain())
                return false;
            _afterDrain.Add((order, action));
            return true;
        }
    }

    // Under _lock.
    private bool TryScheduleDrain() => _drainScheduled || (_drainScheduled = _schedule(this));

    // One drain. The pool calls it.
    void IThreadPoolWorkItem.Execute()
    {
        int batch;
        lock (_lock)
        {
            _drainScheduled = false;
            _draining = true;
            batch = _actions.Count;
        }

        for (; batch > 0; batch--)
        {
            Action action;
            lock (_lock)
                action = _actions.Dequeue();
            Run(action);
        }

        (long Order, Action Action)[] ending;
        lock (_lock)
        {
            _draining = false;
            // The sort is stable.
            ending = [.. _afterDrain.OrderBy(static entry => entry.Order)];
            _afterDrain.Clear();
        }

        foreach (var (_, action) in ending)
            Run(action);
    }

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception fault)
        {
            EndAfterThrow(fault);
        }
    }

    // What the handler throws is a fault, as the core says.
    public void ReportFailure(OahuFailure failure) => _onFailure(failure);

    /// <summary>
    /// Reports a failure of a disposal that the core did not run. As the loop does, it ends the app if the handler
    /// throws.
    /// </summary>
    internal void ReportCleanupFailure(OahuFailure failure)
    {
        try
        {
            ReportFailure(failure);
        }
        catch (Exception fault)
        {
            EndAfterThrow(fault);
        }
    }

    // The log is written whether or not the app has a handler, and first, so that a handler that throws does not lose
    // it: the page stays after the runtime ends, and standard error is the one sign of it that the host can give. If
    // the handler throws, the loop ends the process itself, naming what it threw.
    public void HandleFatalFault(Exception cause)
    {
        LogFault(cause);
        _onFault?.Invoke(cause);
        _endProcess(cause);
    }

    // The defaults call no virtual member of the exception, which can be the app's code and could throw, block, or
    // raise another fault inside the failure or fault path, and format no stack trace, whose text reads the UI culture.
    // They write where a failure came from, the types of the exception and of its inner exceptions, and the message of
    // an exception of Oahu's own, which Oahu wrote, as every host's defaults do.
    // A failure goes to standard output: a Blazor page shows its error UI for a line on standard error, and a failure is
    // something the app survives.
    internal static void LogFailure(OahuFailure failure) =>
        Console.Out.WriteLine(OahuExceptionDescription.DescribeFailure(failure));

    internal static void LogFault(Exception cause) =>
        Console.Error.WriteLine("An Oahu fault ends the app: " + OahuExceptionDescription.Describe(cause));

    // A backstop for an action that throws. The loop's actions catch what the code they run throws and raise it as a
    // fault, and a component's give it to Blazor, so this is reached only through a defect of the core's or the host's.
    // It is kept because the fault sink would not see an exception that leaves a work item, and the rest of the batch
    // would never run. It does what the loop does with a fault: the fault sink has it, and if the sink throws, the
    // process ends with a fail-fast that names the fault's type and what the sink threw.
    private void EndAfterThrow(Exception fault)
    {
        try
        {
            HandleFatalFault(fault);
        }
        catch (Exception sinkFailure)
        {
            _failFast(
                "An Oahu fault ended the app: " + OahuExceptionDescription.TypeName(fault) + ". The fault sink threw " +
                OahuExceptionDescription.TypeName(sinkFailure) +
                " as it handled it.");
        }
    }
}

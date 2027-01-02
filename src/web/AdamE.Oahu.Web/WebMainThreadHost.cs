using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Web;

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
/// On single-threaded WebAssembly the pool has no thread of its own. Queuing a work item asks the browser for a later
/// task of its event loop, and the pool runs its work items there, on the one thread. The pool runs several work items
/// in one such task while its time slice lasts, so a drain that a drain scheduled is a later work item, and not always
/// a later task. No call the page makes into .NET runs a work item before it returns, so nothing of the loop's runs
/// inside the call that posted it.
/// </para>
/// </remarks>
internal sealed class WebMainThreadHost : IOahuDispatcher, IOahuFaultSink, IOahuFailureSink, IThreadPoolWorkItem
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly Action<OahuFailure> _onFailure;
    private readonly Action<Exception>? _onFault;
    private readonly IOahuPage _page;
    private readonly Action<Exception> _endProcess;
    private readonly Action<string> _failFast;
    private readonly Func<IThreadPoolWorkItem, bool> _schedule;

    // A browser has one thread, and the lock is then free. IOahuDispatcher asks for a post from any thread to be safe,
    // and the tests post from others.
    private readonly Lock _lock = new();

    // The queued actions, and whether a drain that has not started is scheduled for them. Under _lock.
    private readonly Queue<Action> _actions = new();
    private bool _drainScheduled;

    internal WebMainThreadHost(OahuHostOptions? options, IOahuPage page)
        : this(options, page, OahuLoop.EndProcess, Environment.FailFast)
    {
    }

    /// <summary>
    /// Creates the host on the loop's thread, with the page it tells of a fault, the call that ends the process after
    /// a fault, and the fail-fast that ends it when a fault handler throws.
    /// </summary>
    /// <remarks>
    /// Only a test passes calls that return, or a <paramref name="schedule"/> in place of the thread pool's queue. It
    /// must run the work item later, on the loop's thread, and never inside the call; false says it refused it.
    /// </remarks>
    internal WebMainThreadHost(
        OahuHostOptions? options,
        IOahuPage page,
        Action<Exception> endProcess,
        Action<string> failFast,
        Func<IThreadPoolWorkItem, bool>? schedule = null)
    {
        _onFailure = options?.OnFailure ?? LogFailure;
        _onFault = options?.OnFault;
        _page = page;
        _endProcess = endProcess;
        _failFast = failFast;
        _schedule = schedule ?? (static drain => ThreadPool.UnsafeQueueUserWorkItem(drain, preferLocal: false));
    }

    public bool IsOnThread => Environment.CurrentManagedThreadId == _threadId;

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
            if (!_drainScheduled && !(_drainScheduled = _schedule(this)))
                return false;
            _actions.Enqueue(action);
            return true;
        }
    }

    // One drain. The pool calls it.
    void IThreadPoolWorkItem.Execute()
    {
        int batch;
        lock (_lock)
        {
            _drainScheduled = false;
            batch = _actions.Count;
        }

        for (; batch > 0; batch--)
        {
            Action action;
            lock (_lock)
                action = _actions.Dequeue();
            try
            {
                action();
            }
            catch (Exception fault)
            {
                EndAfterThrow(fault);
            }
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
    // it. The page, which stays after the runtime ends, is told next, before the app's handler, so that it is told
    // also when the handler throws. If the handler throws, the loop ends the process itself, naming what it threw.
    public void HandleFatalFault(Exception cause)
    {
        LogFault(cause);
        TellPage(_page);
        _onFault?.Invoke(cause);
        _endProcess(cause);
    }

    /// <summary>
    /// Tells the page that the runtime ends now, so that its host stops calling .NET and says that the app has ended.
    /// Never throws: the app ends whatever the page does.
    /// </summary>
    internal static void TellPage(IOahuPage page)
    {
        try
        {
            page.End();
        }
        catch (Exception)
        {
            // The page has not started its side, is of a version without the function, or threw from it. Its ports
            // then learn of the end from the first call that .NET does not answer.
        }
    }

    // The defaults call no virtual member of the exception, which can be the app's code and could throw, block, or
    // raise another fault inside the failure or fault path, and format no stack trace, whose text reads the UI culture.
    // They write where a failure came from, the types of the exception and of its inner exceptions, and the message of
    // an exception of Oahu's own, which Oahu wrote, as every host's defaults do. A failure goes to standard output,
    // which a browser shows as a plain log: it is something the app survives. A fault goes to standard error.
    internal static void LogFailure(OahuFailure failure) =>
        Console.Out.WriteLine(OahuExceptionDescription.DescribeFailure(failure));

    internal static void LogFault(Exception cause) =>
        Console.Error.WriteLine("An Oahu fault ends the app: " + OahuExceptionDescription.Describe(cause));

    // A backstop for an action that throws. The loop's actions catch what the code they run throws and raise it as a
    // fault, so this is reached only through a defect of the core's or the host's. It is kept because the fault sink
    // would not see an exception that leaves a work item, and the rest of the batch would never run. It does what the
    // loop does with a fault: the fault sink has it, and if the sink throws, the process ends with a fail-fast that
    // names the fault's type and what the sink threw.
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

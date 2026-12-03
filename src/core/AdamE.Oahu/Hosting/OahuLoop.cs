using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace AdamE.Oahu.Hosting;

/// <summary>
/// The loop of one thread: it holds the queue of work that sources hand it, and runs that work in delivery turns on
/// its thread, never during the call that queued it. In an app the thread is the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// <b>One loop per thread.</b> A loop belongs to the thread it is created on, and a thread has at most one loop at a
/// time. A host creates the loop on the thread its <see cref="IOahuDispatcher"/> serves, before anything on that thread
/// needs one, and keeps it for as long as the thread runs Oahu code: in an app, for the life of the app. Creating a
/// second loop on a thread whose loop is not disposed throws. Disposing a loop frees its thread for another, which is
/// how a test creates and discards many loops on one thread. There is no loop shared by the process: a source binds
/// to a loop at its first subscribe, or its first change, on a thread that has one, and never to another.
/// </para>
/// <para>
/// <b>Delivery turns.</b> A delivery turn is one drain of the loop's queue: it runs the queued entries in the order
/// they were queued, until the queue is empty, so an entry queued during a turn runs in that same turn. When the queue
/// goes from empty to holding work, the loop posts a turn to its thread through <see cref="IOahuDispatcher.TryPost"/>;
/// at most one posted turn is pending at a time, and it runs in a later pass of the thread's run loop. Code on the
/// loop's thread inside Oahu can also run a turn at once, without waiting for the posted one, which then finds the
/// queue empty and does nothing. Only one turn runs at a time: asking for a turn while one is running only lets the
/// running one finish the queue. Posted work runs the same way, as a run of its own, so asking for a turn while it runs
/// does the same. The entries queued at the start of a round run in that round. A loop still taking work after 100
/// rounds faults if another entry is pending. A turn can deliver at most 1,000,000 values to observers across all
/// sources and rounds. On the next attempted delivery, the loop skips that observer and drops the remaining work.
/// It reports a delivery-limit fault unless it has already been disposed or stopped because the dispatcher refused
/// work. This limit also applies to a burst queued before the turn starts.
/// </para>
/// <para>
/// During a turn, <see cref="KeyedListSource{T}"/> instances on this loop share an allowance of 1,000,000 new
/// operations queued for observers. It applies throughout the drain and while a built-in source's synchronous
/// replay callback is running before the drain. Each operation counts once when queued. Operations queued before
/// the turn or directly by posted work before the drain use none of this allowance. A valid batch that would exceed
/// the limit still changes the rows.
/// The source skips queuing that batch, and the loop reports a fault and drops its remaining deliveries.
/// </para>
/// <para>
/// <b>Stopping.</b> A dispatcher that refuses a delivery turn or other posted work, by returning
/// <see langword="false"/> from <see cref="IOahuDispatcher.TryPost"/> or throwing from it, has stopped taking work, as
/// a UI thread does while an app shuts down. The loop then stops: it drops its queue and takes no more work, as if it
/// were disposed. That is not a fault, and nothing is reported. A stopped loop stays its thread's loop until it is
/// disposed.
/// </para>
/// <para>
/// <b>Faults.</b> A fault is a broken rule of the seam, and it ends the app. An entry that throws is a fault, and the
/// turn goes on with the next entry. Other work posted to the loop's thread that throws is a fault too. Asking for a
/// turn off the loop's thread is a fault that also throws an <see cref="OahuFaultException"/> to the caller, and the
/// sources keep the same rule for their own use. A dispatcher that runs a delivery turn or posted work before
/// <see cref="IOahuDispatcher.TryPost"/> returns on its own thread, or off its thread, is a fault too, and the turn or
/// the work does not run. The limits on delivery turns can also raise faults as described above.
/// The loop reports each fault once to its <see cref="IOahuFaultSink"/>, on the thread where it was raised, and then
/// posts the end of the app to its thread: an action that throws an <see cref="OahuFaultException"/> whose
/// <see cref="Exception.InnerException"/> is the fault, with that exception's stack trace untouched. If the sink
/// throws, the inner exception is an <see cref="AggregateException"/> of the fault and what the sink threw, and the
/// end of the app is posted all the same. A running turn does not catch the end of the app as a new fault: if an
/// entry pumps a nested run loop, such as a modal dialog, and the end of the app runs and throws there, it goes on out
/// of the turn.
/// </para>
/// <para>
/// If the end of the app cannot be posted, because the dispatcher refuses it, throws, or runs it inside
/// <see cref="IOahuDispatcher.TryPost"/>, the loop ends the process from a new foreground thread: it raises
/// <see cref="AppDomain.UnhandledException"/> with the end of the app, through
/// <see cref="ExceptionHandling.RaiseAppDomainUnhandledExceptionEvent(object)"/>, so that crash reporters see Oahu's
/// message, and then calls <see cref="Environment.FailFast(string, Exception)"/>, even if raising the event threw. An
/// app's own <see cref="ExceptionHandling.SetUnhandledExceptionHandler"/> cannot keep the process running there. If
/// that thread cannot be started, the loop calls <see cref="Environment.FailFast(string, Exception)"/> at once. So a
/// fault on a loop that has stopped, as it does while an app shuts down, still ends the process.
/// </para>
/// <para>
/// A turn that faults at any delivery limit drops its remaining entries. For other faults, the running turn
/// continues with the entries already queued. Afterwards the faulted loop takes no more work and runs no more turns.
/// This holds even if the platform marks the end of the app as handled.
/// </para>
/// <para>
/// <b>Threads.</b> Create the loop on its thread. Any thread can dispose it, check the thread, post work, report a
/// fault, or inspect a diagnostic with <see cref="GetFirstFault"/> and <see cref="IsFirstFaultDiagnostic"/>. All
/// other operations run on the loop's thread. When posting work or reporting a fault from another thread, the loop
/// calls the dispatcher's <see cref="IOahuDispatcher.IsOnThread"/> and <see cref="IOahuDispatcher.TryPost"/> and the
/// sink's <see cref="IOahuFaultSink.ReportFault"/> as needed. If it cannot post the end of the app, it starts a
/// thread to end the process. The loop takes no lock of its own on these paths.
/// </para>
/// <para>
/// The loop installs no <see cref="SynchronizationContext"/>. Where code after an <see langword="await"/> resumes is
/// decided by the context the thread has, which the host must provide, as <see cref="IOahuDispatcher"/> says.
/// </para>
/// </remarks>
public sealed class OahuLoop : IDisposable
{
    private const string DrainedOffThreadMessage =
        "An Oahu loop was asked to run a delivery turn off its thread. Only code on the loop's thread can run one.";

    private const string PostedTurnOffThreadMessage =
        "The dispatcher ran an Oahu delivery turn off the loop's thread. IOahuDispatcher.TryPost must run each " +
        "action on the dispatcher's thread.";

    private const string PostedTurnRanInsideTryPostMessage =
        "The dispatcher ran an Oahu delivery turn before IOahuDispatcher.TryPost returned. TryPost must always queue " +
        "the action for a later pass of the run loop, even when it is called on the dispatcher's thread. The usual " +
        "cause is a platform API that runs the action at once when called on the UI thread, such as MAUI's " +
        "MainThread.BeginInvokeOnMainThread or Android's Activity.RunOnUiThread.";

    private const string PostedWorkOffThreadMessage =
        "The dispatcher ran work posted to an Oahu loop off the loop's thread. IOahuDispatcher.TryPost must run each " +
        "action on the dispatcher's thread.";

    private const string PostedWorkRanInsideTryPostMessage =
        "The dispatcher ran work posted to an Oahu loop before IOahuDispatcher.TryPost returned. TryPost must always " +
        "queue the action for a later pass of the run loop, even when it is called on the dispatcher's thread. The " +
        "usual cause is a platform API that runs the action at once when called on the UI thread, such as MAUI's " +
        "MainThread.BeginInvokeOnMainThread or Android's Activity.RunOnUiThread.";

    private const string LastResortThreadName = "Oahu fault";

    // The bits of _state. Any bit set means the loop takes no more work and runs no more turns.
    private const int Stopped = 1;
    private const int Faulted = 2;
    private const int Disposed = 4;

    private const int MaxDeliveryRounds = 100;
    private const int MaxObserverDeliveries = 1_000_000;
    private const int MaxQueuedKeyedListOperations = 1_000_000;

    // The values of the entries in _reported: a fault, or an end of the app this loop made, which counts as reported
    // too. Static objects, so that a reported exception does not keep a loop alive.
    private static readonly object s_reportedMark = new();
    private static readonly object s_endOfAppMark = new();

    // The loop of the calling thread, if it has one. It may be a loop disposed from another thread, which
    // ForCurrentThread and the constructor treat as none.
    [ThreadStatic]
    private static OahuLoop? t_current;

    // A lookup under a source lock can unregister a disposed loop before the owner can release its inputs.
    // Keep weak keys so a thread does not keep an otherwise abandoned loop alive.
    [ThreadStatic]
    private static ConditionalWeakTable<OahuLoop, object?>? t_pendingTeardown;

    // Binding callbacks and a dispatcher's TryPost can reenter the loop or create a replacement. The outermost
    // protected operation posts any needed cleanup retries when it exits.
    [ThreadStatic]
    private static int t_teardownDeferrals;

    // Requests from callbacks that a nested pump has already consumed, on this owner thread.
    [ThreadStatic]
    private static TeardownRequests? t_deferredTeardown;

    // Preserve newly created replacements as candidates after worker disposal.
    [ThreadStatic]
    private static List<OahuLoop>? t_newReplacementTeardown;

    private static readonly Action s_retryReplacementTeardown = static () => { };

    // The dispatcher's thread check and posting code can call back into Oahu during construction.
    [ThreadStatic]
    private static bool t_creatingLoop;

    // Fault sinks and dispatchers can call back into Oahu. Keep input disposal, which can pump a posted end of the
    // app, outside every fault-reporting frame on this thread.
    [ThreadStatic]
    private static int t_reportingFaults;

    private readonly IOahuDispatcher _dispatcher;
    private readonly IOahuFaultSink _faultSink;

    // The faults already reported, so that a fault is reported once however many times it is raised. Weak, so that
    // reported exceptions other than the first are not kept alive. Safe to use from any thread.
    private readonly ConditionalWeakTable<Exception, object> _reported = new();

    // The entries waiting for a turn. Its array is reused, so queuing allocates nothing once it has grown. The loop's
    // thread only.
    private readonly Queue<IOahuLoopEntry> _queue = new();

    // Posted actions the dispatcher reached while a run was in progress, such as in a nested run loop an entry pumps.
    // They are posted again, in order, when that run ends. The loop's thread only.
    private readonly Queue<Action> _waiting = new();

    // Active watches of custom state inputs, weak so the loop does not keep a whole abandoned graph alive.
    // Only the loop's thread manages these or runs their release code.
    private ConditionalWeakTable<Action, object?>? _releaseOnEnd;
    private bool _releasingInputs;

    // Cached, so that posting a turn allocates no delegate.
    private readonly Action _postedTurn;

    // Stopped, Faulted and Disposed. Read and written on any thread, with Volatile and Interlocked.
    private int _state;

    // Diagnostics carry this identity so that keeping one does not keep its issuing loop alive.
    private readonly object _diagnosticOrigin = new();

    // The cause is published before formatting or host callbacks. Its completed report can arrive after another's.
    private Exception? _firstCause;
    private OahuFaultException? _firstEnd;

    // Read and written on the loop's thread only. _turnRunning is true while a run, of a turn or of posted work, is in
    // progress.
    private bool _turnPosted;
    private bool _turnRunning;
    private bool _countKeyedListOperations;
    private int _observerDeliveries;
    private int _queuedKeyedListOperations;
    private bool _posting;

    // How many native calls are in progress on the loop's thread, in either direction: a call the native side makes
    // into an exporter, and a message an exporter is handing to the native side.
    private int _nativeCalls;

    /// <summary>Creates the loop of the calling thread.</summary>
    /// <remarks>
    /// <para>
    /// Call it on the thread <paramref name="dispatcher"/> serves. The loop belongs to that thread, and is the
    /// thread's loop until it is disposed. A loop on this thread that was disposed, even from another thread, no longer
    /// counts. If the old loop still has custom input watches, the replacement asks its dispatcher to release
    /// them on a later pass. Binding, posting a turn, and running a turn defer the request until the operation
    /// exits. The dispatcher can service the request even if the replacement has been disposed.
    /// </para>
    /// <para>
    /// The loop calls <paramref name="dispatcher"/> and <paramref name="faultSink"/> as their documentation says, and
    /// keeps them for its lifetime. One object may implement both.
    /// </para>
    /// </remarks>
    /// <param name="dispatcher">The thread the loop serves, and where it posts its turns and the end of the app.</param>
    /// <param name="faultSink">Where the loop reports faults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="dispatcher"/> or <paramref name="faultSink"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The calling thread already has a loop that is not disposed, is already creating one, or is not the thread
    /// <paramref name="dispatcher"/> serves.
    /// </exception>
    public OahuLoop(IOahuDispatcher dispatcher, IOahuFaultSink faultSink)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(faultSink);

        if (t_creatingLoop || ForCurrentThread is not null)
        {
            throw new InvalidOperationException(
                "This thread already has an Oahu loop or is creating one. A thread has at most one loop: dispose it " +
                "before creating another.");
        }

        t_creatingLoop = true;
        try
        {
            using var teardown = DeferTeardown();
            if (!dispatcher.IsOnThread)
            {
                throw new InvalidOperationException(
                    "An Oahu loop must be created on the thread its dispatcher serves, and the dispatcher's IsOnThread " +
                    "is false on this thread.");
            }

            _dispatcher = dispatcher;
            _faultSink = faultSink;
            _postedTurn = RunPostedTurn;
            t_current = this;
            // An outer operation can register a release after this loop has already been unregistered.
            if (t_teardownDeferrals > 1 || (t_pendingTeardown is { } pending && pending.Any()))
                AddReplacementTeardownCandidate();
        }
        finally
        {
            t_creatingLoop = false;
        }
    }

    /// <summary>
    /// The loop of the calling thread, or <see langword="null"/> when the thread has none. A loop that was disposed,
    /// even from another thread, is none, and its registration is cleared. A stopped or faulted loop that is not
    /// disposed is still the thread's loop, and drops what it is given.
    /// </summary>
    internal static OahuLoop? ForCurrentThread
    {
        get
        {
            var loop = t_current;
            if (loop is null || !loop.Is(Disposed))
                return loop;

            loop.Unregister();
            return null;
        }
    }

    /// <summary>
    /// Returns a diagnostic for the first fault raised on this loop, or <see langword="null"/> while the loop has
    /// never faulted. Any thread.
    /// </summary>
    /// <remarks>
    /// The inner exception is the original cause while the report is in progress. Once reporting has completed,
    /// the diagnostic includes the end-of-app message, any failure of the fault sink, and any failure to post the
    /// termination action. Each call returns a fresh exception for the caller. Inspecting it leaves the fault and its
    /// posted termination action untouched.
    /// </remarks>
    public OahuFaultException? GetFirstFault()
    {
        if (!Is(Faulted))
            return null;

        var end = Volatile.Read(ref _firstEnd);
        return new OahuFaultException(
            end?.Message ?? "An Oahu fault ended the app while its report was in progress.",
            end?.InnerException ?? Volatile.Read(ref _firstCause)!)
        {
            DiagnosticOrigin = _diagnosticOrigin,
        };
    }

    /// <summary>Whether <paramref name="fault"/> was returned by this loop's <see cref="GetFirstFault"/>. Any thread.</summary>
    public bool IsFirstFaultDiagnostic(OahuFaultException? fault) =>
        ReferenceEquals(fault?.DiagnosticOrigin, _diagnosticOrigin);

    /// <summary>Whether the caller is on the loop's thread. Any thread.</summary>
    internal bool IsOnThread => _dispatcher.IsOnThread;

    /// <summary>
    /// Whether a run of this loop is in progress now: a delivery turn, or posted work and the entries it queues. The
    /// loop's thread only.
    /// </summary>
    internal bool IsTurnRunning => _turnRunning;

    // On the loop's thread only. Sources stop their current entry when either count exceeds its allowance.
    internal bool DeliveryLimitExceeded { get; private set; }

    internal bool TryBeginObserverDelivery()
    {
        // An immediate replay during Subscribe counts only if it happens inside a turn.
        if (!_turnRunning)
            return true;
        if (DeliveryLimitExceeded)
            return false;
        if (_observerDeliveries < MaxObserverDeliveries)
        {
            _observerDeliveries++;
            return true;
        }
        StopForDeliveryLimit(FormattableString.Invariant(
            $"The delivery turn exceeded the limit of {MaxObserverDeliveries:N0} observer deliveries."));
        return false;
    }

    // Called after TryBeginObserverDelivery succeeds. An observer exception faults the loop, and subsequent
    // deliveries follow the turn's usual rules. Only this loop's end of the app goes out through the callback.
    internal void NotifyObserver<T>(IObserver<T> observer, T value)
    {
        // A replay callback reached by posted work, or inside a native call, spends the same allowance as the drain
        // that follows it.
        var previous = _countKeyedListOperations;
        _countKeyedListOperations = _turnRunning || _nativeCalls > 0;
        try
        {
            observer.OnNext(value);
        }
        catch (Exception fault) when (!IsEndOfApp(fault))
        {
            RaiseFault(fault);
        }
        finally
        {
            _countKeyedListOperations = previous;
        }
    }

    internal bool CanQueueKeyedListOperations(int count) =>
        !_countKeyedListOperations || count <= MaxQueuedKeyedListOperations - _queuedKeyedListOperations;

    // Called after the source successfully adds the operations to its pending queue.
    internal void CountQueuedKeyedListOperations(int count)
    {
        if (_countKeyedListOperations)
            _queuedKeyedListOperations += count;
    }

    internal void ReportKeyedListOperationLimit() =>
        StopForDeliveryLimit(FormattableString.Invariant(
            $"The delivery turn tried to queue more than {MaxQueuedKeyedListOperations:N0} keyed-list operations for observers."));

    private void StopForDeliveryLimit(string message)
    {
        // Mark the limit before reporting: the host can reenter a source while it handles the fault.
        DeliveryLimitExceeded = true;
        if (!Is(Disposed | Stopped))
            RaiseTraced(message);
    }

    /// <summary>
    /// How many entries are queued for a delivery turn. The loop's thread only; only the core's tests use it.
    /// </summary>
    internal int QueuedCount => _queue.Count;

    /// <summary>
    /// Whether the loop stopped because its dispatcher refused a delivery turn or other posted work. Any thread.
    /// </summary>
    internal bool IsStopped => Is(Stopped);

    /// <summary>Whether a fault has been raised on the loop. Any thread.</summary>
    internal bool IsFaulted => Is(Faulted);

    /// <summary>
    /// How the loop ends the process from a new thread when the end of the app cannot be posted. The default starts
    /// the thread that <see cref="CreateLastResortThread"/> makes. Only the core's tests replace it, to see that it was
    /// called.
    /// </summary>
    internal Action<OahuFaultException> EndOnNewThread { get; set; } = EndOnNewThreadByDefault;

    /// <summary>
    /// How the loop ends the process when it cannot start the thread for <see cref="EndOnNewThread"/>, or when
    /// reporting a fault went wrong in a way it does not expect: <see cref="Environment.FailFast(string, Exception)"/>.
    /// Only the core's tests replace it, to see that it was called.
    /// </summary>
    internal Action<string, Exception> FailFast { get; set; } = Environment.FailFast;

    /// <summary>
    /// Ends the loop, and frees its thread for another loop.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It may be called on any thread. The work still queued is dropped and never runs. Afterwards a turn posted before
    /// the loop was disposed does nothing when it runs, the loop drops any work it is given, and the thread has no loop
    /// until another is created on it. A turn running when the loop is disposed stops after the entry it is running. A
    /// fault raised afterwards, such as one from another thread, is still reported and still ends the app.
    /// </para>
    /// <para>
    /// Called on another thread, it cannot touch the loop's thread: the queue is dropped when the turn running then
    /// stops, or else the next time code on the loop's thread uses a bound source in an operation that checks its
    /// thread, queues work on the loop, runs a turn or work posted earlier, or looks for its loop. The next lookup
    /// or creation of a loop on that thread also clears the old registration.
    /// </para>
    /// <para>
    /// Derived states release watches of custom state inputs on the loop's thread. If a turn is running, the
    /// release waits for that turn to exit. After disposal from another thread, owner-thread cleanup can run when
    /// a posted turn or posted work arrives, the owner disposes the old loop, or the replacement dispatcher's teardown
    /// callback runs. If a nested message pump reaches posted cleanup under a source's binding lock, the loop drops
    /// its queued work and posts a cleanup retry after binding exits. If the dispatcher refuses it, a completed
    /// source change can release the inputs on the owner thread. If the owner never reaches a cleanup point, the
    /// watches can remain attached.
    /// </para>
    /// <para>Disposing a loop again does nothing once the owner has completed teardown.</para>
    /// </remarks>
    public void Dispose()
    {
        Interlocked.Or(ref _state, Disposed);
        if (ReferenceEquals(t_current, this))
        {
            Unregister();
            ReleaseInputsUnlessFinishing();
        }
        else if (Volatile.Read(ref _releaseOnEnd) is not null && IsOnThread)
        {
            // The owner may have already cleared its registration, or created a replacement loop.
            ReleaseInputsUnlessFinishing();
        }
    }

    /// <summary>
    /// Queues an entry for a delivery turn, and posts a turn if none is pending or running. The loop's thread only.
    /// </summary>
    /// <remarks>
    /// The entry runs in a later turn, never during this call. Queuing an entry twice runs it twice. On a loop that is
    /// disposed, stopped or faulted, the entry is dropped and nothing is thrown, and so is the rest of the queue,
    /// unless a turn running on a loop that is only faulted still finishes it. A dispatcher that refuses the turn stops
    /// the loop, which drops the entry and the rest of its queue.
    /// </remarks>
    internal void Enqueue(IOahuLoopEntry entry)
    {
        Debug.Assert(_dispatcher.IsOnThread, "Callers check the thread before they change anything.");

        // Dropped, not thrown: the caller may be a view model that outlived its screen, or a continuation that runs
        // while the app shuts down, and no observer can be reached. The queue goes too, unless a turn running on a
        // loop that is only faulted still has to finish it.
        if (!TakesWork)
        {
            entry.Drop();
            DropWorkIfEnded();
            return;
        }

        _queue.Enqueue(entry);
        if (_turnPosted || _turnRunning)
            return;

        // Set before posting, so that a dispatcher that runs the turn inside TryPost still finds it set. _posting is
        // how the posted turn knows it was run inside TryPost.
        using var teardown = DeferTeardown();
        _turnPosted = true;
        _posting = true;
        var accepted = TryPostOrStop(_postedTurn);
        _posting = false;
        if (!accepted)
            _turnPosted = false;

        // A refusal stops the loop, and a turn run inside TryPost faults it: either way the queue goes. No turn is
        // running here, since the loop posts only between turns.
        DropWorkIfEnded();
    }

    /// <summary>
    /// Posts <paramref name="action"/> to run on the loop's thread, in a later pass of its run loop. Any thread.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is how work that is not a delivery turn reaches the loop's thread, such as an event source's release. The
    /// action is queued. On the loop's thread it runs after this call returns. A worker's call can overlap the
    /// action on the loop's thread. On a loop that is disposed, stopped or faulted it is dropped, and it does
    /// not run if the loop has ended by the time the dispatcher runs it. A dispatcher that refuses it stops the loop.
    /// </para>
    /// <para>
    /// The action runs as a run of its own, like a turn, so that entries it queues are delivered in that run. It never
    /// runs inside another run: if one is in progress when the dispatcher reaches it, as in a nested run loop an entry
    /// pumps, the loop posts it again when that run ends, behind work posted in the meantime. Nor does it run while a
    /// native call is in progress, as <see cref="EnterNativeCall"/> counts them: the loop posts it again when the
    /// outermost one has ended. An exception it throws is a fault.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is null.</exception>
    internal void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (!TakesWork)
            return;

        PostWork(action);
    }

    // A null action posts only an owner-thread cleanup checkpoint for a loop that has ended.
    private bool PostWork(Action? action, bool finishOnRefusal = false)
    {
        var work = new PostedWork(this, action);
        var teardownRetry = action is null || ReferenceEquals(action, s_retryReplacementTeardown);
        bool accepted;
        // A dispatcher can create a replacement while posting, including while we are retrying cleanup after
        // enqueueing a delivery from a custom input's observer callback.
        using (DeferTeardown(finishOnRefusal))
        {
            accepted = TryPostOrStop(work.Run);
            // A retry can pump an older cleanup callback. Carry its requests on the accepted post so callbacks
            // for ended loops on this owner thread cannot keep synchronously reposting one another.
            if (accepted && teardownRetry)
            {
                work.DeferredTeardown = t_deferredTeardown;
                t_deferredTeardown = null;
                if (ReferenceEquals(action, s_retryReplacementTeardown))
                    t_newReplacementTeardown = null;
            }

            work.Returned();
        }

        if (!accepted && ReferenceEquals(t_current, this))
        {
            if (teardownRetry)
                DropQueueUnlessFinishing();
            else
                FinishEnding();
        }

        return accepted;
    }

    /// <summary>
    /// Runs a delivery turn now, on the loop's thread, without waiting for the posted one, which then finds the queue
    /// empty and does nothing.
    /// </summary>
    /// <remarks>
    /// Inside a running turn it does nothing: the running turn goes on until the queue is empty. On a loop that is
    /// disposed, stopped or faulted it runs nothing. It never runs posted work.
    /// </remarks>
    /// <exception cref="OahuFaultException">The caller is not on the loop's thread. The fault is reported too.</exception>
    internal void Drain()
    {
        CheckThread(DrainedOffThreadMessage);
        if (_turnRunning)
            return;
        if (!TakesWork)
        {
            FinishEndingOrDefer();
            return;
        }

        RunTurn();
    }

    /// <summary>
    /// Marks the start of a native call: one the native side makes into an exporter, or a message an exporter hands
    /// to the native side. The loop's thread only. Each is ended with <see cref="ExitNativeCall"/>.
    /// </summary>
    /// <returns>
    /// Whether no other native call is in progress, in either direction. Only a call the native side makes passes
    /// this on to <see cref="ExitNativeCall"/>. Inside a run it changes nothing: a drain does nothing there.
    /// </returns>
    internal bool EnterNativeCall()
    {
        Debug.Assert(_dispatcher.IsOnThread, "Callers check the thread first.");
        if (++_nativeCalls != 1)
            return false;

        // The call owns one allowance of keyed-list operations, as posted work and its drain share one: what a replay
        // callback queues during the call counts, and so does every turn that runs before the call ends, the drain
        // at its end and any that a run loop pumped inside the call reaches.
        if (!_turnRunning)
            _queuedKeyedListOperations = 0;
        return true;
    }

    /// <summary>
    /// Marks the end of a native call. For an outermost call the native side made, runs a delivery turn first, so
    /// that what the call changed has reached the native side when it returns.
    /// </summary>
    /// <remarks>
    /// When the last native call ends, work the dispatcher reached during it is posted again, to run in a later
    /// pass: none of it ran inside the call.
    /// </remarks>
    /// <param name="drain">What <see cref="EnterNativeCall"/> returned, or false for a message handed out.</param>
    internal void ExitNativeCall(bool drain)
    {
        try
        {
            if (drain)
                Drain();
        }
        finally
        {
            if (--_nativeCalls == 0 && !_turnRunning)
                PostWaiting();
        }
    }

    private void PostWaiting()
    {
        while (_waiting.TryDequeue(out var waiting))
            Post(waiting);
    }

    /// <summary>
    /// Raises a fault unless the caller is on the loop's thread. Any thread.
    /// </summary>
    /// <remarks>
    /// It reports one <see cref="OahuFaultException"/> with <paramref name="message"/>, given the stack trace of this
    /// call and never thrown, and throws a second one with the same message to the caller. The second is marked as
    /// reported, so a caller that lets it go, or raises it again, does not report the fault twice.
    /// </remarks>
    /// <exception cref="OahuFaultException">The caller is not on the loop's thread.</exception>
    internal void CheckThread(string message)
    {
        if (_dispatcher.IsOnThread)
        {
            // A source operation can run inside a custom input's observer callback. Leave watch disposal to
            // owner-thread shutdown so the input can finish enumerating its observers.
            DropWorkIfEnded();
            return;
        }

        var reported = new OahuFaultException(message);
        ExceptionDispatchInfo.SetCurrentStackTrace(reported);
        RaiseFault(reported);

        var thrown = new OahuFaultException(message);
        _reported.TryAdd(thrown, s_reportedMark);
        throw thrown;
    }

    /// <summary>
    /// Raises a fault: faults the loop, reports the fault to the sink, unless it was reported already, then posts the
    /// end of the app, or ends the process from a new thread if it cannot be posted. Any thread; it takes no lock of
    /// its own. Nothing escapes it but the <see cref="ArgumentNullException"/> for a null fault.
    /// </summary>
    internal void RaiseFault(Exception fault)
    {
        ArgumentNullException.ThrowIfNull(fault);
        // Faulted first, then the table: a second raise of the same instance, on another thread, returns early from the
        // table, and the loop must already be faulted by then. Every exception in the table is a fault of this loop, so
        // setting the bit for one that turns out to be reported already changes nothing.
        Interlocked.CompareExchange(ref _firstCause, fault, null);
        Interlocked.Or(ref _state, Faulted);
        if (!_reported.TryAdd(fault, s_reportedMark))
            return;

        t_reportingFaults++;
        try
        {
            Report(fault);
        }
        catch (Exception unexpected)
        {
            // Report catches what the sink and the dispatcher throw, so only something like running out of memory
            // gets here. The fault must still end the app, and the caller must not be thrown something it did not do.
            FailFast(
                "An Oahu fault could not be reported; the inner exceptions are the fault and what went wrong.",
                new AggregateException(fault, unexpected));
        }
        finally
        {
            t_reportingFaults--;
        }
    }

    /// <summary>
    /// Makes the thread that the default <see cref="EndOnNewThread"/> starts: a foreground thread, so that the process
    /// cannot exit before it runs, that calls <see cref="EndTheProcess"/>.
    /// </summary>
    internal static Thread CreateLastResortThread(OahuFaultException end) =>
        new(() => EndTheProcess(end, ExceptionHandling.RaiseAppDomainUnhandledExceptionEvent, Environment.FailFast))
        {
            IsBackground = false,
            Name = LastResortThreadName,
        };

    /// <summary>
    /// The body of the last resort thread: raises <see cref="AppDomain.UnhandledException"/> with
    /// <paramref name="end"/>, so that crash reporters see it, then fails fast with it, even if raising the event
    /// threw. The thread passes <see cref="ExceptionHandling.RaiseAppDomainUnhandledExceptionEvent(object)"/> and
    /// <see cref="Environment.FailFast(string, Exception)"/>; only the core's tests pass anything else.
    /// </summary>
    internal static void EndTheProcess(
        OahuFaultException end, Action<object> raiseUnhandledException, Action<string, Exception> failFast)
    {
        try
        {
            raiseUnhandledException(end);
        }
        catch (Exception)
        {
            // The process ends below all the same.
        }

        failFast(end.Message, end);
    }

    /// <summary>The default <see cref="EndOnNewThread"/>: starts the thread <see cref="CreateLastResortThread"/> makes.</summary>
    internal static void EndOnNewThreadByDefault(OahuFaultException end) => CreateLastResortThread(end).Start();

    /// <summary>Whether the loop still takes work: it has not stopped, faulted or been disposed. Any thread.</summary>
    internal bool TakesWork => Volatile.Read(ref _state) == 0;

    private bool Is(int bit) => (Volatile.Read(ref _state) & bit) != 0;

    // Whether the exception is an end of the app this loop posted, which a turn lets go rather than catch: it is there
    // to end the app, and its fault was reported already. Any other exception, an OahuFaultException that another loop
    // threw to a caller included, is caught. Sources catch what an observer throws by the same rule. Any thread.
    internal bool IsEndOfApp(Exception exception) =>
        _reported.TryGetValue(exception, out var mark) && ReferenceEquals(mark, s_endOfAppMark);

    // The loop's thread only. Register after the input Subscribe calls return, since they can end the loop.
    internal void ReleaseOnEnd(Action release)
    {
        (_releaseOnEnd ??= new()).Add(release, null);

        // A custom input can dispose this loop before its watch is registered. Once the old loop is
        // unregistered, a replacement can find the late release only through the pending teardown table.
        if (ReferenceEquals(t_current, this) || !(t_pendingTeardown ??= new()).TryAdd(this, null))
            return;

        // A worker may have disposed the replacement while its dispatcher can still run teardown.
        if (t_current is { } replacement)
        {
            using var teardown = DeferTeardown();
            replacement.AddReplacementTeardownCandidate();
        }
    }

    internal void RemoveReleaseOnEnd(Action release)
    {
        if (_releaseOnEnd is { } releases && releases.Remove(release) &&
            !ReferenceEquals(t_current, this) && t_pendingTeardown is { } pending && !releases.Any())
        {
            pending.Remove(this);
        }
    }

    // A source can own payloads for its queued entry; tell it when that entry can no longer run.
    private void DropEntries()
    {
        while (_queue.TryDequeue(out var entry))
            entry.Drop();
    }

    // The loop's thread only. Clearing the registration can happen under a source lock, so remember pending
    // input releases here and leave the callbacks to an owner-thread cleanup point.
    private void Unregister()
    {
        t_current = null;
        if (_releaseOnEnd is { } releases && releases.Any())
            (t_pendingTeardown ??= new()).Add(this, null);
        DropEntries();
        _waiting.Clear();
    }

    // The loop's thread only. A worker can end it at any time, including while a source is checking a batch.
    internal bool DropWorkIfEnded()
    {
        if (TakesWork)
            return false;

        DropQueueUnlessFinishing();
        return true;
    }

    // The loop's thread only, on a loop that takes no more work: drops the waiting work, and the queue too, unless a
    // run is in progress on a loop that is only faulted. In that case RunTurn owns the remaining entries.
    private void DropQueueUnlessFinishing()
    {
        _waiting.Clear();
        if (!_turnRunning || Is(Disposed | Stopped))
            DropEntries();
    }

    // Protect source binding and delivery posting. Only a scope that ends after the source change can finish a
    // refused cleanup retry there. A scope around TryPost can still be inside a mutation or a custom input callback.
    internal static TeardownDeferral DeferTeardown(bool finishOnRefusal = false)
    {
        t_teardownDeferrals++;
        return new TeardownDeferral(finishOnRefusal);
    }

    internal readonly struct TeardownDeferral(bool finishOnRefusal) : IDisposable
    {
        public void Dispose()
        {
            if (--t_teardownDeferrals != 0)
                return;

            // Posting can reenter Oahu. Take this scope's requests before calling a dispatcher.
            var deferred = t_deferredTeardown;
            var replacements = t_newReplacementTeardown;
            t_deferredTeardown = null;
            t_newReplacementTeardown = null;

            if (deferred is not null)
            {
                foreach (var loop in deferred.EndedLoops)
                {
                    if (!loop.PostWork(action: null, finishOnRefusal) && finishOnRefusal)
                        loop.FinishEnding();
                }
            }

            PostDeferredReplacementTeardown(replacements, deferred?.ReplacementCallbacks, finishOnRefusal);
        }
    }

    private void AddReplacementTeardownCandidate() => (t_newReplacementTeardown ??= []).Add(this);

    private static void PostDeferredReplacementTeardown(
        List<OahuLoop>? replacements, HashSet<OahuLoop>? callbacks, bool finishOnRefusal)
    {
        // An operation can discover replacement dispatchers without leaving any releases to retry.
        if (callbacks is not { Count: > 0 } &&
            (replacements is not { Count: > 0 } || t_pendingTeardown is not { } pending || !pending.Any()))
        {
            return;
        }

        OahuLoop[] refusedCallbacks;
        using (DeferTeardown(finishOnRefusal))
        {
            var requests = t_deferredTeardown ??= new();
            AddReplacementCandidates(requests.ReplacementCallbacks, callbacks);

            // Prefer the current dispatcher, then try candidates whose loops may already have ended.
            // Refused posts can discover more candidates while pumping older work.
            var candidates = new List<OahuLoop>();
            if (t_current is { TakesWork: true } current)
                candidates.Add(current);
            AddReplacementCandidates(candidates, replacements);
            AddReplacementCandidates(candidates, callbacks);

            for (var index = 0; index < candidates.Count; index++)
            {
                if (candidates[index].PostWork(s_retryReplacementTeardown, finishOnRefusal))
                    return;

                AddReplacementCandidates(candidates, t_newReplacementTeardown);
                AddReplacementCandidates(candidates, requests.ReplacementCallbacks);
            }

            refusedCallbacks = [.. requests.ReplacementCallbacks];
            requests.ReplacementCallbacks.Clear();
            t_newReplacementTeardown = null;
        }

        if (finishOnRefusal)
        {
            foreach (var loop in refusedCallbacks)
                FinishPendingReplacementTeardown(loop);

            if (refusedCallbacks.Length == 0)
                FinishPendingReplacementTeardown();
        }
    }

    private static void AddReplacementCandidates(ICollection<OahuLoop> candidates, IEnumerable<OahuLoop>? added)
    {
        if (added is null)
            return;

        foreach (var loop in added)
        {
            if (!candidates.Contains(loop))
                candidates.Add(loop);
        }
    }

    private void FinishPostedTeardown(Action? action)
    {
        if (action is null)
            FinishEndingOrDefer();
        else
            RetryReplacementTeardown();
    }

    private void RetryReplacementTeardown()
    {
        if (t_teardownDeferrals == 0)
            FinishPendingReplacementTeardown(this);
        else
            (t_deferredTeardown ??= new()).ReplacementCallbacks.Add(this);
    }

    private static void FinishPendingReplacementTeardown(OahuLoop? retryLoop = null)
    {
        if (retryLoop is { TakesWork: false })
            retryLoop.FinishEnding();

        if (t_pendingTeardown is { } pending)
        {
            foreach (var (loop, _) in pending)
                loop.FinishEnding();
        }
    }

    // Owner-thread checkpoints that can run custom code, outside any source's binding lock or mutation.
    private void FinishEnding()
    {
        DropQueueUnlessFinishing();
        ReleaseInputsUnlessFinishing();
    }

    private void FinishEndingOrDefer()
    {
        if (t_teardownDeferrals == 0)
        {
            FinishEnding();
            return;
        }

        DropQueueUnlessFinishing();
        if (!_turnRunning && _releaseOnEnd is { } releases && releases.Any())
            (t_deferredTeardown ??= new()).EndedLoops.Add(this);
    }

    private void ReleaseInputsUnlessFinishing()
    {
        if (_turnRunning || _posting || _releasingInputs || t_reportingFaults != 0 ||
            _releaseOnEnd is not { } releases)
        {
            return;
        }

        // Completed releases remove their own registrations. An interrupted release can be retried by the owner.
        _releasingInputs = true;
        try
        {
            foreach (var (release, _) in releases)
                release();

            if (!releases.Any())
                t_pendingTeardown?.Remove(this);
        }
        finally
        {
            _releasingInputs = false;
        }
    }

    private void FinishEndingDuringTermination()
    {
        try
        {
            FinishEnding();
        }
        catch (Exception end) when (IsEndOfApp(end))
        {
            // The nested fault was reported already. Preserve the termination already in flight.
        }
    }

    // Kept out of RaiseFault, so that raising a fault already reported allocates nothing.
    private void Report(Exception fault)
    {
        if (ReferenceEquals(t_current, this))
            DropQueueUnlessFinishing();

        var message = "An Oahu fault ended the app: " + Describe(fault);
        Exception inner = fault;
        try
        {
            _faultSink.ReportFault(fault);
        }
        catch (Exception sinkFailure)
        {
            message += " The fault sink threw when the fault was reported; the inner exceptions are the fault and " +
                "what the sink threw.";
            inner = new AggregateException(fault, sinkFailure);
        }

        PostEndOfApp(message, inner, ReferenceEquals(Volatile.Read(ref _firstCause), fault));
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

    private void PostEndOfApp(string message, Exception inner, bool isFirst)
    {
        // Made here and marked, so that a turn it is thrown through lets it go instead of reporting it as a new fault.
        var posting = new OahuFaultException(message, inner);
        _reported.TryAdd(posting, s_endOfAppMark);
        if (isFirst)
            Volatile.Write(ref _firstEnd, posting);

        Exception? postFailure = null;
        bool posted;
        try
        {
            posted = _dispatcher.TryPost(() =>
            {
                if (IsOnThread)
                    FinishEndingDuringTermination();
                throw posting;
            });
        }
        catch (Exception thrown)
        {
            posted = false;
            postFailure = thrown;
        }

        if (posted)
            return;

        OahuFaultException end;
        if (ReferenceEquals(postFailure, posting))
        {
            end = new OahuFaultException(
                message + " The dispatcher ran the end of the app inside IOahuDispatcher.TryPost, which must queue it " +
                "for a later pass of the run loop, so the loop ended the process from a new thread.",
                inner);
        }
        else
        {
            end = new OahuFaultException(
                message + " The dispatcher did not take the end of the app, so the loop ended the process from a new " +
                "thread.",
                postFailure is null ? inner : new AggregateException(inner, postFailure));
        }

        if (isFirst)
            Volatile.Write(ref _firstEnd, end);

        try
        {
            EndOnNewThread(end);
        }
        catch (Exception startFailure)
        {
            FailFast(
                end.Message + " The thread could not be started; the inner exceptions are the end of the app and " +
                "what starting the thread threw.",
                new AggregateException(end, startFailure));
        }
    }

    private void RunPostedTurn()
    {
        if (!_dispatcher.IsOnThread)
        {
            RaiseTraced(PostedTurnOffThreadMessage);
            return;
        }

        if (_posting)
        {
            // Not run here: that would deliver during the call that queued the entry. The fault leaves the loop
            // faulted, so Enqueue drops the queue once TryPost returns.
            RaiseTraced(PostedTurnRanInsideTryPostMessage);
            return;
        }

        _turnPosted = false;
        if (_turnRunning)
            return;
        if (!TakesWork)
        {
            FinishEndingOrDefer();
            return;
        }

        RunTurn();
    }

    // Posts an action to the dispatcher. A dispatcher that refuses it, or throws, has stopped taking work, and so the
    // loop stops. The owner-thread caller drops the queue at the end of its posting path.
    private bool TryPostOrStop(Action action)
    {
        bool accepted;
        try
        {
            accepted = _dispatcher.TryPost(action);
        }
        catch (Exception)
        {
            accepted = false;
        }

        if (!accepted)
            Interlocked.Or(ref _state, Stopped);
        return accepted;
    }

    private void RunPostedWork(Action? action, bool ranInsideTryPost, TeardownRequests? deferred)
    {
        if (!_dispatcher.IsOnThread)
        {
            RaiseTraced(PostedWorkOffThreadMessage);
            return;
        }

        if (ranInsideTryPost)
        {
            RaiseTraced(PostedWorkRanInsideTryPostMessage);
            return;
        }

        // Cleanup posts survive the loop ending and run outside its fault-handling frame, since disposal can
        // surface an old loop's termination.
        if (action is null || ReferenceEquals(action, s_retryReplacementTeardown))
        {
            FinishPostedTeardown(action);
            deferred?.Finish();
            return;
        }

        if (!TakesWork)
        {
            FinishEndingOrDefer();
            return;
        }

        // Posted work never runs inside a run. If one is in progress, as when an entry pumps a nested run loop, the work
        // waits and is posted again when that run ends. Nor does it run while a native call is in progress, as when
        // the native side pumps a nested run loop inside its call: it waits for the outermost call to return.
        // Otherwise it starts a run of its own.
        if (_turnRunning || _nativeCalls > 0)
        {
            _waiting.Enqueue(action);
            return;
        }

        RunTurn(action);
    }

    // Raises a fault the loop detected itself, with the stack trace of the call that detected it.
    private void RaiseTraced(string message)
    {
        var fault = new OahuFaultException(message);
        ExceptionDispatchInfo.SetCurrentStackTrace(fault);
        RaiseFault(fault);
    }

    // Run the posted work, if any, then the queued entries in rounds. Entries already queued when work throws still
    // run. A turn limit drops the remaining entries. Disposal or dispatcher refusal stops the turn after
    // the current entry.
    private void RunTurn(Action? work = null)
    {
        using var teardown = DeferTeardown();
        _turnRunning = true;
        _observerDeliveries = 0;

        // Inside a native call the call owns the allowance of keyed-list operations, and whether they are counted
        // when the turn ends: a replay callback that pumped this turn may still be running.
        var counted = _countKeyedListOperations;
        if (_nativeCalls == 0)
            _queuedKeyedListOperations = 0;
        var terminating = false;
        try
        {
            if (work is not null)
            {
                try
                {
                    work();
                }
                catch (Exception fault) when (!IsEndOfApp(fault))
                {
                    RaiseFault(fault);
                }
            }

            _countKeyedListOperations = true;
            for (var round = 1; _queue.Count > 0; round++)
            {
                // FIFO keeps entries added during these deliveries behind everything in this round.
                var remaining = _queue.Count;
                IOahuLoopEntry? lastToQueue = null;
                while (remaining-- > 0)
                {
                    if (Is(Disposed | Stopped) || DeliveryLimitExceeded)
                        return;

                    var entry = _queue.Dequeue();
                    var pending = _queue.Count;
                    try
                    {
                        entry.Run();
                    }
                    catch (Exception fault) when (!IsEndOfApp(fault))
                    {
                        RaiseFault(fault);
                    }

                    if (round == MaxDeliveryRounds && _queue.Count > pending)
                        lastToQueue = entry;
                }

                if (lastToQueue is not null && TakesWork && _queue.TryPeek(out var next))
                {
                    RaiseTraced($"The delivery turn did not settle after {MaxDeliveryRounds} rounds. " +
                        $"{lastToQueue.GetType()} queued more work. The next pending entry is {next.GetType()}.");
                    return;
                }
            }
        }
        catch (Exception end) when (IsEndOfApp(end))
        {
            terminating = true;
            throw;
        }
        finally
        {
            // Also when this loop's end of the app goes out of the turn: it was posted after a fault, so the loop is
            // faulted, and the queue goes.
            _turnRunning = false;
            _countKeyedListOperations = counted;
            DeliveryLimitExceeded = false;
            if (terminating)
                FinishEndingDuringTermination();
            else if (!TakesWork)
            {
                // The turn owns one deferral. An enclosing scope can still hold a source's binding lock.
                if (t_teardownDeferrals > 1)
                    FinishEndingOrDefer();
                else
                    FinishEnding();
            }

            // Work the dispatcher reached during this run is posted again, in the order it arrived, to run in a later
            // pass. Post drops it if the loop no longer takes work, and a refused post stops the loop. While a native
            // call is in progress the work goes on waiting, for the outermost call's return.
            if (_nativeCalls == 0)
                PostWaiting();

            // The outermost turn can finish an accepted replacement retry even if no dispatcher accepts
            // further work. A turn nested in a source change leaves the request to that outer scope.
            if (!terminating && t_teardownDeferrals == 1 && t_reportingFaults == 0 &&
                t_deferredTeardown?.ReplacementCallbacks is { Count: > 0 } accepted)
            {
                var callbacks = accepted.ToArray();
                accepted.Clear();
                t_newReplacementTeardown = null;
                foreach (var loop in callbacks)
                    FinishPendingReplacementTeardown(loop);
            }
        }
    }

    private sealed class TeardownRequests
    {
        public HashSet<OahuLoop> EndedLoops { get; } = [];
        public HashSet<OahuLoop> ReplacementCallbacks { get; } = [];

        public void Finish()
        {
            foreach (var loop in EndedLoops)
                loop.FinishEndingOrDefer();

            foreach (var loop in ReplacementCallbacks)
                loop.RetryReplacementTeardown();
        }
    }

    // One action given to Post. It knows the thread that is inside TryPost with it, if any, so that it can tell a
    // dispatcher that runs it before TryPost returns to a caller on the loop's thread. Another thread may still be
    // inside TryPost when the loop's thread runs the action, and that is allowed.
    private sealed class PostedWork(OahuLoop loop, Action? action)
    {
        private int _postingThread = Environment.CurrentManagedThreadId;

        // Only owner-thread retry posts carry deferred work. Their dispatcher runs them after TryPost returns.
        public TeardownRequests? DeferredTeardown { get; set; }

        public void Returned() => Volatile.Write(ref _postingThread, 0);

        public void Run() => loop.RunPostedWork(
            action, Volatile.Read(ref _postingThread) == Environment.CurrentManagedThreadId, DeferredTeardown);
    }
}

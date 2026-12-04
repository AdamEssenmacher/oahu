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
/// has the sink end the app, there and then, by calling <see cref="IOahuFaultSink.EndApp"/> with the end of the
/// app: an <see cref="OahuFaultException"/> whose <see cref="Exception.InnerException"/> is the fault, with that
/// exception's stack trace untouched. In an app that call does not return. Nothing is posted and nothing is thrown,
/// so a fault unwinds nothing: not the loop, not the app's code, and not the native code that called in. If the
/// sink throws when the fault is reported, the inner exception is an <see cref="AggregateException"/> of the fault
/// and what the sink threw, and the sink is asked to end the app all the same. If it throws when it is asked to end
/// the app, the loop ends the process itself, with <see cref="EndProcess"/>. So a fault on a loop that has stopped,
/// as it does while an app shuts down, still ends the process.
/// </para>
/// <para>
/// A sink that returns from <see cref="IOahuFaultSink.EndApp"/>, as a test's does, leaves the loop faulted. A turn
/// that faults at any delivery limit drops its remaining entries. For other faults, the running turn continues with
/// the entries already queued. Afterwards the faulted loop takes no more work and runs no more turns.
/// </para>
/// <para>
/// <b>Threads.</b> Create the loop on its thread. Any thread can dispose it, check the thread, post work, report a
/// fault, or inspect a diagnostic with <see cref="GetFirstFault"/> and <see cref="IsFirstFaultDiagnostic"/>. All
/// other operations run on the loop's thread. When posting work or reporting a fault from another thread, the loop
/// calls the dispatcher's <see cref="IOahuDispatcher.IsOnThread"/> and <see cref="IOahuDispatcher.TryPost"/> and the
/// sink's <see cref="IOahuFaultSink.ReportFault"/> and <see cref="IOahuFaultSink.EndApp"/> as needed. The loop takes
/// no lock of its own on these paths.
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

    // The bits of _state. Any bit set means the loop takes no more work and runs no more turns.
    private const int Stopped = 1;
    private const int Faulted = 2;
    private const int Disposed = 4;

    private const int MaxDeliveryRounds = 100;
    private const int MaxObserverDeliveries = 1_000_000;
    private const int MaxQueuedKeyedListOperations = 1_000_000;

    // The value of each entry in _reported. A static object, so that a reported exception does not keep a loop alive.
    private static readonly object s_reportedMark = new();

    // The loop of the calling thread, if it has one. It may be a loop disposed from another thread, which
    // ForCurrentThread and the constructor treat as none.
    [ThreadStatic]
    private static OahuLoop? t_current;

    // The dispatcher's thread check and posting code can call back into Oahu during construction.
    [ThreadStatic]
    private static bool t_creatingLoop;

    private readonly IOahuDispatcher _dispatcher;
    private readonly IOahuFaultSink _faultSink;
    private readonly IOahuFailureSink _failureSink;

    // The faults already reported, so that a fault is reported once however many times it is raised. Weak, so that
    // reported exceptions other than the first are not kept alive. Safe to use from any thread.
    private readonly ConditionalWeakTable<Exception, object> _reported = new();

    // The entries waiting for a turn. Its array is reused, so queuing allocates nothing once it has grown. The loop's
    // thread only.
    private readonly Queue<IOahuLoopEntry> _queue = new();

    // Posted actions the dispatcher reached while a run was in progress, such as in a nested run loop an entry pumps.
    // They are posted again, in order, when that run ends. The loop's thread only.
    private readonly Queue<Action> _waiting = new();

    // What Oahu's own sources drop once the loop has ended, such as the occurrences an event source holds for its
    // first observer. Never code of the app or of a state that is not Oahu's own: a loop that ends releases nothing an
    // observer holds. Weak, so that the loop keeps no source alive. The loop's thread only.
    private ConditionalWeakTable<Action, object?>? _dropOnEnd;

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

    // What runs once what is being delivered now has reached the screen, as WhenDelivered says. The loop's thread only.
    private List<Action>? _whenDelivered;

    // How many native calls are in progress on the loop's thread, in either direction: a call the native side makes
    // into an exporter, and a message an exporter is handing to the native side.
    private int _nativeCalls;

    /// <summary>Creates the loop of the calling thread.</summary>
    /// <remarks>
    /// <para>
    /// Call it on the thread <paramref name="dispatcher"/> serves. The loop belongs to that thread, and is the
    /// thread's loop until it is disposed. A loop on this thread that was disposed, even from another thread, no longer
    /// counts.
    /// </para>
    /// <para>
    /// The loop calls <paramref name="dispatcher"/>, <paramref name="faultSink"/> and <paramref name="failureSink"/>
    /// as their documentation says, and keeps them for its lifetime. One object may implement all three.
    /// </para>
    /// </remarks>
    /// <param name="dispatcher">The thread the loop serves, and where it posts its turns.</param>
    /// <param name="faultSink">Where the loop reports faults, and what ends the app after one.</param>
    /// <param name="failureSink">
    /// Where the loop reports failures: methods the screen called that threw, or whose <see cref="Task"/> failed or was
    /// cancelled.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="dispatcher"/>, <paramref name="faultSink"/> or <paramref name="failureSink"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The calling thread already has a loop that is not disposed, is already creating one, or is not the thread
    /// <paramref name="dispatcher"/> serves.
    /// </exception>
    public OahuLoop(IOahuDispatcher dispatcher, IOahuFaultSink faultSink, IOahuFailureSink failureSink)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(faultSink);
        ArgumentNullException.ThrowIfNull(failureSink);

        if (t_creatingLoop || ForCurrentThread is not null)
        {
            throw new InvalidOperationException(
                "This thread already has an Oahu loop or is creating one. A thread has at most one loop: dispose it " +
                "before creating another.");
        }

        t_creatingLoop = true;
        try
        {
            if (!dispatcher.IsOnThread)
            {
                throw new InvalidOperationException(
                    "An Oahu loop must be created on the thread its dispatcher serves, and the dispatcher's IsOnThread " +
                    "is false on this thread.");
            }

            _dispatcher = dispatcher;
            _faultSink = faultSink;
            _failureSink = failureSink;
            _postedTurn = RunPostedTurn;
            t_current = this;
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
    /// The inner exception is the original cause while the report is in progress. Once the fault has been reported,
    /// the diagnostic has the message and the inner exception of the end of the app, with any failure of the fault
    /// sink. Each call returns a fresh exception for the caller. Inspecting it leaves the fault untouched.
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
    // deliveries follow the turn's usual rules. Nothing an observer throws goes out through this.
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
        catch (Exception fault)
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
    /// How the loop ends the process itself when the sink threw as it was asked to end the app:
    /// <see cref="EndProcess"/>. Only the core's tests replace it, to see that it was called.
    /// </summary>
    internal Action<OahuFaultException> EndProcessItself { get; set; } = EndProcess;

    /// <summary>
    /// How the loop ends the process when reporting a fault went wrong in a way it does not expect:
    /// <see cref="Environment.FailFast(string, Exception)"/>. Only the core's tests replace it, to see that it was
    /// called.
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
    /// or creation of a loop on that thread also clears the old registration. What Oahu's own sources hold for the
    /// loop, such as the occurrences an event source holds for its first observer, is dropped with the queue.
    /// </para>
    /// <para>
    /// A loop that ends releases nothing that an observer holds. A derived state stops watching its inputs when its
    /// last observer leaves, whether or not its loop has ended, so whoever owns the subscriptions disposes them: for
    /// a screen, its exporter does when it is disposed.
    /// </para>
    /// <para>
    /// Disposing a loop again does nothing, except that the first call on the loop's thread, after one on another
    /// thread, drops there what that one could not touch.
    /// </para>
    /// </remarks>
    public void Dispose()
    {
        Interlocked.Or(ref _state, Disposed);
        if (ReferenceEquals(t_current, this))
            Unregister();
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
            DropWork();
            return;
        }

        _queue.Enqueue(entry);
        if (_turnPosted || _turnRunning)
            return;

        // Set before posting, so that a dispatcher that runs the turn inside TryPost still finds it set. _posting is
        // how the posted turn knows it was run inside TryPost.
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

    private void PostWork(Action action)
    {
        var work = new PostedWork(this, action);
        var accepted = TryPostOrStop(work.Run);
        work.Returned();
        if (!accepted && ReferenceEquals(t_current, this))
            DropWork();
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
        ThrowIfOffThread(DrainedOffThreadMessage);
        if (DropWorkIfEnded() || _turnRunning)
            return;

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
            {
                RunWhenDelivered();
                PostWaiting();
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> on the loop's thread once what is being delivered now has reached the screen:
    /// when the delivery turn running ends, or, inside a native call, when the outermost one ends, after its drain.
    /// The loop's thread only, inside a turn or a native call.
    /// </summary>
    /// <remarks>
    /// The actions run in the order given, each once. An action must not throw: it raises what goes wrong as a fault
    /// itself. One given while they run waits for the next such point.
    /// </remarks>
    internal void WhenDelivered(Action action)
    {
        Debug.Assert(_dispatcher.IsOnThread, "Callers are on the loop's thread.");
        Debug.Assert(_turnRunning || _nativeCalls > 0, "Something is being delivered, or a native call will drain.");
        (_whenDelivered ??= []).Add(action);
    }

    private void RunWhenDelivered()
    {
        if (_whenDelivered is not { } actions)
            return;

        _whenDelivered = null;
        foreach (var action in actions)
            action();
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
        ThrowIfOffThread(message);
        // A bound source may be the first to notice that a worker ended the loop.
        DropWorkIfEnded();
    }

    private void ThrowIfOffThread(string message)
    {
        if (_dispatcher.IsOnThread)
            return;

        var reported = new OahuFaultException(message);
        ExceptionDispatchInfo.SetCurrentStackTrace(reported);
        RaiseFault(reported);

        var thrown = new OahuFaultException(message);
        _reported.TryAdd(thrown, s_reportedMark);
        throw thrown;
    }

    /// <summary>
    /// Raises a fault: faults the loop, reports the fault to the sink, unless it was reported already, then has the
    /// sink end the app. In an app it does not return. Any thread; it takes no lock of its own. Nothing escapes it but
    /// the <see cref="ArgumentNullException"/> for a null fault.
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
    }

    /// <summary>
    /// Reports a failure to the failure sink, on the loop's thread. What the sink throws is a fault. An exception this
    /// loop has reported as a fault already, such as the one a thread check threw to a method that let it go, is not
    /// a failure too.
    /// </summary>
    /// <remarks>
    /// It reports whether or not the loop has ended: a failure is not work given to the loop, and the call that
    /// observed it is on the loop's thread now.
    /// </remarks>
    internal void ReportFailure(Exception failure)
    {
        Debug.Assert(_dispatcher.IsOnThread, "A failure is observed on the loop's thread.");
        if (_reported.TryGetValue(failure, out _))
            return;

        try
        {
            _failureSink.ReportFailure(failure);
        }
        catch (Exception fault)
        {
            RaiseFault(fault);
        }
    }

    /// <summary>
    /// Ends the process with an end of the app, the way a fault ends an app unless its host has another: it raises
    /// <see cref="AppDomain.UnhandledException"/> with <paramref name="end"/>, so that the app's crash reporting sees
    /// it, then calls <see cref="Environment.FailFast(string, Exception)"/> with it. It does not return. Any thread.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is what <see cref="IOahuFaultSink.EndApp"/> does unless a sink implements it. A sink that does something of
    /// its own first, such as flushing a log, calls this last. Nothing is thrown and nothing is posted: the process
    /// ends inside this call, on the calling thread, whatever is on its stack, and even if raising the event threw.
    /// An app's own <see cref="ExceptionHandling.SetUnhandledExceptionHandler"/> cannot keep the process running.
    /// </para>
    /// <para>
    /// The first call is the one that ends the process, and the event is raised once. It makes the calling thread a
    /// foreground thread first, so that the process cannot exit normally while the handlers run, as it could on a
    /// background thread when the app's main method returns. A call made inside it, by a handler of the event that
    /// raised a fault of its own, fails fast at once with the end of the app the process is already ending with. A
    /// call on another thread waits there, so that the handlers can finish recording the first crash, but for five
    /// seconds at most, and then fails fast itself with the first end of the app: a handler that waits for that
    /// thread cannot keep the process from ending.
    /// </para>
    /// </remarks>
    /// <param name="end">The end of the app, as <see cref="IOahuFaultSink.EndApp"/> received it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="end"/> is null.</exception>
    public static void EndProcess(OahuFaultException end)
    {
        ArgumentNullException.ThrowIfNull(end);
        ProcessEnding.OfTheProcess.End(end);
    }

    /// <summary>Whether the loop still takes work: it has not stopped, faulted or been disposed. Any thread.</summary>
    internal bool TakesWork => Volatile.Read(ref _state) == 0;

    private bool Is(int bit) => (Volatile.Read(ref _state) & bit) != 0;

    // The loop's thread only. Has one of Oahu's own sources drop what it holds for the loop once the loop has ended.
    // The source takes itself off again when it holds nothing more.
    internal void DropOnEnd(Action drop) => (_dropOnEnd ??= new()).Add(drop, null);

    internal void RemoveDropOnEnd(Action drop) => _dropOnEnd?.Remove(drop);

    // A source can own payloads for its queued entry; tell it when that entry can no longer run.
    private void DropEntries()
    {
        while (_queue.TryDequeue(out var entry))
            entry.Drop();
    }

    // The loop's thread only, on a loop that is disposed.
    private void Unregister()
    {
        t_current = null;
        DropWork();
    }

    // The loop's thread only. A worker can end it at any time, including while a source is checking a batch.
    internal bool DropWorkIfEnded()
    {
        if (TakesWork)
            return false;

        DropWork();
        return true;
    }

    // The loop's thread only, on a loop that takes no more work. It is what that thread does wherever it finds the
    // loop ended: it drops the waiting work and the queue, and has Oahu's own sources drop what they hold for the
    // loop. A run in progress on a loop that is only faulted keeps the queue, which RunTurn still finishes.
    //
    // It runs none of the app's code, and no code of a state that is not Oahu's own, so it is safe inside a turn, a
    // source's operation or a source's binding lock.
    private void DropWork()
    {
        _waiting.Clear();
        if (!_turnRunning || Is(Disposed | Stopped))
            DropEntries();

        if (_dropOnEnd is { } drops)
        {
            // Take the registrations once. Later checks on the ended loop have nothing left to visit.
            _dropOnEnd = null;
            foreach (var (drop, _) in drops)
                drop();
        }
    }

    // Kept out of RaiseFault, so that raising a fault already reported allocates nothing.
    private void Report(Exception fault)
    {
        if (ReferenceEquals(t_current, this))
            DropWork();

        // Reported before anything of the fault's own is read: its Message is the app's code, and can raise another fault,
        // which would end the app before this one reached the sink.
        Exception? reportFailure = null;
        try
        {
            _faultSink.ReportFault(fault);
        }
        catch (Exception sinkFailure)
        {
            reportFailure = sinkFailure;
        }

        var message = "An Oahu fault ended the app: " + Describe(fault);
        Exception inner = fault;
        if (reportFailure is not null)
        {
            message += " The fault sink threw when the fault was reported; the inner exceptions are the fault and " +
                "what the sink threw.";
            inner = new AggregateException(fault, reportFailure);
        }

        var isFirst = ReferenceEquals(Volatile.Read(ref _firstCause), fault);
        EndApp(new OahuFaultException(message, inner), fault, reportFailure, isFirst);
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

    // Has the sink end the app: in an app this does not return. The end of the app is never thrown and never posted,
    // so it cannot travel through a turn, a source's operation, the app's code or a native call.
    private void EndApp(OahuFaultException end, Exception fault, Exception? reportFailure, bool isFirst)
    {
        if (isFirst)
            Volatile.Write(ref _firstEnd, end);

        try
        {
            _faultSink.EndApp(end);
        }
        catch (Exception sinkFailure)
        {
            // A sink ends the app or returns. One that throws has done neither, and what it threw must not go on
            // through whatever raised the fault, so the loop ends the process itself. One list holds the fault and
            // everything the sink threw, in the order it happened.
            var failed = new OahuFaultException(
                end.Message + " The fault sink threw when it was asked to end the app, so the loop ended the process " +
                "itself; what the sink threw then is the last inner exception.",
                reportFailure is null
                    ? new AggregateException(fault, sinkFailure)
                    : new AggregateException(fault, reportFailure, sinkFailure));
            if (isFirst)
                Volatile.Write(ref _firstEnd, failed);

            EndProcessItself(failed);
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
            DropWork();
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

    private void RunPostedWork(Action action, bool ranInsideTryPost)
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

        if (!TakesWork)
        {
            DropWork();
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
        _turnRunning = true;
        _observerDeliveries = 0;

        // Inside a native call the call owns the allowance of keyed-list operations, and whether they are counted
        // when the turn ends: a replay callback that pumped this turn may still be running.
        var counted = _countKeyedListOperations;
        if (_nativeCalls == 0)
            _queuedKeyedListOperations = 0;
        try
        {
            if (work is not null)
            {
                try
                {
                    work();
                }
                catch (Exception fault)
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
                    catch (Exception fault)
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
        finally
        {
            _turnRunning = false;
            _countKeyedListOperations = counted;
            DeliveryLimitExceeded = false;
            DropWorkIfEnded();

            // Work the dispatcher reached during this run is posted again, in the order it arrived, to run in a later
            // pass. Post drops it if the loop no longer takes work, and a refused post stops the loop. While a native
            // call is in progress the work goes on waiting, for the outermost call's return.
            if (_nativeCalls == 0)
            {
                RunWhenDelivered();
                PostWaiting();
            }
        }
    }

    // One action given to Post. It knows the thread that is inside TryPost with it, if any, so that it can tell a
    // dispatcher that runs it before TryPost returns to a caller on the loop's thread. Another thread may still be
    // inside TryPost when the loop's thread runs the action, and that is allowed.
    private sealed class PostedWork(OahuLoop loop, Action action)
    {
        private int _postingThread = Environment.CurrentManagedThreadId;

        public void Returned() => Volatile.Write(ref _postingThread, 0);

        public void Run() =>
            loop.RunPostedWork(action, Volatile.Read(ref _postingThread) == Environment.CurrentManagedThreadId);
    }
}

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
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
/// disposed. The one exception is the drop that <see cref="Dispose"/> posts when it is called on another thread: the
/// loop has ended already, so a refusal of it stops nothing.
/// </para>
/// <para>
/// <b>Faults.</b> A fault is a broken rule of the seam, and it ends the app. An entry that throws is a fault, and the
/// turn goes on with the next entry. Other work posted to the loop's thread that throws is a fault too. Asking for a
/// turn off the loop's thread is a fault that also throws an <see cref="OahuFaultException"/> to the caller, and the
/// sources keep the same rule for their own use. A dispatcher that runs a delivery turn or posted work before
/// <see cref="IOahuDispatcher.TryPost"/> returns on its own thread, or off its thread, is a fault too, and the turn or
/// the work does not run. The limits on delivery turns can also raise faults as described above.
/// The loop hands each fault once to its <see cref="IOahuFaultSink"/>, on the thread where it was raised, by calling
/// <see cref="IOahuFaultSink.HandleFatalFault"/> with the fault, its stack trace untouched, before it reads anything
/// of the fault's own. The thread is a foreground thread during that call, so the app's main thread returning does
/// not end the process first. In an app that call ends the process there and then, and does not return. Nothing is
/// posted and nothing is thrown, so a fault unwinds nothing: not the loop, not the app's code, and not the native code
/// that called in. If the sink throws, the loop ends the process itself, with a fail-fast that names the fault's type
/// and what the sink threw. So a fault on a loop that has stopped, as it does while an app shuts down, still ends the
/// process.
/// </para>
/// <para>
/// A sink that returns from <see cref="IOahuFaultSink.HandleFatalFault"/>, as a test's does, leaves the loop faulted. A turn
/// that faults at any delivery limit drops its remaining entries. For other faults, the running turn continues with
/// the entries already queued. Afterwards the faulted loop takes no more work and runs no more turns.
/// </para>
/// <para>
/// <b>Threads.</b> Create the loop on its thread. Any thread can dispose it, check the thread, post work, report a
/// fault, or inspect a diagnostic with <see cref="GetFirstFault"/> and <see cref="IsFirstFaultDiagnostic"/>. All
/// other operations run on the loop's thread. When posting work or reporting a fault from another thread, the loop
/// calls the dispatcher's <see cref="IOahuDispatcher.IsOnThread"/> and <see cref="IOahuDispatcher.TryPost"/> and the
/// sink's <see cref="IOahuFaultSink.HandleFatalFault"/> as needed. The loop takes no lock of its own on these paths.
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

    private const string ValueCodeMessage =
        "An exporter was used while Oahu was running code that reads or writes a value. That code only reads: it " +
        "must not use Oahu, and must not run a nested run loop.";

    private const string InsideTryPostMessage =
        "An exporter was used from inside IOahuDispatcher.TryPost. TryPost only queues the action: on the " +
        "dispatcher's thread it must not call into an exporter, or run the run loop. A dispatcher that closes its " +
        "screens as it stops taking work returns false first and disposes their exporters once TryPost has returned, " +
        "or disposes the loop, which it may do inside TryPost.";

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

    // Cached, so that a worker's Dispose allocates nothing to ask the loop's thread to drop what it holds.
    private readonly Action _postedDrop;

    // Stopped, Faulted and Disposed. Read and written on any thread, with Volatile and Interlocked.
    private int _state;

    // Diagnostics carry this identity so that keeping one does not keep its issuing loop alive.
    private readonly object _diagnosticOrigin = new();

    // The first fault raised, set before the sink is called.
    private Exception? _firstCause;

    // Read and written on the loop's thread only. _turnRunning is true while a run, of a turn or of posted work, is in
    // progress.
    private bool _turnPosted;
    private bool _turnRunning;
    private bool _countKeyedListOperations;
    private int _observerDeliveries;
    private int _queuedKeyedListOperations;

    // True while the loop's thread is inside the dispatcher's TryPost, for a post of this loop's. TryPost only queues:
    // a run of the loop's that starts there, and a call into an exporter, are faults. A worker's post leaves it alone,
    // since the loop's thread may run what a worker posted before the worker's TryPost returns. The loop's thread only.
    private bool _insideTryPost;

    // What runs once what is being delivered now has reached the screen, each with what the loop calls in its place
    // when it drops it, as WhenDelivered says. The loop's thread only.
    private List<(Action Run, Action Dropped)>? _whenDelivered;

    // Core cleanup that must follow every settlement callback for this delivery.
    private List<Action>? _afterDelivery;

    private bool HasDeliveryActions => _whenDelivered is not null || _afterDelivery is not null;

    // How many native calls are in progress on the loop's thread, in either direction: a call the native side makes
    // into an exporter, and a message an exporter is handing to the native side.
    private int _nativeCalls;

    // Kept until the outer call and its turn unwind. These are host-owned resources whose cleanup can
    // still run on a dispatcher serving shutdown after ordinary work has stopped.
    private List<Action>? _screenCloses;

    // True while an exporter runs code that reads or writes a value. The loop's thread only.
    private bool _valueCode;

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
            _postedDrop = RunPostedDrop;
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
    /// disposed is still the thread's loop, and drops what it is given. A lookup that finds the loop ended in any way
    /// drops what it holds, as the loop's own places do: a stopped loop gets no posted drop.
    /// </summary>
    internal static OahuLoop? ForCurrentThread
    {
        get
        {
            var loop = t_current;
            if (loop is null)
                return null;

            if (!loop.Is(Disposed))
            {
                loop.DropWorkIfEnded();
                return loop;
            }

            loop.Unregister();
            return null;
        }
    }

    /// <summary>
    /// Returns a diagnostic for the first fault raised on this loop, or <see langword="null"/> while the loop has
    /// never faulted. Any thread.
    /// </summary>
    /// <remarks>
    /// Its message names the type of the first fault, and its inner exception is that fault, from the moment it is
    /// raised. Each call returns a fresh exception for the caller. Inspecting it leaves the fault untouched.
    /// </remarks>
    public OahuFaultException? GetFirstFault()
    {
        if (!Is(Faulted))
            return null;

        // Set before the Faulted bit.
        var cause = Volatile.Read(ref _firstCause)!;
        return new OahuFaultException(EndMessage(cause), cause)
        {
            DiagnosticOrigin = _diagnosticOrigin,
        };
    }

    /// <summary>Whether <paramref name="fault"/> was returned by this loop's <see cref="GetFirstFault"/>. Any thread.</summary>
    public bool IsFirstFaultDiagnostic(OahuFaultException? fault) =>
        ReferenceEquals(fault?.DiagnosticOrigin, _diagnosticOrigin);

    /// <summary>Whether the caller is on the loop's thread. Any thread.</summary>
    internal bool IsOnThread => _dispatcher.IsOnThread;

    internal bool InNativeCall => _nativeCalls > 0;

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
    /// Whether the loop was disposed or has stopped: it delivers nothing more, and a turn that is running ends after
    /// the entry it is running. A loop that is only faulted is neither. Any thread.
    /// </summary>
    internal bool IsDisposedOrStopped => Is(Disposed | Stopped);

    /// <summary>
    /// How the loop ends the process itself, when the sink threw as it handled a fault or handling it went wrong in a way
    /// it does not expect: <see cref="Environment.FailFast(string)"/>. Only the core's tests replace it, to see that it
    /// was called.
    /// </summary>
    internal Action<string> FailFast { get; set; } = Environment.FailFast;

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
    /// What the loop holds belongs to its thread, and only that thread can drop it. So the first call on another
    /// thread posts one drop to the loop's thread through the dispatcher's <see cref="IOahuDispatcher.TryPost"/>, as a
    /// UI framework posts its own shutdown to its thread. The drop runs in the next pass of the thread's run loop,
    /// wherever the thread is then, even inside a turn or in a nested run loop: dropping delivers nothing. The thread
    /// drops sooner if it finds the loop ended first: when the turn running then stops, or when code on the thread
    /// uses a bound source in an operation that checks its thread, queues or posts work on the loop, runs a turn or
    /// work posted earlier, or looks for its loop. What Oahu's own sources hold for the loop, such as the occurrences
    /// an event source holds for its first observer, is dropped with the queue. The next lookup or creation of a loop
    /// on that thread clears the old registration.
    /// </para>
    /// <para>
    /// A dispatcher that refuses the drop, or throws, has stopped taking work, so nothing more runs on that thread for
    /// the loop to drop: this ignores it, throws nothing, and does not mark the loop stopped. A dispatcher that runs
    /// the drop off the loop's thread, or inside <see cref="IOahuDispatcher.TryPost"/> on that thread, breaks the rule
    /// for all posted work, and it is the same fault as for other posted work run there: off the thread nothing is
    /// dropped, and inside <see cref="IOahuDispatcher.TryPost"/> the fault's report drops what the loop holds.
    /// </para>
    /// <para>
    /// A loop that ends releases nothing that an observer holds. A derived state stops watching its inputs when its
    /// last observer leaves, whether or not its loop has ended, so whoever owns the subscriptions disposes them: for
    /// a screen, its exporter does when it is disposed.
    /// </para>
    /// <para>
    /// Disposing a loop again does nothing and posts nothing, except that the first call on the loop's thread, after
    /// one on another thread, drops there what that one could not touch. A call on the loop's own thread drops at
    /// once and posts nothing.
    /// </para>
    /// </remarks>
    public void Dispose()
    {
        var before = Interlocked.Or(ref _state, Disposed);
        if (ReferenceEquals(t_current, this))
        {
            Unregister();
            return;
        }

        // Off the loop's thread, which alone can drop what the loop holds: the first call asks that thread to, as a
        // UI framework's shutdown is posted to its own thread. The loop has ended whatever the dispatcher does with
        // the post, so a refusal or a throw changes nothing, and Dispose throws nothing for it.
        if ((before & Disposed) != 0)
            return;

        try
        {
            _dispatcher.TryPost(_postedDrop);
        }
        catch (Exception)
        {
            // The dispatcher has stopped taking work: nothing more runs on the loop's thread for the loop to drop.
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
            DropWork();
            return;
        }

        _queue.Enqueue(entry);
        PostTurn();
    }

    // Posts a delivery turn, unless one is posted or running already.
    private void PostTurn()
    {
        if (_turnPosted || _turnRunning)
            return;

        // Set before posting, so that a source changed from inside TryPost finds the turn posted and posts no other.
        _turnPosted = true;
        var accepted = TryPostOrStop(_postedTurn);
        if (!accepted)
            _turnPosted = false;

        // A refusal stops the loop, and a run started inside TryPost faults it: either way the queue goes. No turn is
        // running here, since the loop posts a turn only between turns.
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
        if (TakesWork)
            TryPostOrStop(() => RunPostedWork(action));

        // On the loop's thread the end is checked last, after the dispatcher's TryPost, and on every way out: a worker
        // may have ended the loop before this call, or during it, and a refusal stops it. A worker's call leaves the
        // loop's state alone.
        if (ReferenceEquals(t_current, this))
            DropWorkIfEnded();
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
    /// Marks the start of screen creation, a call from the native side into an exporter, or a message handed
    /// to the native side. The loop's thread only. Each is ended with <see cref="ExitNativeCall"/>.
    /// </summary>
    /// <returns>
    /// Whether no other native call is in progress, in either direction. Screen creation and calls from the native
    /// side pass this to <see cref="ExitNativeCall"/>. A drain during a run leaves delivery to the running turn.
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
    /// Ends a native call. When screen creation or a call from the native side is outermost, it runs a delivery
    /// turn first, so the screen has received the changes when the call returns.
    /// </summary>
    /// <remarks>
    /// When an outermost call drains outside a run, the actions given to
    /// <see cref="WhenDelivered"/> run after its drain, as the last phase of the delivery. When the last native call
    /// ends outside a run, work the dispatcher reached during it is posted again, to run in a later pass: none of it
    /// ran inside the call. A turn is posted too, if entries are still queued.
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
            try
            {
                // Only after a drain: what a message handed out outside a run led to is delivered by the turn the loop
                // posts when the message's call ends, and the actions wait for that turn's end.
                if (drain && !_turnRunning && HasDeliveryActions)
                {
                    // A run of their own, so that what they let the dispatcher reach waits, as it does inside a turn.
                    // They throw nothing, as WhenDelivered requires. Should one throw all the same, as for want of
                    // memory, the run still ends and the call is still counted out, so the loop is not left in a run
                    // that holds every later turn and all posted work back for good.
                    _turnRunning = true;
                    try
                    {
                        FinishDelivery(dropped: false);
                    }
                    finally
                    {
                        _turnRunning = false;
                    }
                }
            }
            finally
            {
                if (--_nativeCalls == 0 && !_turnRunning)
                    ReleaseDeferred();
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> on the loop's thread once what is being delivered now has reached the screen:
    /// when the delivery turn running ends, or, inside a native call, when the outermost one ends, after its drain. A
    /// message handed out outside a run has no drain, so inside one the action waits for the end of the turn the loop
    /// posts when the message's call ends. The loop's thread only, inside a turn or a native call.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The actions are the last phase of the delivery, and run before it has ended: before the turn has, or before the
    /// outermost native call has, as a run of their own. So what the dispatcher reaches while they run, as in a nested
    /// run loop their code pumps, waits as it does inside any run. Posted work is posted again once they have run, and
    /// entries they queue are delivered in a turn the loop then posts. Nothing that the dispatcher reaches while they run
    /// is delivered before they have seen what the delivery left.
    /// </para>
    /// <para>
    /// The actions run in the order given, each once. An action must not throw: it raises what goes wrong as a fault
    /// itself. One given while they run waits for the next such point, which the turn the loop then posts reaches.
    /// </para>
    /// <para>
    /// A loop that ends drops the actions that have not run, where it drops its queue: no delivery is left for them
    /// to wait for, and the loop must not keep what they belong to. It calls <paramref name="dropped"/> for each
    /// then, once, on its own thread, so that what an action belongs to keeps nothing for a run that will not come.
    /// The loop drops its work inside a turn, a source's operation or a source's binding lock, so
    /// <paramref name="dropped"/> is Oahu's own code, runs none of the app's, and does not throw. An action that
    /// runs looks for itself whether the loop still takes work.
    /// </para>
    /// </remarks>
    /// <param name="action">What runs once the delivery has reached the screen.</param>
    /// <param name="dropped">What the loop calls in its place when it ends first.</param>
    internal void WhenDelivered(Action action, Action dropped)
    {
        Debug.Assert(_dispatcher.IsOnThread, "Callers are on the loop's thread.");
        Debug.Assert(_turnRunning || _nativeCalls > 0, "Something is being delivered, or a native call will drain.");
        (_whenDelivered ??= []).Add((action, dropped));
    }

    /// <summary>
    /// Releases core state after the delivery and all its settlement callbacks, or when that delivery is dropped.
    /// Called on the loop thread during a native call or a turn. The release runs no application code and cannot throw.
    /// </summary>
    internal void AfterDelivery(Action release)
    {
        Debug.Assert(_dispatcher.IsOnThread, "Callers are on the loop's thread.");
        Debug.Assert(_turnRunning || _nativeCalls > 0, "Something is being delivered, or a native call will drain.");
        (_afterDelivery ??= []).Add(release);
    }

    private void FinishDelivery(bool dropped)
    {
        if (!HasDeliveryActions)
            return;

        Debug.Assert(dropped || _turnRunning, "Settlement callbacks run inside delivery.");
        var settlements = _whenDelivered;
        var releases = _afterDelivery;
        // Anything registered while these run belongs to the next delivery.
        _whenDelivered = null;
        _afterDelivery = null;
        try
        {
            if (settlements is not null)
            {
                foreach (var (run, drop) in settlements)
                {
                    if (dropped)
                        drop();
                    else
                        run();
                }
            }
        }
        finally
        {
            if (releases is not null)
            {
                foreach (var release in releases)
                    release();
            }
        }
    }

    // A native close must wait for a later UI pass, even if the loop stops delivering app work.
    internal void DeferScreenClose(Action close)
    {
        Debug.Assert(_dispatcher.IsOnThread && InNativeCall);
        (_screenCloses ??= []).Add(close);
    }

    // Once a run or the last native call has ended: posts a turn for entries still queued, as a posted turn that
    // arrived while value code ran delivered none of them, and for actions given to WhenDelivered that have not run,
    // as those given while the last phase ran or during a message handed out outside a run. Then posts again the work
    // the dispatcher reached meanwhile. On a loop that has ended, drops them all.
    private void ReleaseDeferred()
    {
        if (_screenCloses is { } closes)
            PostScreenCloses(closes);

        if (DropWorkIfEnded())
            return;

        if (_queue.Count > 0 || HasDeliveryActions)
            PostTurn();
        PostWaiting();
    }

    private void PostScreenCloses(List<Action> closes)
    {
        _screenCloses = null;
        // A refused post leaves ownership with the host for an explicit UI-thread shutdown close.
        TryPostOnOwner(() => RunScreenCloses(closes));
    }

    private void RunScreenCloses(List<Action> closes)
    {
        if (!_dispatcher.IsOnThread)
        {
            RaiseTraced(PostedWorkOffThreadMessage);
            return;
        }
        if (_insideTryPost)
        {
            RaiseTraced(PostedWorkRanInsideTryPostMessage);
            return;
        }
        if (InNativeCall || _turnRunning)
        {
            // A different call or turn pumped the dispatcher. Its exit posts these again.
            (_screenCloses ??= []).AddRange(closes);
            return;
        }

        foreach (var close in closes)
            close();
    }

    private void PostWaiting()
    {
        while (_waiting.TryDequeue(out var waiting))
            Post(waiting);
    }

    /// <summary>
    /// Marks the start of value code: code an exporter runs to read or write a value, such as a method's argument
    /// reader or a stream's codec. The loop's thread only.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Until what it returns is disposed, <see cref="CheckExporterCall"/> refuses every call. Value code only reads:
    /// it must not use Oahu. Disposing puts back what was there, so value code that starts inside value code does
    /// not end it early.
    /// </para>
    /// <para>
    /// Value code is a run in one sense: a delivery turn or posted work that the dispatcher reaches while it runs, as
    /// in a nested run loop the code pumps, waits. It always runs inside a turn or a native call, and what waited
    /// waits for that to end, as it does there anyway. The end of value code releases nothing: releasing calls the
    /// dispatcher, which is code of the app, and the caller is not done with what the value code gave it. So a
    /// message an exporter hands out starts its native call before its codec runs, not after.
    /// </para>
    /// </remarks>
    /// <returns>The end of the value code, to dispose on every way out of it.</returns>
    internal ValueCode EnterValueCode()
    {
        Debug.Assert(_dispatcher.IsOnThread, "Callers check the thread first.");
        Debug.Assert(_turnRunning || _nativeCalls > 0, "Value code runs inside a turn or a native call, whose end releases what waited.");
        var outer = _valueCode;
        _valueCode = true;
        return new ValueCode(this, outer);
    }

    private void ExitValueCode(bool outer) => _valueCode = outer;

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

    /// <summary>
    /// Raises a fault unless the caller may call into an exporter now: it is on the loop's thread, no value code is
    /// running, and the thread is not inside the dispatcher's TryPost for a post of the loop's. Any thread.
    /// </summary>
    /// <remarks>
    /// Every way into an exporter asks this first, so the one check covers them all, for every exporter of the loop.
    /// The fault is reported and thrown as <see cref="CheckThread"/> does it.
    /// </remarks>
    /// <param name="offThreadMessage">The fault's message when the caller is on another thread.</param>
    /// <exception cref="OahuFaultException">
    /// The caller is not on the loop's thread, or is code that reads or writes a value, or something that code let
    /// in by running a nested run loop, or is the dispatcher's TryPost.
    /// </exception>
    internal void CheckExporterCall(string offThreadMessage)
    {
        CheckThread(offThreadMessage);
        if (_valueCode)
            ThrowReported(ValueCodeMessage);
        if (_insideTryPost)
            ThrowReported(InsideTryPostMessage);
    }

    private void ThrowIfOffThread(string message)
    {
        if (!_dispatcher.IsOnThread)
            ThrowReported(message);
    }

    // Reports a fault with the stack trace of this call, and throws a second one, marked as reported, to the caller.
    // Never inlined, so the trace starts at this frame on every runtime and tier, as for RaiseTraced.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowReported(string message)
    {
        var reported = new OahuFaultException(message, Where());
        RaiseFault(reported);

        var thrown = new OahuFaultException(message);
        _reported.TryAdd(thrown, s_reportedMark);
        throw thrown;
    }

    /// <summary>
    /// Raises a fault: faults the loop and, unless the fault was raised already, hands it to the sink, which ends the
    /// app. In an app it does not return. Any thread; it takes no lock of its own. Nothing escapes it but the
    /// <see cref="ArgumentNullException"/> for a null fault.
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
            // Report catches what the sink throws, so only something like running out of memory gets here. The fault
            // must still end the app, and the caller must not be thrown something it did not do. Neither exception is
            // formatted: that would run the app's code.
            FailFast(
                EndMessage(fault) + " The loop could not hand it to the fault sink: " + TypeName(unexpected) + ".");
        }
    }

    /// <summary>
    /// Whether this loop has reported <paramref name="exception"/> as a fault: raised it, or thrown it to the code
    /// that broke a rule. Such an exception that a method lets go is not a failure. Any thread.
    /// </summary>
    /// <param name="exception">The exception.</param>
    /// <returns><see langword="true"/> if this loop reported it as a fault.</returns>
    internal bool HasReported(Exception exception) => _reported.TryGetValue(exception, out _);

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
        if (HasReported(failure))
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
    /// Ends the process after a fault, the way a fault ends an app unless its host has another: it calls
    /// <see cref="Environment.FailFast(string)"/> with a message that names the type of <paramref name="cause"/>. It
    /// does not return. Any thread.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is what <see cref="IOahuFaultSink.HandleFatalFault"/> does unless a sink implements it. A sink that does
    /// something of its own first, such as writing to the platform's log, calls this last.
    /// </para>
    /// <para>
    /// It reads nothing of the fault but the name of its type, which runs none of the app's code, and for an
    /// <see cref="OahuFaultException"/> or an <see cref="Wire.OahuFormatException"/>, the message Oahu wrote. The
    /// message is "An Oahu fault ended the app: ", then the type's full name, then that message if there is one. Any
    /// other fault, such as what a codec let go from the writer, is named by its type alone. It runs no handlers: it
    /// does not raise <see cref="AppDomain.UnhandledException"/>, so crash reporting that hooks that event does not see
    /// the fault, and
    /// nothing the app does keeps the process running. So the fault's own <see cref="Exception.Message"/> and
    /// <see cref="Exception.ToString"/> cannot keep it from ending, whatever they would do. A host that wants the
    /// platform's crash reporting to see the fault implements <see cref="IOahuFaultSink.HandleFatalFault"/>, which has
    /// it.
    /// </para>
    /// <para>
    /// The runtime still decides when a fail-fast ends the process. On NativeAOT, a fail-fast waits for another thread
    /// that is already writing crash information.
    /// </para>
    /// </remarks>
    /// <param name="cause">The fault, as <see cref="IOahuFaultSink.HandleFatalFault"/> received it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="cause"/> is null.</exception>
    [DoesNotReturn]
    public static void EndProcess(Exception cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        Environment.FailFast(EndMessage(cause));
    }

    // The message of the end of the app for the cause. It names the cause's type, and runs no code of the app's: it reads
    // the message only of an exception of Oahu's own, a sealed type that only Oahu creates, with a message Oahu wrote.
    private static string EndMessage(Exception cause) =>
        "An Oahu fault ended the app: " + TypeName(cause) +
        (cause is OahuFaultException or Wire.OahuFormatException ? ": " + cause.Message : ".");

    // The full name of the exception's type. It runs no code of the app's.
    private static string TypeName(Exception exception)
    {
        var type = exception.GetType();
        return type.FullName ?? type.Name;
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
    // loop ended: it drops the waiting work, the queue and what waits for a delivery to reach the screen, and has
    // Oahu's own sources drop what they hold for the loop. A run in progress on a loop that is only faulted keeps the
    // queue, which RunTurn still finishes, and what waits for the end of that run.
    //
    // It runs none of the app's code, and no code of a state that is not Oahu's own, so it is safe inside a turn, a
    // source's operation or a source's binding lock.
    private void DropWork()
    {
        _waiting.Clear();
        if (!_turnRunning || Is(Disposed | Stopped))
        {
            DropEntries();

            // No delivery is left to wait for. The actions are an exporter's, and through it a screen's: a loop that
            // has ended must not keep them, and the exporter must not keep what it held for them.
            FinishDelivery(dropped: true);
        }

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

        // The runtime ends the process, as if the app had ended well, once no foreground thread is left, and does
        // not wait for a background thread. So the thread is a foreground thread for as long as the sink has the
        // fault: the app's main thread may return meanwhile, and the sink still ends the process. Only in a test does
        // the report end, with a sink that returns or an exception that leaves it: the thread is then what it was.
        var thread = Thread.CurrentThread;
        var background = thread.IsBackground;
        if (background)
            thread.IsBackground = false;

        // The sink has the fault before anything of the fault's own is read: its Message and ToString are the app's
        // code, and can raise another fault. Nothing on the fault's way here runs the app's code or reads the thread's
        // cultures. Hooks the app put on the runtime itself, first-chance handlers and event listeners on the runtime's
        // event sources, run wherever the runtime runs them, and are outside that: docs/loop.md says so.
        try
        {
            _faultSink.HandleFatalFault(fault);
        }
        catch (Exception sinkFailure)
        {
            // A sink ends the app or returns. One that throws has done neither, and what it threw must not go on
            // through whatever raised the fault, so the loop ends the process itself. Neither exception is formatted:
            // that would run the app's code.
            FailFast(EndMessage(fault) + " The fault sink threw " + TypeName(sinkFailure) + " as it handled it.");
        }
        finally
        {
            if (background)
                thread.IsBackground = true;
        }
    }

    private void RunPostedTurn()
    {
        if (!_dispatcher.IsOnThread)
        {
            RaiseTraced(PostedTurnOffThreadMessage);
            return;
        }

        if (_insideTryPost)
        {
            // Not run here: that would deliver during the call that posted, whether this turn was what it posted or
            // the dispatcher ran an older post. The fault leaves the loop faulted, and its report on this thread drops
            // the queue.
            RaiseTraced(PostedTurnRanInsideTryPostMessage);
            return;
        }

        // A loop that has ended drops what it holds here, even inside a run or value code: a nested run loop that
        // reaches this turn is the loop's thread looking at the loop, and nothing it holds can be delivered any more.
        _turnPosted = false;
        if (DropWorkIfEnded())
            return;

        // Not inside a run, which delivers what is queued itself, and not while value code runs, which only reads:
        // what is queued then waits for the end of the native call or the value code it is inside.
        if (_turnRunning || _valueCode)
            return;

        RunTurn();
    }

    // The drop a worker's Dispose posts. It drops what the loop holds wherever the loop's thread is: inside a run, value
    // code or a native call, since dropping delivers nothing. The thread's registration is cleared where it always is,
    // at the next lookup or creation of a loop there. A dispatcher that runs it where it runs no posted work breaks the
    // same rule as for other posted work, and it is the same fault: off the loop's thread, where it drops nothing, and
    // inside the dispatcher's TryPost on the loop's thread, where the fault's report drops it all.
    private void RunPostedDrop()
    {
        if (!_dispatcher.IsOnThread)
        {
            RaiseTraced(PostedWorkOffThreadMessage);
            return;
        }

        if (_insideTryPost)
        {
            // Not run here, as no work of the loop's is. Only a post made as this thread's own loop sets the flag, so
            // the fault's report drops what the loop holds; a lookup that has let the loop go since dropped it then.
            RaiseTraced(PostedWorkRanInsideTryPostMessage);
            return;
        }

        DropWork();
    }

    // Posts an action to the dispatcher. A dispatcher that refuses it, or throws, has stopped taking work, and so the
    // loop stops. The owner-thread caller drops the queue at the end of its posting path.
    //
    // On the loop's thread the post is inside TryPost until it returns, and a post made from inside it puts back, as
    // it returns, that the outer one still is. The thread's own loop says it is the loop's thread, with no call to
    // IsOnThread, which is the dispatcher's code. A worker's post leaves the flag alone.
    private bool TryPostOrStop(Action action)
    {
        if (!ReferenceEquals(t_current, this))
            return PostToDispatcher(action);

        return TryPostOnOwner(action);
    }

    // The caller can know it is on the owner thread even after disposal unregistered this loop.
    private bool TryPostOnOwner(Action action)
    {
        var outer = _insideTryPost;
        _insideTryPost = true;
        try
        {
            return PostToDispatcher(action);
        }
        finally
        {
            _insideTryPost = outer;
        }
    }

    private bool PostToDispatcher(Action action)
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

    private void RunPostedWork(Action action)
    {
        if (!_dispatcher.IsOnThread)
        {
            RaiseTraced(PostedWorkOffThreadMessage);
            return;
        }

        if (_insideTryPost)
        {
            // Not run here, whether this work was what the call posted or the dispatcher ran an older post.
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
        // Nor while value code runs, which only reads. Otherwise it starts a run of its own.
        if (_turnRunning || _nativeCalls > 0 || _valueCode)
        {
            _waiting.Enqueue(action);
            return;
        }

        RunTurn(action);
    }

    // Raises a fault the loop detected itself, with the stack trace of the call that detected it. Never inlined, so the
    // trace starts at this frame on every runtime and tier, as for ThrowReported.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RaiseTraced(string message) => RaiseFault(new OahuFaultException(message, Where()));

    // The frames of the call that broke a rule, from the method that asks: taken, and not made into text, which would
    // read the thread's UI culture before the sink has the fault. Taking them runs none of the app's code and reads no
    // culture. It can still fail for want of memory, and then the fault goes on without them: the sink must have it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static StackTrace? Where()
    {
        try
        {
            return new StackTrace(skipFrames: 1, fNeedFileInfo: false);
        }
        catch (Exception)
        {
            return null;
        }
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
            // The last phase of the delivery, while the run is still in progress. Inside a native call it waits for
            // the outermost call's return. An action that throws all the same, against WhenDelivered's rule, still
            // lets the run end below, as in the native call's exit.
            try
            {
                if (_nativeCalls == 0)
                    FinishDelivery(dropped: false);
            }
            finally
            {
                EndTurn(counted);
            }
        }
    }

    // The end of a run: it is no longer in progress, what it dropped and released is done, and the work the dispatcher
    // reached during it is posted again.
    private void EndTurn(bool counted)
    {
        _turnRunning = false;
        _countKeyedListOperations = counted;
        DeliveryLimitExceeded = false;
        DropWorkIfEnded();

        // Work the dispatcher reached during this run is posted again, in the order it arrived, to run in a later pass.
        // Post drops it if the loop no longer takes work, and a refused post stops the loop. While a native call is in
        // progress the work goes on waiting, for the outermost call's return.
        if (_nativeCalls == 0)
            ReleaseDeferred();
    }

    /// <summary>The end of value code that <see cref="EnterValueCode"/> started.</summary>
    internal readonly ref struct ValueCode(OahuLoop loop, bool outer)
    {
        /// <summary>Ends the value code: the loop is as it was when this one started.</summary>
        public void Dispose() => loop.ExitValueCode(outer);
    }
}

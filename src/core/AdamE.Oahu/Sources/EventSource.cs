using System.Diagnostics;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>
/// Events a view model owns and publishes: the source behind an <see cref="IOahuEvents{T}"/> of a contract, such as a
/// message to show once.
/// </summary>
/// <remarks>
/// <para>
/// <b>Delivery.</b> An occurrence is delivered once to each observer that was subscribed when it was published, in the
/// order published, unless that observer's subscription is disposed first. Nothing is replayed: a later observer
/// receives only what is published after it subscribed. Occurrences are never merged: two publishes are two deliveries,
/// even when their values are equal. A publish while the source has no observers reaches no one, and queues nothing.
/// The events never complete and never fail.
/// </para>
/// <para>
/// <b>Holding.</b> All of this describes a source made with no argument. One made with a capacity,
/// <see cref="EventSource{T}(int)"/>, holds what is published before its first observer and delivers it to that
/// observer, and differs until that is done as its constructor says.
/// </para>
/// <para>
/// <b>When.</b> Observers receive an occurrence in a delivery turn of the source's loop, never during
/// <see cref="Publish"/>. A publish made while a delivery turn is running is delivered in that turn; any other publish
/// is delivered in the next turn. The source has one place in the loop's queue, set when its first pending occurrence
/// is published; an occurrence published while the source is already queued is delivered at that place, after the
/// source's earlier occurrences.
/// </para>
/// <para>
/// <b>Disposal.</b> Disposing a subscription stops all delivery to it at once, also later in a delivery that is
/// running, and also when the observer disposes it during its own callback. Disposing it again on the loop's thread
/// does nothing.
/// </para>
/// <para>
/// <b>The loop and threads.</b> The source binds and keeps to its loop as <see cref="StateSource{T}"/> does, with a
/// publish in place of a change: it binds at its first subscribe, publish or reported fault on a thread that has a
/// loop, and never binds to another. <see cref="Subscribe"/> on a thread with no loop, before the source is bound,
/// throws an <see cref="InvalidOperationException"/> and subscribes nothing. <see cref="Publish"/> there drops the
/// occurrence, since no one can have subscribed yet, and leaves the source unbound. Once the source is bound,
/// publishing, subscribing or disposing a subscription on another thread is a fault: it is reported to the loop's host,
/// the caller is thrown an <see cref="OahuFaultException"/>, and nothing is published, subscribed or disposed.
/// <see cref="ReportFault"/>, for when what publishes the events has failed for good, may be called on any thread.
/// </para>
/// <para>
/// <b>A source follows its loop.</b> Once its loop has stopped, faulted or been disposed, <see cref="Publish"/> does
/// nothing and <see cref="Subscribe"/> succeeds, but the observer receives nothing, and nothing is thrown. On another
/// thread they are still faults. When the loop drops a delivery, the source releases its pending occurrences.
/// </para>
/// <para>
/// <b>Observer exceptions.</b> An exception an observer throws is a fault of the loop, as for
/// <see cref="StateSource{T}"/>; it is not thrown to the code that published. Where the fault does not end the process,
/// as in a test, the turn skips the remaining observers.
/// </para>
/// </remarks>
/// <typeparam name="T">The type of each occurrence's value: a type a contract value may have.</typeparam>
public sealed class EventSource<T> : IOahuEvents<T>, IOahuLoopEntry, IOahuExporterSource<T>
{
    private static readonly bool CountEligibilityChecks =
        AppContext.TryGetSwitch("AdamE.Oahu.CountEventEligibilityChecks", out var enabled) && enabled;

    private const string NoLoopMessage =
        "An EventSource was subscribed to on a thread that has no Oahu loop. A source binds to the loop of the thread " +
        "it is first subscribed to or published to on: subscribe on the UI thread.";

    private const string PublishedOffThreadMessage =
        "An EventSource was published to off its loop's thread. A source is published to only on the thread of the " +
        "loop it is bound to: the UI thread.";

    private const string SubscribedOffThreadMessage =
        "An EventSource was subscribed to off its loop's thread. A source is subscribed to only on the thread of the " +
        "loop it is bound to: the UI thread.";

    private const string DisposedOffThreadMessage =
        "A subscription to an EventSource was disposed off its loop's thread. A subscription is disposed only on the " +
        "thread of the loop its source is bound to: the UI thread.";

    private const string ReportedNoLoopMessage =
        "A fault was reported through an EventSource that is not bound to a loop, on a thread that has no Oahu loop. " +
        "There is no host to report it to: subscribe to the source on the UI thread first, or report there.";

    // In the order subscribed. A subscription disposed during a callback stays here, marked, until the end of
    // that occurrence, so the indexes hold. The loop's thread only. Its monitor is also the binding lock, as in
    // StateSource: taken only while the source is unbound, so the bound path takes no lock.
    private readonly List<Subscription> _subscriptions = [];

    // The occurrences published and not yet delivered, each with its number. Its array is reused, so publishing
    // allocates nothing once it has grown. The loop's thread only.
    private readonly Queue<(long Number, T Occurrence)> _pending = new();

    // Written once, under the binding lock, by the first subscribe, publish or reported fault on a thread that has a
    // loop; read on any thread, with Volatile.Read.
    private OahuLoop? _loop;

    // The number of the last occurrence queued. A subscription remembers it as it subscribes, and receives only
    // occurrences with a greater number. The loop's thread only.
    private long _published;

    // The subscriptions not disposed. The list also holds, during a delivery, those disposed in it. The loop's thread
    // only.
    private int _live;

    // The loop's thread only.
    private bool _queued;
    private bool _delivering;

    // The most occurrences the source holds for its first observer, or 0 for a source that holds nothing.
    private readonly int _capacity;

    // The occurrences held, while the source is holding: from its creation, if it holds at all, until its first
    // subscription or the end of its loop. Null from then on. Read and written under the binding lock while the
    // source is unbound, and on the loop's thread once it is bound.
    private Queue<T>? _held;

    // True while the source waits: from a first subscription that found occurrences held until its release has run or
    // its loop has ended. What is published meanwhile is kept in _pending, behind the held occurrences, and the
    // source is not queued. The loop's thread only.
    private bool _waiting;

    // Registered with the loop while the source is bound and still holds occurrences, or keeps them while it waits:
    // the loop calls it wherever its thread finds the loop ended, so that a source that outlives its loop does not go
    // on holding values no one can receive. Null while not registered. The loop's thread only.
    private Action? _dropAtLoopEnd;

    /// <summary>Creates a source of events.</summary>
    /// <remarks>The source is not bound to a loop yet: it binds at its first subscribe, publish or reported fault.</remarks>
    public EventSource()
    {
    }

    /// <summary>
    /// Creates an event source that holds what is published before its first observer, and delivers it to that
    /// observer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The source keeps the newest <paramref name="hold"/> occurrences published before its first subscription that
    /// succeeds: when it holds that many, publishing another drops the oldest, and nothing says so. Choose a capacity
    /// that fits what the view model publishes while it is set up, and hold only what can wait.
    /// </para>
    /// <para>
    /// The first observer receives the held occurrences once each, in the order published, and no one after it
    /// does. They are not delivered during <see cref="Subscribe"/>: the source posts its release to the loop's
    /// thread, as <see cref="Hosting.OahuLoop"/> posts a turn, and the held occurrences are delivered once that has
    /// run, in a later pass of the thread's run loop. What is published while the source waits for its release
    /// waits too, for every observer, and is delivered after the held occurrences; the capacity does not apply to
    /// it. If nothing is held at the first subscription, there is no waiting. From then on the source behaves as one
    /// that holds nothing.
    /// </para>
    /// <para>
    /// Before the source is bound, a publish on a thread with no loop is held, where a source that holds nothing
    /// drops it, so that a view model can publish while it is set up on a thread such as a worker's. Such a publish
    /// and the binding never overlap: it either completes before the source binds, and is held, or finds the source
    /// bound and is a fault. A subscribe on a thread with no loop throws, as for any source, and leaves the source
    /// holding. If the loop stops, faults or is disposed before the release has run, the source drops what it holds.
    /// </para>
    /// </remarks>
    /// <param name="hold">The most occurrences to hold: at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hold"/> is zero or negative.</exception>
    public EventSource(int hold)
    {
        ArgumentRange.ThrowIfNegativeOrZero(hold);
        _capacity = hold;
        _held = new Queue<T>();
    }

    /// <summary>The number of subscriptions inspected during delivery when counting is enabled. For tests.</summary>
    internal long EligibilityChecks { get; private set; }

    /// <summary>The number of live subscriptions. The loop's thread only. For tests.</summary>
    internal int ObserverCount => _live;

    /// <summary>The number of occurrences not yet delivered. The loop's thread only. For tests.</summary>
    internal int PendingCount => _pending.Count;

    /// <summary>The number of occurrences held for the first observer. For tests.</summary>
    internal int HeldCount
    {
        get
        {
            lock (_subscriptions)
                return _held?.Count ?? 0;
        }
    }

    /// <summary>Publishes an occurrence. Each observer subscribed now receives it in a later delivery turn.</summary>
    /// <remarks>
    /// <para>
    /// The occurrence is never compared with another: each publish is one delivery to each observer. While the source
    /// has no observers, it reaches no one and nothing is queued. A publish made while a delivery turn is running is
    /// delivered in that turn; any other publish is delivered in the next turn.
    /// </para>
    /// <para>
    /// The first publish on a thread that has a loop binds the source to that loop. On a thread with no loop, before
    /// the source is bound, the occurrence is dropped and the source stays unbound; such a publish either completes
    /// before the source binds or is a fault, never both. Once the source's loop has stopped, faulted or been
    /// disposed, a publish on its thread does nothing.
    /// </para>
    /// <para>
    /// A source made with a capacity, <see cref="EventSource{T}(int)"/>, differs until its holding has ended. Before
    /// its first observer it holds the occurrence, also on a thread with no loop before it is bound, where it is
    /// not dropped. While it waits for its release, the occurrence waits too: it is delivered once the release has
    /// run, which can be in the release's own run, and not before, whatever turn is running or comes first.
    /// </para>
    /// </remarks>
    /// <param name="occurrence">The occurrence's value.</param>
    /// <exception cref="OahuFaultException">
    /// The source is bound and the caller is not on its loop's thread. The fault is reported too, and nothing is
    /// published.
    /// </exception>
    public void Publish(T occurrence)
    {
        var loop = Volatile.Read(ref _loop);
        if (loop is null)
        {
            loop = _capacity == 0 ? SourceLoop.Bind(_subscriptions, ref _loop, affectsDerivedReads: false) : BindOrHold(occurrence);
            if (loop is null)
                return;
        }

        loop.CheckThread(PublishedOffThreadMessage);

        if (loop.DropWorkIfEnded())
        {
            // A source follows its loop: what it held, or kept while it waited, could only be delivered through it.
            EndHolding();
            return;
        }

        if (_held is { } held)
        {
            Hold(held, occurrence);
            DropAtLoopEnd(loop);
            return;
        }

        if (_live == 0)
            return;

        // While the source waits for its release, the occurrence waits too, behind the held ones: the release queues
        // the source.
        _pending.Enqueue((++_published, occurrence));
        if (_queued || _waiting)
            return;

        _queued = true;
        loop.Enqueue(this);
    }

    /// <summary>
    /// Reports <paramref name="cause"/> as a fault of the source's loop: what publishes the events has failed for good.
    /// In an app it does not return. Any thread. As <see cref="StateSource{T}.ReportFault"/>.
    /// </summary>
    /// <remarks>No observer is told. A source that holds occurrences for its first observer drops them.</remarks>
    /// <param name="cause">What failed. It is passed on as it is.</param>
    /// <exception cref="ArgumentNullException"><paramref name="cause"/> is null. Nothing is reported.</exception>
    /// <exception cref="InvalidOperationException">
    /// The source is not bound and the calling thread has no loop, so there is no host to report to. Nothing is
    /// reported or bound.
    /// </exception>
    public void ReportFault(Exception cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        var loop = Volatile.Read(ref _loop);
        if (loop is null)
        {
            loop = Bind(ReportedNoLoopMessage);

            // What was held before the source was bound goes with the loop, as what a publish held does. Another thread
            // may have bound the source meanwhile, and then its loop's thread sees to it.
            if (loop.IsOnThread && _held is { Count: > 0 })
            {
                // A loop that has ended already has visited what was registered with it, and the report below drops
                // nothing when the cause was raised before. So the source lets go here, as a publish would.
                if (loop.DropWorkIfEnded())
                    EndHolding();
                else
                    DropAtLoopEnd(loop);
            }
        }

        loop.RaiseFault(cause);
    }

    // Returns the loop the source is bound to, binding it to this thread's if it is not bound.
    private OahuLoop Bind(string noLoopMessage) =>
        Volatile.Read(ref _loop)
        ?? SourceLoop.Bind(_subscriptions, ref _loop, affectsDerivedReads: false)
        ?? throw new InvalidOperationException(noLoopMessage);

    // A publish to a holding source that found it unbound. Under the binding lock: returns the loop to go on with,
    // the one the source is bound to now or that this publish binds it to, or null when the publish is done, because
    // it was made on a thread with no loop and is held. So such a publish either completes before the first subscribe
    // binds the source, and is held for it, or sees the source bound and takes the off-thread fault.
    private OahuLoop? BindOrHold(T occurrence)
    {
        lock (_subscriptions)
        {
            var loop = _loop;
            if (loop is not null)
                return loop;

            var here = OahuLoop.ForCurrentThread;
            if (here is null)
            {
                // Unbound, so no one has subscribed, and the source is still holding.
                Hold(_held!, occurrence);
                return null;
            }

            Volatile.Write(ref _loop, here);
            return here;
        }
    }

    // The newest occurrences, up to the capacity: the oldest goes to make room.
    private void Hold(Queue<T> held, T occurrence)
    {
        if (held.Count == _capacity)
            held.Dequeue();
        held.Enqueue(occurrence);
    }

    // The loop has ended. Nothing held or kept while waiting can be delivered any more.
    private void EndHolding()
    {
        _held = null;
        if (_waiting)
        {
            _waiting = false;
            _pending.Clear();
        }

        NothingLeftToDrop();
    }

    // Has the loop drop what the source holds or keeps, once the loop has ended. Once, on the loop's thread.
    private void DropAtLoopEnd(OahuLoop loop)
    {
        if (_dropAtLoopEnd is null)
            loop.DropOnEnd(_dropAtLoopEnd = EndHolding);
    }

    // The source holds and keeps nothing more for the loop's end to drop.
    private void NothingLeftToDrop()
    {
        if (_dropAtLoopEnd is { } drop)
        {
            _dropAtLoopEnd = null;
            _loop!.RemoveDropOnEnd(drop);
        }
    }

    // The release, posted at the first subscription that found occurrences held. It runs on the loop's thread, as a
    // run of its own and never inside another, and not at all once the loop has ended. From here the held occurrences
    // and what was published behind them are ordinary pending deliveries, and this run delivers them.
    private void Release()
    {
        if (!_waiting)
            return;

        _waiting = false;
        NothingLeftToDrop();
        if (_pending.Count == 0 || _queued)
            return;

        _queued = true;
        _loop!.Enqueue(this);
    }

    /// <summary>
    /// Subscribes <paramref name="observer"/>, which receives each occurrence published from now on, in a later
    /// delivery turn.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The first subscribe on a thread that has a loop binds the source to that loop, unless a publish or a reported
    /// fault has bound it already. The observer receives nothing during this call, nothing published before it, and
    /// never <see cref="IObserver{T}.OnCompleted"/> or <see cref="IObserver{T}.OnError"/>. Once the loop has stopped,
    /// faulted or been disposed, the subscribe succeeds and the observer receives nothing.
    /// </para>
    /// <para>
    /// For a source made with a capacity, <see cref="EventSource{T}(int)"/>, the first subscribe that succeeds is
    /// different: its observer does receive what was published before it and held, though still not during this
    /// call. They are delivered once the source's release has run, in a later pass of the loop's thread. A subscribe
    /// that throws leaves them held for the next.
    /// </para>
    /// </remarks>
    /// <param name="observer">The observer.</param>
    /// <returns>The subscription. Disposing it stops delivery to the observer at once.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="observer"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The source is not bound and the calling thread has no loop. Nothing is subscribed.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// The source is bound and the caller is not on its loop's thread. The fault is reported too, and nothing is
    /// subscribed.
    /// </exception>
    public IDisposable Subscribe(IObserver<T> observer) => SubscribeCore(observer, null);

    IDisposable IOahuExporterSource<T>.SubscribeToExporter(IObserver<T> observer, ExporterStream stream) =>
        SubscribeCore(observer, stream);

    private IDisposable SubscribeCore(IObserver<T> observer, ExporterStream? stream)
    {
        ArgumentNullException.ThrowIfNull(observer);

        var loop = Bind(NoLoopMessage);
        // Ownership first: a source bound on another thread must fault the screen's loop, not its own.
        stream?.CheckLoop(loop);
        loop.CheckThread(SubscribedOffThreadMessage);

        // The first subscription that succeeds ends the holding. An occurrence that was held has the number 0, and
        // only this subscription has a number below it to remember, so only it receives the held occurrences.
        var since = _published;
        var waits = false;
        if (_held is { } held)
        {
            _held = null;
            if (held.Count > 0 && !loop.DropWorkIfEnded())
            {
                since = -1;
                while (held.TryDequeue(out var occurrence))
                    _pending.Enqueue((0, occurrence));

                // Nothing held is delivered before the release has run, in a later pass of the thread's run loop.
                waits = true;
                _waiting = true;
                DropAtLoopEnd(loop);
            }
            else
            {
                NothingLeftToDrop();
            }
        }

        // Run stops at the first subscription whose Since is too great, so the list must stay in Since order.
        Debug.Assert(
            _subscriptions.Count == 0 || _subscriptions[^1].Since <= since,
            "Subscriptions are appended in nondecreasing Since order.");
        var subscription = new Subscription(this, observer, since);
        _subscriptions.Add(subscription);
        _live++;

        // Posted last, with the observer subscribed and the source registered for the loop's end. Posting calls the
        // host's dispatcher, which may run other work before it returns: a publish made there is for this observer
        // too. And a thread that refuses the release has stopped taking work, so the loop stops, inside this call:
        // that is not a failure of this subscribe.
        if (waits)
            loop.Post(Release);
        return subscription;
    }

    void IOahuLoopEntry.Drop()
    {
        _queued = false;
        // During delivery, Run owns the queue until its finally block, even if a later entry is dropped here.
        if (!_delivering)
            _pending.Clear();
    }

    /// <summary>Delivers the occurrences pending now, in the order published.</summary>
    void IOahuLoopEntry.Run()
    {
        _queued = false;
        var loop = _loop!;

        // Only the occurrences pending when the delivery starts: one published during it queues the source again, so it
        // is delivered later in the same turn, after the entries already queued, as a state's set is.
        var count = _pending.Count;
        _delivering = true;
        try
        {
            for (; count > 0; count--)
            {
                // With no observers left, finally can discard the rest unless a reentrant publish queued
                // another entry. In that case consume just the occurrences this run owns.
                if (_live == 0 && !_queued)
                    break;

                var (number, occurrence) = _pending.Dequeue();

                for (var i = 0; i < _subscriptions.Count; i++)
                {
                    if (CountEligibilityChecks)
                        EligibilityChecks++;

                    var subscription = _subscriptions[i];
                    // Subscriptions are appended in nondecreasing Since order, including those added by a callback.
                    if (subscription.Since >= number)
                        break;

                    if (subscription.Observer is { } observer)
                    {
                        SourceLoop.Deliver(loop, observer, occurrence);
                        if (loop.ObserverDeliveryStopped)
                            return;
                    }
                }

                // Compact between occurrences so the rest of the batch never scans these observers again.
                RemoveDisposed();
            }
        }
        finally
        {
            _delivering = false;
            // A fault or delivery limit can leave original occurrences pending. Clear them and any new occurrences
            // unless a later queued entry still owns the queue.
            if (!_queued)
                _pending.Clear();
            // A fault or delivery limit can interrupt an occurrence.
            RemoveDisposed();
        }
    }

    private void RemoveDisposed()
    {
        if (_subscriptions.Count != _live)
            _subscriptions.RemoveAll(static subscription => subscription.Observer is null);
    }

    private void Remove(Subscription subscription)
    {
        _live--;
        if (!_delivering)
            _subscriptions.Remove(subscription);
    }

    private sealed class Subscription(EventSource<T> source, IObserver<T> observer, long since) : IDisposable
    {
        // Null once disposed, so that the source holds the observer no longer.
        public IObserver<T>? Observer { get; private set; } = observer;

        // The number of the last occurrence queued before this subscription, or -1 for the first subscription to a
        // source that held occurrences, which have the number 0.
        public long Since { get; } = since;

        public void Dispose()
        {
            Volatile.Read(ref source._loop)!.CheckThread(DisposedOffThreadMessage);
            if (Observer is null)
                return;

            Observer = null;
            source.Remove(this);
        }
    }
}

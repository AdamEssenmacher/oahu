using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>
/// A state a view model owns and sets: the source behind an <see cref="IOahuState{T}"/> of a contract, such as a
/// title or a count.
/// </summary>
/// <remarks>
/// <para>
/// <b>Values.</b> <see cref="Current"/> is the value now. <see cref="Set"/> changes it at once, and observers hear of
/// the change later, in a delivery turn of the source's loop. Setting a value equal to <see cref="Current"/>, as
/// <see cref="EqualityComparer{T}.Default"/> compares them, changes nothing and queues nothing: <see cref="Current"/>
/// keeps the value it had.
/// </para>
/// <para>
/// <b>Delivery.</b> A new observer receives the current value at once, during <see cref="Subscribe"/>. After that it
/// receives a value only in a delivery turn, and only when that value differs from the last one it received. In a turn
/// the source delivers the value current when its delivery starts. So several sets between turns reach an observer as
/// one value, and a change and its reversal as none. Sources deliver in the order they first changed since the last
/// turn. A state never completes and never fails.
/// </para>
/// <para>
/// <b>Changes during a delivery.</b> An observer that sets the source during its callback changes
/// <see cref="Current"/> at once. The observers after it in this delivery still receive the value the delivery started
/// with, and every observer receives the new value later in the same turn, if it differs from the last one that
/// observer received. So each observer sees the values in the same order. An observer that subscribes during a
/// delivery receives the current value at once, during <see cref="Subscribe"/>, and nothing more from the delivery
/// running. Disposing a subscription stops delivery to it at once, also later in a delivery that is running, and also
/// when the observer disposes its own or another observer's subscription during its callback. Disposing it again does
/// nothing.
/// </para>
/// <para>
/// <b>The loop.</b> A source binds to a loop at its first subscribe, or its first change, on a thread that has a loop,
/// and never binds to another. <see cref="Subscribe"/> on a thread with no loop, before the source is bound, throws an
/// <see cref="InvalidOperationException"/> and subscribes nothing. <see cref="Set"/> on a thread with no loop, before
/// the source is bound, changes <see cref="Current"/> and leaves the source unbound: no one can have subscribed yet, so
/// there is no one to deliver to.
/// </para>
/// <para>
/// <b>Threads.</b> Once the source is bound, it is used only on its loop's thread. <see cref="Set"/>,
/// <see cref="Subscribe"/> or disposing a subscription on another thread is a fault: it is reported to the loop's
/// host, the caller is thrown an <see cref="OahuFaultException"/>, and nothing changes, is subscribed or is disposed.
/// <see cref="Set"/> is checked whether or not the value would change. Reading <see cref="Current"/> is not checked;
/// read on another thread, it can be stale, or torn for a large struct, and must not be relied on.
/// </para>
/// <para>
/// <b>A source follows its loop.</b> Once its loop has stopped, faulted or been disposed, <see cref="Set"/> still
/// changes <see cref="Current"/>, and <see cref="Subscribe"/> still delivers the current value at once, but nothing is
/// delivered after that, and nothing is thrown. A source bound to a disposed loop stays bound to it, even when its
/// thread has a new loop.
/// </para>
/// <para>
/// <b>Observer exceptions.</b> An exception an observer throws, in a delivery turn or during <see cref="Subscribe"/>,
/// is a fault of the loop, reported once for each observer that throws. It is not thrown to the code that set the
/// source or subscribed. The other observers still receive the value in that delivery, as a faulted loop finishes the
/// work already queued in the turn running.
/// </para>
/// </remarks>
/// <typeparam name="T">The type of the value: a type a contract value may have.</typeparam>
public sealed class StateSource<T> : IOahuState<T>, IOahuLoopEntry
{
    private const string NoLoopMessage =
        "A StateSource was subscribed to on a thread that has no Oahu loop. A source binds to the loop of the thread " +
        "it is first subscribed to or changed on: subscribe on the UI thread.";

    private const string SetOffThreadMessage =
        "A StateSource was set off its loop's thread. A source is changed only on the thread of the loop it is " +
        "bound to: the UI thread.";

    private const string SubscribedOffThreadMessage =
        "A StateSource was subscribed to off its loop's thread. A source is subscribed to only on the thread of the " +
        "loop it is bound to: the UI thread.";

    private const string DisposedOffThreadMessage =
        "A subscription to a StateSource was disposed off its loop's thread. A subscription is disposed only on the " +
        "thread of the loop its source is bound to: the UI thread.";

    // In the order subscribed. A subscription disposed during a delivery stays here, marked, until the delivery ends,
    // so that the delivery's indexes hold. The loop's thread only.
    private readonly List<Subscription> _subscriptions = [];

    // Set once, by the first subscribe or change on a thread that has a loop; read on any thread.
    private OahuLoop? _loop;

    private T _current;

    // The loop's thread only.
    private bool _queued;
    private bool _delivering;
    private bool _disposedWhileDelivering;

    /// <summary>Creates a state whose value is <paramref name="initial"/>.</summary>
    /// <remarks>The source is not bound to a loop yet: it binds at its first subscribe or change.</remarks>
    /// <param name="initial">The value <see cref="Current"/> starts with.</param>
    public StateSource(T initial) => _current = initial;

    /// <summary>The value now.</summary>
    /// <remarks>
    /// It changes as soon as <see cref="Set"/> changes the value, before any observer hears of the change. Reading it
    /// is not checked on any thread, but a read off the loop's thread can be stale, or torn for a large struct, and
    /// must not be relied on.
    /// </remarks>
    public T Current => _current;

    /// <summary>Sets the value. Observers hear of it in a later delivery turn, if it differs.</summary>
    /// <remarks>
    /// <para>
    /// A value equal to <see cref="Current"/>, as <see cref="EqualityComparer{T}.Default"/> compares them, changes
    /// nothing and queues nothing. Otherwise <see cref="Current"/> changes at once, and the source's delivery is queued
    /// on its loop at the first change since its last delivery.
    /// </para>
    /// <para>
    /// The first change on a thread that has a loop binds the source to that loop. On a thread with no loop, before
    /// the source is bound, the value changes and the source stays unbound.
    /// </para>
    /// </remarks>
    /// <param name="value">The new value.</param>
    /// <exception cref="OahuFaultException">
    /// The source is bound and the caller is not on its loop's thread. The fault is reported too, and the value does not
    /// change.
    /// </exception>
    public void Set(T value)
    {
        var loop = Volatile.Read(ref _loop);
        if (loop is null)
        {
            if (EqualityComparer<T>.Default.Equals(_current, value))
                return;

            var here = OahuLoop.ForCurrentThread;
            if (here is null)
            {
                _current = value;
                return;
            }

            loop = Bind(here);
        }

        loop.CheckThread(SetOffThreadMessage);
        if (EqualityComparer<T>.Default.Equals(_current, value))
            return;

        _current = value;
        if (_queued || _subscriptions.Count == 0)
            return;

        // Once per change since the last delivery, so that sources deliver in the order they first changed. A loop that
        // has stopped, faulted or been disposed drops the entry, and stays that way, so the flag staying set is right.
        _queued = true;
        loop.Enqueue(this);
    }

    /// <summary>
    /// Subscribes <paramref name="observer"/>, which receives the current value at once, before this call returns,
    /// and later values in delivery turns.
    /// </summary>
    /// <remarks>
    /// The first subscribe on a thread that has a loop binds the source to that loop, unless a change has bound it
    /// already. The observer never receives <see cref="IObserver{T}.OnCompleted"/> or
    /// <see cref="IObserver{T}.OnError"/>.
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
    public IDisposable Subscribe(IObserver<T> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);

        var loop = Volatile.Read(ref _loop)
            ?? Bind(OahuLoop.ForCurrentThread ?? throw new InvalidOperationException(NoLoopMessage));
        loop.CheckThread(SubscribedOffThreadMessage);

        // Added before the replay, so that a set from inside the replay is delivered to this observer later.
        var value = _current;
        var subscription = new Subscription(this, observer, value);
        _subscriptions.Add(subscription);
        Deliver(loop, observer, value);
        return subscription;
    }

    /// <summary>Delivers the value current now to each observer that last received a different one.</summary>
    void IOahuLoopEntry.Run()
    {
        _queued = false;
        var loop = _loop!;
        var value = _current;

        // Only the observers subscribed when the delivery starts: one that subscribes during it received the current
        // value during its subscribe, and must not receive an older one now.
        var count = _subscriptions.Count;
        _delivering = true;
        try
        {
            for (var i = 0; i < count; i++)
            {
                var subscription = _subscriptions[i];
                var observer = subscription.Observer;
                if (observer is null || EqualityComparer<T>.Default.Equals(subscription.Last, value))
                    continue;

                subscription.Last = value;
                Deliver(loop, observer, value);
            }
        }
        finally
        {
            _delivering = false;
            if (_disposedWhileDelivering)
            {
                _disposedWhileDelivering = false;
                _subscriptions.RemoveAll(static subscription => subscription.Observer is null);
            }
        }
    }

    // An observer that throws is a fault, and the delivery goes on with the next observer. An OahuFaultException is
    // Oahu's own, reported already where it was raised; it goes on out to the loop, which lets the end of the app go
    // out of the turn and raises any other.
    private static void Deliver(OahuLoop loop, IObserver<T> observer, T value)
    {
        try
        {
            observer.OnNext(value);
        }
        catch (Exception fault) when (fault is not OahuFaultException)
        {
            loop.RaiseFault(fault);
        }
    }

    // The first binding wins, so a source never binds to a second loop, even when two threads race to bind it; the
    // loser's thread check then fails.
    private OahuLoop Bind(OahuLoop loop) => Interlocked.CompareExchange(ref _loop, loop, null) ?? loop;

    private void Remove(Subscription subscription)
    {
        if (_delivering)
            _disposedWhileDelivering = true;
        else
            _subscriptions.Remove(subscription);
    }

    private sealed class Subscription(StateSource<T> source, IObserver<T> observer, T last) : IDisposable
    {
        // Null once disposed, so that the source holds the observer no longer.
        public IObserver<T>? Observer { get; private set; } = observer;

        // The last value this observer received.
        public T Last { get; set; } = last;

        public void Dispose()
        {
            source._loop!.CheckThread(DisposedOffThreadMessage);
            if (Observer is null)
                return;

            Observer = null;
            Last = default!;
            source.Remove(this);
        }
    }
}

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
/// <see cref="EqualityComparer{T}.Default"/> compares them, changes nothing, queues nothing and binds nothing:
/// <see cref="Current"/> keeps the value it had.
/// </para>
/// <para>
/// <b>Delivery.</b> A new observer receives the current value at once, during <see cref="Subscribe"/>. After that it
/// receives a value only in a delivery turn, and only when that value differs from the last one it received. In a turn
/// the source delivers the value current when its delivery starts. So several sets between turns reach an observer as
/// one value, and a change and its reversal as none. Sources deliver in the order they first changed since the last
/// turn. While the source has no observers, a change queues nothing and does not count towards that order: there is no
/// one to deliver to, and a later observer receives the current value during <see cref="Subscribe"/>. A state never
/// completes and never fails.
/// </para>
/// <para>
/// <b>Changes during a delivery.</b> An observer that sets the source during its callback changes
/// <see cref="Current"/> at once. The observers after it in this delivery still receive the value the delivery started
/// with, and every observer receives the new value later in the same turn, if it differs from the last one that
/// observer received. So each observer sees the values in the same order. An observer that subscribes during a
/// delivery receives the current value at once, during <see cref="Subscribe"/>, and nothing more from the delivery
/// running. Disposing a subscription stops delivery to it at once, also later in a delivery that is running, and also
/// when the observer disposes its own or another observer's subscription during its callback. Disposing it again on
/// the loop's thread does nothing; disposing it on another thread, the first time or again, is a fault, as below.
/// </para>
/// <para>
/// <b>The loop.</b> A source binds to a loop at its first subscribe, or its first change, on a thread that has a loop,
/// and never binds to another. <see cref="Subscribe"/> on a thread with no loop, before the source is bound, throws an
/// <see cref="InvalidOperationException"/> and subscribes nothing. <see cref="Set"/> on a thread with no loop, before
/// the source is bound, changes <see cref="Current"/> and leaves the source unbound: no one can have subscribed yet, so
/// there is no one to deliver to. Such a set and the binding never overlap: a set that races the first subscribe
/// either completes before the source binds, and the new observer receives its value, or finds the source bound, and is
/// a fault that changes nothing.
/// </para>
/// <para>
/// <b>Threads.</b> Once the source is bound, it is used only on its loop's thread. <see cref="Set"/>,
/// <see cref="Subscribe"/> or disposing a subscription on another thread is a fault: it is reported to the loop's
/// host, the caller is thrown an <see cref="OahuFaultException"/>, and nothing changes, is subscribed or is disposed.
/// <see cref="Set"/> is checked whether or not the value would change, and disposing a subscription whether or not it
/// is disposed already. Reading <see cref="Current"/> is not checked; read on another thread, it can be stale, or torn
/// for a large struct, and must not be relied on.
/// </para>
/// <para>
/// <b>A source follows its loop.</b> Once its loop has stopped, faulted or been disposed, <see cref="Set"/> still
/// changes <see cref="Current"/>, and <see cref="Subscribe"/> still delivers the current value at once, but the loop
/// runs no further delivery turn, and nothing is thrown. A delivery already running goes on to its remaining observers.
/// On another thread, a set, a subscribe or disposing a subscription is still a fault. A source bound to a disposed
/// loop stays bound to it, even when its thread has a new loop.
/// </para>
/// <para>
/// <b>Observer exceptions.</b> An exception an observer throws, in a delivery turn or during <see cref="Subscribe"/>,
/// is a fault of the loop, reported once for each observer that throws, unless the loop has reported that same
/// exception instance already: one instance that two observers throw is reported once, and an
/// <see cref="OahuFaultException"/> this loop threw to the observer because it broke this loop's rules was reported
/// when it was thrown, and is not reported again. An <see cref="OahuFaultException"/> that another loop threw to the
/// observer because it broke that loop's rules is a fault of this loop too. It is not thrown to the code that set the
/// source or subscribed. The other observers still receive the value in that delivery, as a faulted loop finishes the
/// work already queued in the turn running.
/// </para>
/// <para>
/// The one exception is the end of the app: if an observer runs the loop's end of the app, in a nested run loop such
/// as a modal dialog, it leaves the turn at once, and the observers after it do not receive that value in that turn.
/// The loop is faulted by then, so it delivers nothing more. During <see cref="Subscribe"/>, the end of the app is the
/// only exception that reaches the subscriber, and then nothing is subscribed.
/// </para>
/// <para>
/// <b>A value's own Equals that throws.</b> When it throws as <see cref="Set"/> compares the value with
/// <see cref="Current"/>, the exception goes to the caller of <see cref="Set"/>, as any exception would, and nothing
/// changes, is queued or is bound. When it throws in a delivery, as the source compares the value with the last one an
/// observer received, it is a fault, as an exception that observer threw would be: that observer does not receive the
/// value, and the others still do.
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
    //
    // Its monitor is also the binding lock, taken only while the source is unbound: by a set or subscribe that finds
    // _loop null. Binding happens under it, and so does a set on a thread with no loop, so that such a set either
    // completes before the bind, and the first subscriber's replay sees its value, or sees the source bound and takes
    // the off-thread fault. Once bound, nothing takes it, so the bound path takes no lock.
    private readonly List<Subscription> _subscriptions = [];

    // Written once, under the binding lock, by the first subscribe or change on a thread that has a loop; read on any
    // thread, with Volatile.Read.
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
    /// nothing, queues nothing and binds nothing. Otherwise <see cref="Current"/> changes at once, and, if the source
    /// has observers, its delivery is queued on its loop at the first change since its last delivery. While it has
    /// none, nothing is queued: a later observer receives the current value during <see cref="Subscribe"/>. A set
    /// during an observer's callback is delivered later in the same turn. If the value's own Equals throws as it is
    /// compared with <see cref="Current"/>, the exception goes to the caller, and nothing changes, is queued or is
    /// bound.
    /// </para>
    /// <para>
    /// The first change on a thread that has a loop binds the source to that loop. On a thread with no loop, before
    /// the source is bound, the value changes and the source stays unbound; such a set either completes before the
    /// source binds or is a fault, never both.
    /// </para>
    /// <para>
    /// Once the source's loop has stopped, faulted or been disposed, a set on its thread still changes
    /// <see cref="Current"/>, but no further delivery turn runs and nothing is thrown.
    /// </para>
    /// </remarks>
    /// <param name="value">The new value.</param>
    /// <exception cref="OahuFaultException">
    /// The source is bound and the caller is not on its loop's thread, even when the value is equal to
    /// <see cref="Current"/>. The fault is reported too, and the value does not change.
    /// </exception>
    public void Set(T value)
    {
        var loop = Volatile.Read(ref _loop);
        if (loop is null)
        {
            loop = SetUnbound(value, out var boundHere);
            if (loop is null)
                return;

            // This call bound the source, on this thread, after finding the value different. A set compares the value
            // once: a second comparison that threw would leave the source bound and unchanged.
            if (boundHere)
            {
                Change(loop, value);
                return;
            }
        }

        loop.CheckThread(SetOffThreadMessage);
        if (EqualityComparer<T>.Default.Equals(_current, value))
            return;

        Change(loop, value);
    }

    private void Change(OahuLoop loop, T value)
    {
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
    /// <para>
    /// The first subscribe on a thread that has a loop binds the source to that loop, unless a change has bound it
    /// already. The observer never receives <see cref="IObserver{T}.OnCompleted"/> or
    /// <see cref="IObserver{T}.OnError"/>. An observer subscribed during a delivery receives only the current value,
    /// during this call, and nothing from the delivery running.
    /// </para>
    /// <para>
    /// An exception the observer throws as it receives the current value is a fault of the loop and is not thrown
    /// here, except the loop's end of the app, run in a nested run loop: that goes on out of this call, and then
    /// nothing is subscribed. Once the loop has stopped, faulted or been disposed, the observer still receives the
    /// current value here, and nothing after that.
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
    /// subscribed. Or the observer ran the loop's end of the app as it received the current value; nothing is
    /// subscribed then either.
    /// </exception>
    public IDisposable Subscribe(IObserver<T> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);

        var loop = Volatile.Read(ref _loop) ?? BindForSubscribe();
        loop.CheckThread(SubscribedOffThreadMessage);

        // Added before the replay, so that a set from inside the replay is delivered to this observer later.
        var value = _current;
        var subscription = new Subscription(this, observer, value);
        _subscriptions.Add(subscription);
        try
        {
            Deliver(loop, observer, value);
        }
        catch
        {
            // Only the end of the app gets here. The caller gets no subscription to dispose, so none may stay.
            subscription.Detach();
            throw;
        }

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
                if (subscription.Observer is { } observer)
                    DeliverIfDifferent(loop, subscription, observer, value);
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

    // As Deliver, when the value differs from the last one the observer received. A value's Equals that throws is a
    // fault for this observer in the same way, and its last value stays as it was: it did not receive this one.
    private static void DeliverIfDifferent(OahuLoop loop, Subscription subscription, IObserver<T> observer, T value)
    {
        try
        {
            if (EqualityComparer<T>.Default.Equals(subscription.Last, value))
                return;

            subscription.Last = value;
            observer.OnNext(value);
        }
        catch (Exception fault) when (!loop.IsEndOfApp(fault))
        {
            loop.RaiseFault(fault);
        }
    }

    // An observer that throws is a fault, and the delivery goes on with the next observer: the rule the loop's turn
    // keeps for its entries. An OahuFaultException another loop threw to the observer is a fault here too; raising one
    // this loop reported already reports nothing. Only this loop's end of the app goes on out, as it goes out of the
    // turn: it is there to end the app.
    private static void Deliver(OahuLoop loop, IObserver<T> observer, T value)
    {
        try
        {
            observer.OnNext(value);
        }
        catch (Exception fault) when (!loop.IsEndOfApp(fault))
        {
            loop.RaiseFault(fault);
        }
    }

    // A set that found the source unbound. Under the binding lock: returns the loop to go on with, the one the source
    // is bound to now or that this set binds it to, or null when the set is done, because the value is equal or was
    // written on a thread with no loop.
    private OahuLoop? SetUnbound(T value, out bool boundHere)
    {
        boundHere = false;
        lock (_subscriptions)
        {
            var loop = _loop;
            if (loop is not null)
                return loop;
            if (EqualityComparer<T>.Default.Equals(_current, value))
                return null;

            var here = OahuLoop.ForCurrentThread;
            if (here is null)
            {
                _current = value;
                return null;
            }

            Volatile.Write(ref _loop, here);
            boundHere = true;
            return here;
        }
    }

    // Under the binding lock, so that a set on a thread with no loop is not halfway through when the source binds. The
    // first binding wins, so a source never binds to a second loop; a loser's thread check then fails.
    private OahuLoop BindForSubscribe()
    {
        lock (_subscriptions)
        {
            var loop = _loop;
            if (loop is not null)
                return loop;

            loop = OahuLoop.ForCurrentThread ?? throw new InvalidOperationException(NoLoopMessage);
            Volatile.Write(ref _loop, loop);
            return loop;
        }
    }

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
            Volatile.Read(ref source._loop)!.CheckThread(DisposedOffThreadMessage);
            Detach();
        }

        // The loop's thread only.
        public void Detach()
        {
            if (Observer is null)
                return;

            Observer = null;
            Last = default!;
            source.Remove(this);
        }
    }
}

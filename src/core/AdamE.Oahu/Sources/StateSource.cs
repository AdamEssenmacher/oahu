using System.Runtime.ExceptionServices;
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
/// <b>Delivery.</b> <see cref="Subscribe"/> replays the current value immediately unless the running turn has
/// used all its observer deliveries or exceeded its keyed-list operation limit. After that an observer receives a
/// value only in a delivery turn, and only when it differs from the last value it received. The source delivers
/// the value current when its delivery starts.
/// Several sets between turns therefore reach an observer as one value, and a change and its reversal as none.
/// Sources deliver in the order they first changed since the last turn. While the source has no observers, a change
/// queues nothing and does not count towards that order. A state never completes and never fails.
/// </para>
/// <para>
/// <b>Changes during a delivery.</b> An observer that sets the source during its callback changes
/// <see cref="Current"/> at once. The observers after it in this delivery still receive the value the delivery started
/// with, and every observer receives the new value later in the same turn, if it differs from the last one that
/// observer received. So each observer sees the values in the same order. An observer that subscribes during a
/// delivery is excluded from that delivery's remaining callbacks. Disposing a subscription stops delivery to it at
/// once, including when an observer disposes its own or another observer's subscription during a callback.
/// Disposing it again on the loop's thread does nothing; disposing it on another thread, the first time or again,
/// is a fault, as below.
/// </para>
/// <para>
/// <b>The loop.</b> A source binds to a loop at its first subscribe, or its first change, on a thread that has a loop,
/// and never binds to another. <see cref="Subscribe"/> on a thread with no loop, before the source is bound, throws an
/// <see cref="InvalidOperationException"/> and subscribes nothing. <see cref="Set"/> on a thread with no loop, before
/// the source is bound, changes <see cref="Current"/> and leaves the source unbound: no one can have subscribed yet, so
/// there is no one to deliver to. Such a set and the binding never overlap: a set that races the first subscribe
/// either completes before the source binds, making its value current for the new subscription, or finds the source
/// bound and is a fault that changes nothing.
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
/// changes <see cref="Current"/>, and the loop runs no further delivery turn. A new subscription outside a turn still
/// replays the current value. A delivery already running can continue until the turn exceeds a delivery limit.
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
public sealed class StateSource<T> : IOahuState<T>, IOahuLoopEntry, IOahuWatchedState
{
    private const string NoLoopMessage =
        "A state or editable source was subscribed to on a thread that has no Oahu loop. A source binds to the loop " +
        "of the thread it is first subscribed to or changed on: subscribe on the UI thread.";

    private const string SetOffThreadMessage =
        "A state or editable source was set off its loop's thread. A source is changed only on the thread of the " +
        "loop it is bound to: the UI thread.";

    private const string SubscribedOffThreadMessage =
        "A state or editable source was subscribed to off its loop's thread. A source is subscribed to only on the " +
        "thread of the loop it is bound to: the UI thread.";

    private const string DisposedOffThreadMessage =
        "A subscription to a state or editable source was disposed off its loop's thread. A subscription is " +
        "disposed only on the thread of the loop its source is bound to: the UI thread.";

    // The loop's thread only.
    //
    // Its monitor is also the binding lock, taken only while the source is unbound: by a set, subscribe or watch that
    // finds _loop null. Binding happens under it, and so does a set on a thread with no loop, so that such a set
    // either completes before the bind, and the first subscriber's replay sees its value, or sees the source bound and
    // takes the off-thread fault. Once bound, nothing takes it, so the bound path takes no lock.
    private readonly StateObservers<T> _observers = new(DisposedOffThreadMessage);

    // Written once, under the binding lock, by the first subscribe or change on a thread that has a loop; read on any
    // thread, with Volatile.Read.
    private OahuLoop? _loop;

    private T _current;

    // Moves on every change of the value, for the derived states that keep a value computed from this one.
    private long _version;

    // The loop's thread only. The watchers are the derived states over this one that have observers.
    private List<IOahuStateWatcher>? _watchers;
    private bool _queued;

    /// <summary>The number of derived states watching this source. For tests.</summary>
    internal int WatcherCount => _watchers?.Count ?? 0;

    /// <summary>How many observers are subscribed. Only the core's tests use it.</summary>
    internal int ObserverCount => _observers.Live;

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
    /// none, nothing is queued. A set during an observer's callback is delivered later in the same turn. If the value's
    /// own Equals throws as it is compared with <see cref="Current"/>, the exception goes to the caller, and nothing
    /// changes, is queued or is bound.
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
        // No release of an ended loop runs inside the operation. Those that waited run when it ends.
        using var region = OahuLoop.EnterRegion();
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
        Write(value);

        // Once per change since the last delivery, so that sources deliver in the order they first changed. A loop that
        // has stopped, faulted or been disposed drops the entry, and stays that way, so the flag staying set is right.
        if (!_queued && _observers.Live > 0)
        {
            _queued = true;
            loop.Enqueue(this);
        }

        // After this source's own entry, so that a derived state delivers behind the state it is computed from. A
        // watcher only queues, so no user code runs here and the list cannot change.
        //
        // A source follows its loop: once that loop takes no more work, a change queues nothing, for a derived state
        // either. Without this check a derived state bound to a newer loop on this thread would still deliver it.
        if (_watchers is { Count: > 0 } watchers && loop.TakesWork)
            StateWatch.Changed(watchers);
    }

    /// <summary>
    /// Subscribes <paramref name="observer"/> to the current value and later changes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The first subscribe on a thread that has a loop binds the source to that loop, unless a change has bound it
    /// already. The observer never receives <see cref="IObserver{T}.OnCompleted"/> or
    /// <see cref="IObserver{T}.OnError"/>. The call replays the current value before it returns. If the loop has
    /// used all 1,000,000 observer deliveries or exceeded its keyed-list operation limit in this turn, the call
    /// returns the subscription without invoking the observer or scheduling a later replay. If this source is
    /// already delivering, the new observer is excluded from that delivery's remaining callbacks.
    /// </para>
    /// <para>
    /// An exception the observer throws as it receives the current value is a fault of the loop and is not thrown
    /// here, except the loop's end of the app, run in a nested run loop: that goes on out of this call, and then
    /// nothing is subscribed. A new subscription after the turn replays the current value even if the loop has
    /// stopped, faulted or been disposed.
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
        // No release of an ended loop runs inside the operation. Those that waited run when it ends. If one of them
        // throws then, the caller gets no subscription, so the one just made is undone.
        var region = OahuLoop.EnterRegion();
        IDisposable subscription;
        try
        {
            subscription = SubscribeInRegion(observer);
        }
        catch
        {
            region.Dispose();
            throw;
        }

        return OahuLoop.LeaveWith(region, subscription);
    }

    private IDisposable SubscribeInRegion(IObserver<T> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);

        var loop = BindAndCheckThread(NoLoopMessage, SubscribedOffThreadMessage);

        return _observers.Add(loop, observer, _current);
    }

    int IOahuWatchedState.Depth => 0;

    bool IOahuWatchedState.IsVersioned => true;

    long IOahuWatchedState.CurrentVersion() => Volatile.Read(ref _version);

    // A derived state can read the new version before it sees the process-wide change count advance. Publish the
    // value through the version too, so a derived state that reads the version before the value cannot cache an old
    // value under the new version.
    private void Write(T value)
    {
        _current = value;
        Volatile.Write(ref _version, _version + 1);
        StateWatch.NoteChange();
    }

    Exception? IOahuWatchedState.TryWatch(IOahuStateWatcher watcher, out IDisposable? watch)
    {
        watch = null;
        var loop = Volatile.Read(ref _loop) ?? SourceLoop.Bind(_observers, ref _loop);
        if (loop is null)
        {
            // Never thrown from here, so given this call's stack trace by hand: it names the source that refused.
            return ExceptionDispatchInfo.SetCurrentStackTrace(new InvalidOperationException(NoLoopMessage));
        }

        try
        {
            loop.CheckThread(SubscribedOffThreadMessage);
        }
        catch (OahuFaultException fault)
        {
            return fault;
        }

        (_watchers ??= []).Add(watcher);
        watch = new Watching(this, loop, watcher);
        return null;
    }

    void IOahuWatchedState.CheckWatchThread(HashSet<IOahuWatchedState> checkedInputs) =>
        BindAndCheckThread(NoLoopMessage, SubscribedOffThreadMessage);

    // An editable source's edit also binds as a subscribe does, before its accept function runs.
    internal OahuLoop BindAndCheckThread(string noLoopMessage, string offThreadMessage)
    {
        var loop = Volatile.Read(ref _loop)
            ?? SourceLoop.Bind(_observers, ref _loop)
            ?? throw new InvalidOperationException(noLoopMessage);
        loop.CheckThread(offThreadMessage);
        return loop;
    }

    /// <summary>Delivers the value current now to each observer that last received a different one.</summary>
    void IOahuLoopEntry.Run()
    {
        _queued = false;
        _observers.Deliver(_loop!, _current);
    }

    // A set that found the source unbound. Under the binding lock: returns the loop to go on with, the one the source
    // is bound to now or that this set binds it to, or null when the set is done, because the value is equal or was
    // written on a thread with no loop.
    private OahuLoop? SetUnbound(T value, out bool boundHere)
    {
        boundHere = false;
        lock (_observers)
        {
            var loop = _loop;
            if (loop is not null)
                return loop;
            if (EqualityComparer<T>.Default.Equals(_current, value))
                return null;

            var here = OahuLoop.ForCurrentThread;
            if (here is null)
            {
                Write(value);
                return null;
            }

            Volatile.Write(ref _loop, here);
            boundHere = true;
            return here;
        }
    }

    private sealed class Watching(StateSource<T> source, OahuLoop loop, IOahuStateWatcher watcher) : IOahuWatching
    {
        private bool _disposed;

        public void Dispose()
        {
            // No release of an ended loop runs inside the operation. Those that waited run when it ends.
            using var region = OahuLoop.EnterRegion();
            Release(out _, out _);
        }

        // A source has no inputs of its own, so there is never a state to release next.
        public void Release(out IOahuReleasing? next, out IDisposable?[]? nextInputs)
        {
            next = null;
            nextInputs = null;
            loop.CheckThread(DisposedOffThreadMessage);
            if (_disposed)
                return;

            _disposed = true;
            source._watchers!.Remove(watcher);
        }
    }
}

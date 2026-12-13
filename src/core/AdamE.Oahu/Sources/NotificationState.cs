using System.Runtime.ExceptionServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>
/// A state whose value another system holds and which that system tells of a change without the value, as
/// <see cref="OahuState.FromNotification{T}"/> says. It is a source of the graph: a signal moves its version and
/// queues its delivery and the derived states over it inside the signal, as a set of a state source does. It listens
/// only while it has an observer or a watcher.
/// </summary>
// Not sealed: an editable over a property is one, with an edit of its own.
internal class NotificationState<T> : IOahuState<T>, IOahuLoopEntry, IOahuWatchedState, IOahuReleasing, IOahuExporterSource<T>
{
    private const string NoLoopMessage =
        "A state made with OahuState.FromNotification was subscribed to on a thread that has no Oahu loop. It binds " +
        "to the loop of the thread it is first subscribed to on: subscribe on the UI thread.";

    private const string SubscribedOffThreadMessage =
        "A state made with OahuState.FromNotification was subscribed to off its loop's thread. It is subscribed to " +
        "only on the thread of the loop it is bound to: the UI thread.";

    private const string DisposedOffThreadMessage =
        "A subscription to a state made with OahuState.FromNotification was disposed off its loop's thread. A " +
        "subscription is disposed only on the thread of the loop its state is bound to: the UI thread.";

    private const string SignalOffThreadMessage =
        "A state made with OahuState.FromNotification was signalled off its loop's thread. A state changes only on " +
        "the thread of the loop it is bound to: the UI thread. Move the notification to the UI thread before it " +
        "reaches the state.";

    private const string BusyMessage =
        "A state made with OahuState.FromNotification was subscribed to while it was starting or stopping to listen. " +
        "Its listen function, and the disposable that function returns, must not subscribe to the state.";

    private const string NullListenerMessage =
        "The listen function of a state made with OahuState.FromNotification returned null. It must return the " +
        "disposable that stops the notifications.";

    private const string AbandonedMessage =
        "An exception interrupted a state made with OahuState.FromNotification while it stopped listening. " +
        "Observers can miss its changes.";

    private readonly Func<T> _read;
    private readonly Func<Action, IDisposable> _listen;

    // The loop's thread only. Its monitor is also the binding lock, as a state source's is.
    private readonly StateObservers<T> _observers;

    // Written once, under the binding lock, by the first subscribe or watch; read on any thread, with Volatile.Read.
    private OahuLoop? _loop;

    // A count, moved with Interlocked, from which every version the state gives is taken, so no two are the same.
    // While the state listens, its version is this count, which moves at each signal and when it starts to listen.
    // While it does not listen, nothing tells it of a change, so a read takes a new number from the count at its first
    // ask and keeps it for the rest of the read, in the read's own table, and an ask outside a read takes a new one
    // each time. A read on another thread takes its own numbers. So a derived state that kept a value at a version
    // never finds that version again unless the state listened throughout or it is the same read.
    private long _version;

    // Moves whenever the state starts or stops listening, on the loop's thread, so that a number a read took while
    // the state did not listen is not given again by that read once the state has listened in between.
    private long _listenings;

    // The loop's thread only. The watchers are the derived states over this one that have observers.
    private List<IOahuStateWatcher>? _watchers;
    private bool _queued;

    // The loop's thread only. While the state listens: the registration its signals come through, and what the
    // listen function returned.
    private Registration? _registration;
    private IDisposable? _listener;

    // The loop's thread only. What a release is releasing, and a listener a release that was interrupted left
    // undisposed.
    private IDisposable?[]? _releasing;
    private IDisposable? _leftListener;

    // True while the state starts or stops listening, which runs the code of the listen function or of what it
    // returned. A subscribe from that code is refused, as a derived state refuses one while it switches its inputs.
    private bool _switching;

    // The loop's thread only. Subscribes whose value is being read, each counted as an observer meanwhile, as a
    // derived state counts its own: listening and reading run the app's code, which can dispose this state's last
    // observer or signal. That is enough, as nothing of the app's runs between reading the value and adding the
    // observer.
    private int _subscribing;

    internal NotificationState(Func<T> read, Func<Action, IDisposable> listen)
    {
        _read = read;
        _listen = listen;
        _observers = new StateObservers<T>(DisposedOffThreadMessage, this, TakeListenerIfUnused);
    }

    /// <summary>Whether the state listens now. For tests.</summary>
    internal bool IsListening => _registration is not null;

    // From when it takes its listener to release it, a signal changes nothing, so the state no longer listens.
    private bool Listens => _registration is { Stale: false };

    // Read afresh at every read outside a read epoch: while the state does not listen, no signal can have said that
    // the value changed. Inside one, the graph reads it once at each version, and the read keeps that value until it
    // ends.
    public T Current
    {
        get
        {
            if (ReadEpoch.Current == 0)
                return _read();

            var version = CurrentVersion();
            if (Snapshots.ForThread().TryGetValue(this, version, out var kept))
                return kept;

            // Looked up again once read has run: it can read other states, and add to the table.
            var value = _read();
            Snapshots.ForThread().SetValue(this, version, value);
            return value;
        }
    }

    public IDisposable Subscribe(IObserver<T> observer) => SubscribeCore(observer, null);

    IDisposable IOahuExporterSource<T>.SubscribeToExporter(IObserver<T> observer, ExporterStream stream) =>
        SubscribeCore(observer, stream);

    private IDisposable SubscribeCore(IObserver<T> observer, ExporterStream? stream)
    {
        ArgumentNullException.ThrowIfNull(observer);

        var loop = Bind();
        stream?.CheckLoop(loop);
        CheckThreadAndIdle(loop);

        T value;
        ExceptionDispatchInfo? failed = null;
        _subscribing++;
        try
        {
            if (Listen() is { } refusal)
                ExceptionDispatchInfo.Throw(refusal);

            // The listener is released after the handler has ended, as a derived state releases its inputs.
            try
            {
                value = _read();
            }
            catch (Exception failure)
            {
                failed = ExceptionDispatchInfo.Capture(failure);
                value = default!;
            }
        }
        finally
        {
            // No app code may be added between this and _observers.Add: it would run with the subscriber uncounted.
            _subscribing--;
        }

        if (failed is not null)
        {
            StopListeningIfUnused();
            failed.Throw();
        }

        return _observers.Add(loop, observer, value);
    }

    int IOahuWatchedState.Depth => 0;

    bool IOahuWatchedState.IsVersioned => true;

    bool IOahuWatchedState.VersionedOnlyWhileWatched => true;

    long IOahuWatchedState.CurrentVersion() => CurrentVersion();

    private long CurrentVersion()
    {
        if (Listens)
            return Volatile.Read(ref _version);
        if (ReadEpoch.Current == 0)
            return Interlocked.Increment(ref _version);

        var snapshots = Snapshots.ForThread();
        var listenings = Volatile.Read(ref _listenings);
        if (snapshots.TryGetVersion(this, listenings, out var version))
            return version;

        version = Interlocked.Increment(ref _version);
        snapshots.SetVersion(this, listenings, version);
        return version;
    }

    void IOahuWatchedState.CheckReadThread(long readToken) =>
        SourceLoop.CheckDerivedReadThread(Volatile.Read(ref _loop));

    Exception? IOahuWatchedState.TryWatch(IOahuStateWatcher watcher, out IDisposable? watch)
    {
        watch = null;
        var loop = Volatile.Read(ref _loop) ?? SourceLoop.Bind(_observers, ref _loop, affectsDerivedReads: true);
        if (loop is null)
            return ExceptionDispatchInfo.SetCurrentStackTrace(new InvalidOperationException(NoLoopMessage));

        try
        {
            CheckThreadAndIdle(loop);
        }
        catch (Exception refusal) when (refusal is InvalidOperationException)
        {
            return refusal;
        }

        if (Listen() is { } failure)
            return failure;

        (_watchers ??= []).Add(watcher);
        watch = new Watching(this, loop, watcher);
        return null;
    }

    void IOahuWatchedState.CheckWatchThread(HashSet<IOahuWatchedState> checkedInputs, ExporterStream? stream)
    {
        var loop = Bind();
        stream?.CheckLoop(loop);
        loop.CheckThread(SubscribedOffThreadMessage);
    }

    private OahuLoop Bind() => Bind(NoLoopMessage);

    // Binds the state, as its first subscribe does; on a thread with no loop, before it is bound, throws an
    // InvalidOperationException with the message.
    private protected OahuLoop Bind(string noLoopMessage) =>
        Volatile.Read(ref _loop)
        ?? SourceLoop.Bind(_observers, ref _loop, affectsDerivedReads: true)
        ?? throw new InvalidOperationException(noLoopMessage);

    // A signal of the state's own, as after an edit: a signal through the registration it listens with, and nothing
    // while it does not listen, when no observer or watcher can have kept a value. On the loop's thread.
    private protected void SignalItself()
    {
        if (_registration is { Stale: false } registration)
            Signal(registration);
    }

    // After the thread check: only the owning thread writes _switching.
    private void CheckThreadAndIdle(OahuLoop loop)
    {
        loop.CheckThread(SubscribedOffThreadMessage);
        if (_switching)
            throw new InvalidOperationException(BusyMessage);
    }

    // Starts listening, unless the state listens already. Returns null, or what the listen function threw, and then
    // the state does not listen. Caught and handed back, as a derived state's input refusal is.
    private Exception? Listen()
    {
        if (_registration is not null)
            return null;

        // A release that was interrupted left the listener before it disposed it. It is disposed first, so the other
        // system is never listened to twice, and a subscribe from its disposal is refused, as in any release.
        if (_leftListener is { } left)
        {
            _leftListener = null;
            _switching = true;
            try
            {
                DisposeListener(left);
            }
            finally
            {
                _switching = false;
            }
        }

        // Live from the start: a source that tells its listener of its value as it is listened to, as a subject that
        // replays does, signals from inside the call.
        var registration = new Registration(this);
        IDisposable? listener;
        _switching = true;
        try
        {
            listener = _listen(registration.Signal);
        }
        catch (Exception refusal)
        {
            registration.Stale = true;
            return refusal;
        }
        finally
        {
            _switching = false;
        }

        if (listener is null)
        {
            registration.Stale = true;
            return ExceptionDispatchInfo.SetCurrentStackTrace(new InvalidOperationException(NullListenerMessage));
        }

        _registration = registration;
        _listener = listener;
        Interlocked.Increment(ref _listenings);

        // Nothing told the state of a change while it did not listen, so a derived state that kept a value computed
        // from it must compute again.
        Interlocked.Increment(ref _version);
        StateWatch.NoteChange();
        return null;
    }

    private void Signal(Registration registration)
    {
        // Listening starts only once the state is bound, so a registration always has a loop.
        var loop = Volatile.Read(ref _loop)!;
        loop.CheckThread(SignalOffThreadMessage);
        if (registration.Stale)
            return;

        Interlocked.Increment(ref _version);
        StateWatch.NoteChange();

        // As a state source's set does.
        if (!_queued && (_observers.Live > 0 || _subscribing > 0))
        {
            _queued = true;
            loop.Enqueue(this, _watchers);
        }
        else if (_watchers is { Count: > 0 })
        {
            loop.Enqueue(null, _watchers);
        }
    }

    /// <summary>Reads the value once and delivers it to each observer that last received a different one.</summary>
    void IOahuLoopEntry.Run()
    {
        _queued = false;
        if (_observers.Live == 0)
            return;

        // What read throws here is a fault, as any entry that throws is, and no observer receives a value.
        _observers.Deliver(_loop!, _read());
    }

    private void StopListeningIfUnused()
    {
        if (TakeListenerIfUnused() is { } listener)
            StateWatch.Release(this, listener);
    }

    // The listener to release, if no observer and no watcher is left, and null otherwise. Whoever is given it must
    // have StateWatch.Release release it, or hand it to the loop there that asked.
    private IDisposable?[]? TakeListenerIfUnused()
    {
        if (_observers.Live > 0 || _subscribing > 0 || _watchers is { Count: > 0 } || _switching ||
            _registration is not { } registration)
            return null;

        // From now on no signal of this registration changes anything, even one its own disposal sends.
        registration.Stale = true;
        Interlocked.Increment(ref _listenings);
        _switching = true;
        return _releasing = [_listener];
    }

    void IOahuReleasing.ReleaseInput(
        IDisposable?[] inputs, int index, out IOahuReleasing? next, out IDisposable?[]? nextInputs)
    {
        next = null;
        nextInputs = null;
        if (inputs[index] is not { } listener)
            return;

        // Cleared first: what the listener's disposal does is the listener's, and it is not disposed twice.
        inputs[index] = null;
        DisposeListener(listener);
    }

    private void DisposeListener(IDisposable listener)
    {
        try
        {
            listener.Dispose();
        }
        catch (Exception fault)
        {
            // As a custom input whose subscription throws when it is disposed: a fault, and never thrown to the caller.
            _loop!.RaiseFault(fault);
        }
    }

    void IOahuReleasing.Released()
    {
        _switching = false;
        _registration = null;
        _listener = null;
        _releasing = null;
    }

    // The state no longer listens, as for a release that ended, but a listener the release had not disposed is kept,
    // as a derived state keeps the inputs it had not released, and disposed before the state listens again.
    void IOahuReleasing.Abandoned()
    {
        _switching = false;
        _registration = null;
        _listener = null;
        _leftListener = _releasing?[0];
        _releasing = null;
        var loop = _loop!;
        try
        {
            loop.RaiseTraced(AbandonedMessage);
        }
        catch (Exception)
        {
            try
            {
                loop.FailFast(AbandonedMessage);
            }
            catch (Exception)
            {
                // Only a test can replace FailFast with a delegate that throws.
            }
        }
    }

    // What the running read on this thread remembers of each state of this type: the number it took while the state
    // did not listen, and the value it read at a version.
    private sealed class Snapshots : IEpochTable
    {
        [ThreadStatic]
        private static Snapshots? t_snapshots;

        private readonly Dictionary<NotificationState<T>, Snapshot> _states = new(ReferenceEqualityComparer.Instance);
        private bool _written;

        public static Snapshots ForThread() => t_snapshots ??= new Snapshots();

        public bool TryGetVersion(NotificationState<T> state, long listenings, out long version)
        {
            if (_states.TryGetValue(state, out var snapshot) && snapshot.Version != 0 && snapshot.Listenings == listenings)
            {
                version = snapshot.Version;
                return true;
            }

            version = 0;
            return false;
        }

        public bool TryGetValue(NotificationState<T> state, long version, out T value)
        {
            if (_states.TryGetValue(state, out var snapshot) && snapshot.HasValue && snapshot.ValueVersion == version)
            {
                value = snapshot.Value;
                return true;
            }

            value = default!;
            return false;
        }

        public void SetVersion(NotificationState<T> state, long listenings, long version)
        {
            ref var snapshot = ref Slot(state);
            snapshot.Version = version;
            snapshot.Listenings = listenings;
        }

        public void SetValue(NotificationState<T> state, long version, T value)
        {
            ref var snapshot = ref Slot(state);
            snapshot.HasValue = true;
            snapshot.ValueVersion = version;
            snapshot.Value = value;
        }

        // Clears the values too, so that nothing a read read outlives it.
        public void Clear()
        {
            _states.Clear();
            _written = false;
        }

        private ref Snapshot Slot(NotificationState<T> state)
        {
            if (!_written)
            {
                _written = true;
                ReadEpoch.Written(this);
            }

            return ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_states, state, out _);
        }
    }

    private struct Snapshot
    {
        public long Version;
        public long Listenings;
        public bool HasValue;
        public long ValueVersion;
        public T Value;
    }

    // One period of listening. Its signal is the action the listen function was given.
    private sealed class Registration(NotificationState<T> state)
    {
        // The loop's thread only.
        public bool Stale { get; set; }

        public void Signal() => state.Signal(this);
    }

    private sealed class Watching(NotificationState<T> state, OahuLoop loop, IOahuStateWatcher watcher) : IOahuWatching
    {
        private bool _disposed;

        public void Dispose()
        {
            Release(out var next, out var nextInputs);
            if (next is not null)
                StateWatch.Release(next, nextInputs!);
        }

        public void Release(out IOahuReleasing? next, out IDisposable?[]? nextInputs)
        {
            next = null;
            nextInputs = null;
            loop.CheckThread(DisposedOffThreadMessage);
            if (_disposed)
                return;

            _disposed = true;
            state._watchers!.Remove(watcher);
            nextInputs = state.TakeListenerIfUnused();
            if (nextInputs is not null)
                next = state;
        }
    }
}

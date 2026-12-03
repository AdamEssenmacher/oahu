using System.Runtime.ExceptionServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>
/// A state computed from other states, as <see cref="OahuState"/> says. <see cref="Current"/> starts a fresh
/// evaluation on every read. It watches its inputs only while it has observers, or a derived state over it does, so
/// it has no lifetime of its own.
/// </summary>
internal sealed class DerivedState<T>
    : IOahuState<T>, IOahuDerivedState<T>, IOahuLoopEntry, IOahuWatchedState, IOahuStateWatcher
{
    private const string NoLoopMessage =
        "A derived state was subscribed to on a thread that has no Oahu loop. A derived state binds to the loop of " +
        "the thread it is first subscribed to on: subscribe on the UI thread.";

    private const string SubscribedOffThreadMessage =
        "A derived state was subscribed to off its loop's thread. A derived state is subscribed to only on the " +
        "thread of the loop it is bound to: the UI thread.";

    private const string DisposedOffThreadMessage =
        "A subscription to a derived state was disposed off its loop's thread. A subscription is disposed only on " +
        "the thread of the loop its state is bound to: the UI thread.";

    private const string DeliveredOffThreadMessage =
        "A state delivered a value to a derived state off the derived state's loop's thread. A state delivers only " +
        "on the UI thread.";

    private readonly DerivedComputation<T> _compute;
    private readonly Func<IOahuStateWatcher, IDisposable>[] _attach;
    private readonly int _depth;

    // The loop's thread only. Its monitor is also the binding lock, as a state source's is.
    private readonly StateObservers<T> _observers;

    // Written once, under the binding lock, by the first subscribe; read on any thread, with Volatile.Read.
    private OahuLoop? _loop;

    // The loop's thread only. _inputs is what watching each input returned, while this state is watching them.
    private List<IOahuStateWatcher>? _watchers;
    private IDisposable[]? _inputs;
    private bool _queued;
    private long _lastChange;

    // Only while a state that cannot be watched tells this one that it delivered.
    private List<IOahuStateWatcher>? _self;

    /// <param name="compute">Reads the inputs' current values and computes this state's value from them.</param>
    /// <param name="attach">For each input, in order: has a watcher hear of its changes.</param>
    /// <param name="depth">One more than the greatest depth of the inputs, as <see cref="StateWatch.DepthOver"/>.</param>
    internal DerivedState(DerivedComputation<T> compute, Func<IOahuStateWatcher, IDisposable>[] attach, int depth)
    {
        _compute = compute;
        _attach = attach;
        _depth = depth;
        _observers = new StateObservers<T>(DisposedOffThreadMessage, StopWatchingIfUnused);
    }

    public T Current
    {
        get
        {
            var evaluation = new DerivedEvaluation();
            return _compute(ref evaluation);
        }
    }

    T IOahuDerivedState<T>.Evaluate(ref DerivedEvaluation evaluation) => _compute(ref evaluation);

    public IDisposable Subscribe(IObserver<T> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);

        var loop = BindAndCheckThread();
        WatchInputs();
        T value;
        try
        {
            value = Current;
        }
        catch
        {
            try
            {
                StopWatchingIfUnused();
            }
            catch
            {
                // The function's exception is the failure to report.
            }

            throw;
        }

        return _observers.Add(loop, observer, value);
    }

    IDisposable IOahuWatchedState.Watch(IOahuStateWatcher watcher)
    {
        var loop = BindAndCheckThread();
        WatchInputs();
        (_watchers ??= []).Add(watcher);
        return new Watching(this, loop, watcher);
    }

    int IOahuWatchedState.Depth => _depth;

    int IOahuStateWatcher.Depth => _depth;

    void IOahuStateWatcher.Collect(List<IOahuStateWatcher> changed, long change)
    {
        // Several paths from one change reach this state; the first one is enough.
        if (_lastChange == change)
            return;
        _lastChange = change;

        changed.Add(this);
        if (_watchers is { Count: > 0 } watchers)
        {
            for (var i = 0; i < watchers.Count; i++)
                watchers[i].Collect(changed, change);
        }
    }

    // Queued inside the input's change, so that this state's delivery sits behind the input's and ahead of anything
    // changed or published after it. Nothing is computed until the delivery runs.
    void IOahuStateWatcher.QueueDelivery()
    {
        // Once per change since the last delivery. A loop that takes no more work drops the entry, and stays that way,
        // so the flag staying set is right.
        if (!_queued && _observers.Live > 0)
        {
            _queued = true;
            _loop!.Enqueue(this);
        }
    }

    // A state that cannot be watched delivered. Its replay, as this state starts watching it, queues nothing: no
    // observer or watcher has been added yet, and the subscriber is given the computed value itself.
    void IOahuStateWatcher.InputDelivered()
    {
        _loop!.CheckThread(DeliveredOffThreadMessage);
        StateWatch.Changed(_self ??= [this]);
    }

    /// <summary>Computes the value once and delivers it to each observer that last received a different one.</summary>
    void IOahuLoopEntry.Run()
    {
        _queued = false;
        if (_observers.Live == 0)
            return;

        // A function that throws here is a fault, as any entry that throws is, and no observer receives a value.
        _observers.Deliver(_loop!, Current);
    }

    private OahuLoop BindAndCheckThread()
    {
        var loop = Volatile.Read(ref _loop)
            ?? SourceLoop.Bind(_observers, ref _loop)
            ?? throw new InvalidOperationException(NoLoopMessage);
        loop.CheckThread(SubscribedOffThreadMessage);
        return loop;
    }

    private void WatchInputs()
    {
        if (_inputs is not null)
            return;

        var inputs = new IDisposable[_attach.Length];
        var attached = 0;
        try
        {
            for (; attached < inputs.Length; attached++)
                inputs[attached] = _attach[attached](this);
        }
        catch
        {
            // An input refused the watch, as one bound to another thread's loop does. None may stay watched.
            try
            {
                DisposeAll(inputs.AsSpan(0, attached));
            }
            catch
            {
                // The refusal is the failure to report.
            }

            throw;
        }

        _inputs = inputs;
    }

    private void StopWatchingIfUnused()
    {
        if (_observers.Live > 0 || _watchers is { Count: > 0 } || _inputs is not { } inputs)
            return;

        _inputs = null;
        DisposeAll(inputs);
    }

    // Disposes every one, also when one throws, as a hand-written state's subscription may; then throws the first.
    private static void DisposeAll(ReadOnlySpan<IDisposable> inputs)
    {
        ExceptionDispatchInfo? first = null;
        foreach (var input in inputs)
        {
            try
            {
                input.Dispose();
            }
            catch (Exception failure)
            {
                first ??= ExceptionDispatchInfo.Capture(failure);
            }
        }

        first?.Throw();
    }

    private sealed class Watching(DerivedState<T> state, OahuLoop loop, IOahuStateWatcher watcher) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            loop.CheckThread(DisposedOffThreadMessage);
            if (_disposed)
                return;

            _disposed = true;
            state._watchers!.Remove(watcher);
            state.StopWatchingIfUnused();
        }
    }
}

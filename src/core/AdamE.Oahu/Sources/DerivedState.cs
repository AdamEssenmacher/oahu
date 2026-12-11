using System.Runtime.ExceptionServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>
/// A state computed from other states, as <see cref="OahuState"/> says. Over states of Oahu's own it keeps its
/// last value and computes again only when an input changed; over any other state <see cref="Current"/> starts a
/// fresh evaluation on every read. It watches its inputs only while it has observers, or a derived state over it
/// does, so it has no lifetime of its own.
/// </summary>
internal sealed class DerivedState<T>
    : IOahuState<T>, IOahuDerivedState<T>, IOahuLoopEntry, IOahuWatchedState, IOahuStateWatcher, IOahuReleasing, IOahuExporterSource<T>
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

    private const string BusyMessage =
        "A derived state was subscribed to while it was starting or stopping to watch its inputs. An input's own " +
        "Subscribe, and its subscription's Dispose, must not use a derived state computed from that input.";

    private const string AbandonedMessage =
        "An exception interrupted a derived state while it was releasing its input watches. " +
        "Observers can miss changes to inputs the state has already stopped watching.";

    private static readonly string TooDeepMessage =
        $"A derived state can be at most {StateWatch.MaxDepth} derived states deep, and this one would be deeper. " +
        "Each level of derived states takes stack when the state is read, subscribed to or changed. Compute a long " +
        "fold, such as a total over the items of a list, in one derived state over the list.";

    private readonly DerivedComputation<T> _compute;
    private readonly WatchInput[] _attach;
    private readonly int _depth;
    private readonly IDerivedStateNode[] _derivedInputs;
    private readonly bool _hasSharedInputs;
    private readonly DerivedLeafRange _leafRange;

    // Whether an input is a state that is not Oahu's own, which this state subscribes to, as it cannot watch it.
    private readonly bool _hasCustomInputs;

    // The built-in inputs, in order. All inputs are versioned when _seen is non-null.
    private readonly IOahuWatchedState[] _builtInInputs;

    // Last result and input versions, accessed exclusively by the graph's current reader.
    private readonly long[]? _seen;

    // Whether an input below it hears of its changes only while it is watched. Then the kept value is taken on trust
    // only while this state watches its inputs, which makes every such input below it listen, or once it has been
    // checked in the running read epoch. A read of this state enters an epoch.
    private readonly bool _versionedOnlyWhileWatched;
    private long _checkedEpoch;
    private bool _kept;
    private T _value = default!;
    private long _checked;
    private long _version;
    private long _cacheRevision;

    private long _checkedReadToken;
    private bool _inputsBound;

    // The loop's thread only. Its monitor is also the binding lock, as a state source's is.
    private readonly StateObservers<T> _observers;

    // Written once, under the binding lock, by the first subscribe; read on any thread, with Volatile.Read.
    private OahuLoop? _loop;

    // The loop's thread only. _inputs is what watching each input returned, while this state is watching them.
    private List<IOahuStateWatcher>? _watchers;
    private IDisposable?[]? _inputs;
    private bool _queued;

    // The loop's thread only. Subscribes whose value is being computed, each counted as an observer meanwhile:
    // computing it runs value code, which can dispose this state's last observer or release the last state over it.
    // That is enough, as nothing of the app's runs between watching the inputs and computing the value, or between
    // computing it and adding the observer.
    private int _subscribing;

    // True while this state starts or stops watching its inputs, which runs the code of an input that is not Oahu's
    // own. A subscribe from that code is refused: it would watch the inputs a second time, or stay subscribed to a
    // state whose watch is then rolled back.
    private bool _switching;
    private long _lastChange;

    // Only while a state that cannot be watched tells this one that it delivered.
    private List<IOahuStateWatcher>? _self;

    /// <param name="compute">Reads the inputs' current values and computes this state's value from them.</param>
    /// <param name="attach">For each input, in order: has a watcher hear of its changes.</param>
    /// <param name="depth">One more than the greatest depth of the inputs, as <see cref="StateWatch.DepthOver"/>.</param>
    /// <param name="inputs">The states read by <paramref name="compute"/>, in order.</param>
    internal DerivedState(
        DerivedComputation<T> compute,
        WatchInput[] attach,
        int depth,
        params object[] inputs)
    {
        if (depth > StateWatch.MaxDepth)
            throw new InvalidOperationException(TooDeepMessage);

        _compute = compute;
        _attach = attach;
        _depth = depth;
        _observers = new StateObservers<T>(DisposedOffThreadMessage, this, TakeInputsIfUnused);

        if (Array.TrueForAll(inputs, static input => input is IOahuWatchedState { IsVersioned: true }))
        {
            // It keeps its value, so a read of it never evaluates its inputs twice: an evaluation need not look
            // below it for shared inputs, and it has none to share itself.
            _builtInInputs = Array.ConvertAll(inputs, static input => (IOahuWatchedState)input);
            _seen = new long[inputs.Length];
            _derivedInputs = [];
        }
        else
        {
            _builtInInputs = inputs.OfType<IOahuWatchedState>().ToArray();
            _hasCustomInputs = _builtInInputs.Length != inputs.Length;

            _derivedInputs = inputs.OfType<IDerivedStateNode>().ToArray();
            _hasSharedInputs = DerivedEvaluation.HasSharedInputs(_derivedInputs);
        }

        _versionedOnlyWhileWatched = Array.Exists(_builtInInputs, static input => input.VersionedOnlyWhileWatched);

        // A state that keeps its value has no derived inputs here, so it is a leaf of its own.
        _leafRange = DerivedLeafRange.ForInputs(_derivedInputs);
    }

    public T Current
    {
        get
        {
            CheckReadThread(SourceLoop.ReadToken);
            if (_versionedOnlyWhileWatched)
                return ReadInEpoch();
            if (_seen is not null)
                return UpToDate(out _);

            var evaluation = new DerivedEvaluation(_hasSharedInputs);
            return Compute(ref evaluation);
        }
    }

    // For a state with a notification state below it: the read is an epoch of its own, or part of the one running.
    private T ReadInEpoch()
    {
        ReadEpoch.Enter();
        try
        {
            if (_seen is not null)
                return UpToDate(out _);

            var evaluation = new DerivedEvaluation(_hasSharedInputs);
            return Compute(ref evaluation);
        }
        finally
        {
            ReadEpoch.Exit();
        }
    }

    ReadOnlySpan<IDerivedStateNode> IDerivedStateNode.Inputs => _derivedInputs;

    bool IDerivedStateNode.HasSharedInputs => _hasSharedInputs;

    DerivedLeafRange IDerivedStateNode.LeafRange => _leafRange;

    T IOahuDerivedState<T>.Evaluate(ref DerivedEvaluation evaluation) =>
        _seen is not null ? UpToDate(out _) : Compute(ref evaluation);

    // For a state that keeps nothing. Each derived input the function reads is one level deeper.
    private T Compute(ref DerivedEvaluation evaluation)
    {
        StateWatch.EnsureStack();
        return _compute(ref evaluation);
    }

    bool IOahuWatchedState.IsVersioned => _seen is not null;

    bool IOahuWatchedState.VersionedOnlyWhileWatched => _versionedOnlyWhileWatched;

    long IOahuWatchedState.CurrentVersion()
    {
        UpToDate(out var version);
        return version;
    }

    // The kept value and its version, computed again first if an input's version has moved since it was computed.
    // Only for a state whose inputs are all versioned.
    private T UpToDate(out long version)
    {
        var seen = _seen!;
        var inputs = _builtInInputs;
        Span<long> versions = stackalloc long[inputs.Length];
        while (true)
        {
            var changes = StateWatch.Changes;
            if (_kept && _checked == changes && (!_versionedOnlyWhileWatched || TrustsKeptValue()))
            {
                version = _version;
                return _value;
            }

            // An input, projection or result comparison can reenter on this same thread.
            // Only the read that still owns the cache revision may replace it or clear it on failure.
            var revision = _cacheRevision;
            var settled = false;
            try
            {
                StateWatch.EnsureStack();
                for (var i = 0; i < inputs.Length; i++)
                    versions[i] = inputs[i].CurrentVersion();

                if (!_kept || !versions.SequenceEqual(seen))
                {
                    var evaluation = new DerivedEvaluation(reuseInputs: false);
                    var value = _compute(ref evaluation);
                    if (revision != _cacheRevision)
                        continue;
                    var equal = _kept && EqualityComparer<T>.Default.Equals(_value, value);
                    if (revision != _cacheRevision)
                        continue;
                    if (!equal)
                        _version++;
                    _value = value;
                    versions.CopyTo(seen);
                    _kept = true;
                    _cacheRevision++;
                }

                _checked = changes;
                if (_versionedOnlyWhileWatched)
                    _checkedEpoch = ReadEpoch.Current;
                version = _version;
                settled = true;
                return _value;
            }
            finally
            {
                if (!settled && revision == _cacheRevision)
                {
                    _kept = false;
                    _value = default!;
                    _cacheRevision++;
                }
            }
        }
    }

    // For a state with an input that hears of its changes only while it is watched. While this state watches its
    // inputs, and is not starting or stopping to, every such input listens, and a change of one moves the count of
    // changes. Otherwise a value checked in this read stands for the rest of it.
    private bool TrustsKeptValue()
    {
        if (_inputs is not null && !_switching)
            return true;

        var epoch = ReadEpoch.Current;
        return epoch != 0 && _checkedEpoch == epoch;
    }

    void IOahuWatchedState.CheckReadThread(long readToken) => CheckReadThread(readToken);

    private void CheckReadThread(long readToken)
    {
        var owner = Volatile.Read(ref _loop);
        if (owner is not null)
        {
            SourceLoop.CheckDerivedReadThread(owner);
            if (_inputsBound)
                return;
        }

        if (Volatile.Read(ref _checkedReadToken) == readToken)
            return;
        foreach (var input in _builtInInputs)
            input.CheckReadThread(readToken);
        Volatile.Write(ref _checkedReadToken, readToken);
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
        if (stream is { } screen && _builtInInputs.Length > 0)
            CheckInputWatchThreads(new HashSet<IOahuWatchedState>(ReferenceEqualityComparer.Instance), screen);

        if (WatchInputs(loop) is { } refusal)
            ExceptionDispatchInfo.Throw(refusal);

        // The inputs are released after the handler has ended, not inside it: a handler runs on top of the stack the
        // failure left, and releasing a deep graph there could overflow it.
        T value;
        ExceptionDispatchInfo? failed = null;
        _subscribing++;
        try
        {
            value = Current;
        }
        catch (Exception failure)
        {
            failed = ExceptionDispatchInfo.Capture(failure);
            value = default!;
        }
        finally
        {
            // No app code may be added between this and _observers.Add: it would run with the subscriber uncounted.
            _subscribing--;
        }

        if (failed is not null)
        {
            StopWatchingIfUnused();
            failed.Throw();
        }

        return _observers.Add(loop, observer, value);
    }

    Exception? IOahuWatchedState.TryWatch(IOahuStateWatcher watcher, out IDisposable? watch)
    {
        watch = null;
        OahuLoop loop;
        try
        {
            loop = BindAndCheckThread();
        }
        catch (Exception refusal) when (refusal is InvalidOperationException)
        {
            // No loop, another thread, or busy: thrown and caught at this level, and handed back.
            return refusal;
        }

        if (WatchInputs(loop) is { } failure)
            return failure;

        (_watchers ??= []).Add(watcher);
        watch = new Watching(this, loop, watcher);
        return null;
    }

    void IOahuWatchedState.CheckWatchThread(HashSet<IOahuWatchedState> checkedInputs, ExporterStream? stream)
    {
        var loop = Bind();
        stream?.CheckLoop(loop);
        CheckThreadAndIdle(loop);
        // A direct subscription can already be watching inputs bound to an earlier loop on this thread.
        if (stream.HasValue || _inputs is null)
            CheckInputWatchThreads(checkedInputs, stream);
    }

    private void CheckInputWatchThreads(HashSet<IOahuWatchedState> checkedInputs, ExporterStream? stream)
    {
        // A screen checks ownership before WatchInputs and descends even through already-watched states.
        if (stream.HasValue)
            StateWatch.EnsureStack();

        foreach (var input in _builtInInputs)
        {
            if (checkedInputs.Add(input))
                input.CheckWatchThread(checkedInputs, stream);
        }
    }

    int IOahuWatchedState.Depth => _depth;

    int IOahuStateWatcher.Depth => _depth;

    void IOahuStateWatcher.Collect(List<IOahuStateWatcher> changed, long change)
    {
        // A change cannot propagate through a state whose loop no longer takes work.
        // Several paths from one change reach this state; the first one is enough.
        if (!_loop!.TakesWork || _lastChange == change)
            return;

        // No stack check here, unlike the other steps that go a level deeper: this one carries no value and stops at
        // an input that is not Oahu's own, so the depth limit bounds the stack it takes to a few kilobytes.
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
    IOahuLoopEntry? IOahuStateWatcher.TakeDelivery()
    {
        if (_queued || _observers.Live + _subscribing == 0)
            return null;

        _queued = true;
        return this;
    }

    // A state that cannot be watched delivered. Its replay, as this state starts watching it, queues nothing: no
    // observer or watcher has been added yet, and the subscriber is given the computed value itself.
    void IOahuStateWatcher.InputDelivered()
    {
        var loop = Volatile.Read(ref _loop)!;
        if (loop.IsOnThread)
        {
            // A loop that has ended delivers nothing more, and drops what it had queued.
            if (loop.DropWorkIfEnded())
                return;
        }
        else
        {
            if (!loop.TakesWork)
                return;
            loop.CheckThread(DeliveredOffThreadMessage);
        }

        loop.Enqueue(null, _self ??= [this]);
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
        var loop = Bind();
        CheckThreadAndIdle(loop);
        return loop;
    }

    // Returns the winning owner even if another thread bound the state during this call. A screen checks that owner
    // against its own loop before the thread check, so a state bound on another thread faults only the screen's loop.
    private OahuLoop Bind() =>
        Volatile.Read(ref _loop)
        ?? SourceLoop.Bind(_observers, ref _loop, affectsDerivedReads: true)
        ?? throw new InvalidOperationException(NoLoopMessage);

    // After the thread check: only the owning thread writes _switching.
    private void CheckThreadAndIdle(OahuLoop loop)
    {
        loop.CheckThread(SubscribedOffThreadMessage);
        if (_switching)
            throw new InvalidOperationException(BusyMessage);
    }

    // Starts watching the inputs, unless it is watching them. Returns null, or why an input refused, and then no
    // input stays watched. The refusal comes back as a value from every level, as TryWatch says.
    private Exception? WatchInputs(OahuLoop loop)
    {
        if (_inputs is not null)
            return null;

        // Each derived input watched below is one level deeper.
        if (StateWatch.OutOfStack() is { } outOfStack)
            return outOfStack;

        if (_hasCustomInputs && !loop.TakesWork)
        {
            // Replay still observes the built-in inputs' affinity, even though it does not keep them watched. A
            // refusal is thrown from wherever in the graph it is found, with no handler on the way, and is caught
            // here once, to be handed back as every other refusal is.
            try
            {
                if (_builtInInputs.Length > 0)
                    CheckInputWatchThreads(new HashSet<IOahuWatchedState>(ReferenceEqualityComparer.Instance), stream: null);
            }
            catch (Exception wrongThread) when (wrongThread is InvalidOperationException)
            {
                return wrongThread;
            }

            return null;
        }

        var inputs = new IDisposable?[_attach.Length];
        var attached = 0;
        Exception? refusal = null;
        _switching = true;
        try
        {
            for (; attached < inputs.Length; attached++)
            {
                // As one bound to another thread's loop does. The refusal comes back as a value.
                refusal = _attach[attached](this, out var watch);
                if (refusal is not null)
                    break;

                inputs[attached] = watch;
            }
        }
        finally
        {
            _switching = false;
            if (attached > 0)
                _inputs = inputs;

            // A refused attachment rolls back the watches already obtained. None may stay watched.
            if (attached < inputs.Length)
                StopWatchingInputs();
        }

        if (refusal is not null)
            return refusal;

        // Every built-in input was bound successfully. Unsubscribing cannot change its owner.
        _inputsBound = true;

        // An input's Subscribe may have ended the loop.
        if (_hasCustomInputs)
            loop.DropWorkIfEnded();
        return null;
    }

    private void StopWatchingIfUnused()
    {
        if (TakeInputsIfUnused() is { } inputs)
            StateWatch.Release(this, inputs);
    }

    // Whatever uses this state: to roll back a watch that was refused.
    private void StopWatchingInputs()
    {
        if (TakeInputs() is { } inputs)
            StateWatch.Release(this, inputs);
    }

    // The inputs to release, if no observer, subscribe or watcher is left, and null otherwise. Whoever is given them
    // must have StateWatch.Release release them, or hand them to the loop there that asked.
    private IDisposable?[]? TakeInputsIfUnused() =>
        _observers.Live + _subscribing == 0 && _watchers is not { Count: > 0 } ? TakeInputs() : null;

    private IDisposable?[]? TakeInputs()
    {
        if (_switching || _inputs is not { } inputs)
            return null;

        // Busy from now until the inputs are released, which StateWatch.Release does without going a level deeper for
        // each derived input: it needs no stack check, and cannot stop halfway for want of stack. Each input is
        // released, with all that leads to, before the next.
        _switching = true;
        return inputs;
    }

    void IOahuReleasing.ReleaseInput(
        IDisposable?[] inputs, int index, out IOahuReleasing? next, out IDisposable?[]? nextInputs)
    {
        next = null;
        nextInputs = null;
        if (inputs[index] is not { } input)
            return;

        var loop = _loop!;
        try
        {
            // A watch or subscription of Oahu's own hands back the state to release next. Anything else is the
            // input's own, and is disposed by calling it.
            if (input is IOahuWatching own)
                own.Release(out next, out nextInputs);
            else
                input.Dispose();
        }
        catch (Exception fault)
        {
            // An input's Dispose must not throw. A state of Oahu's own does not. One that is not, and throws, has
            // broken the state contract: that is a fault, and never thrown to the caller, so that what the caller is
            // thrown is always the outcome of its own call. The remaining inputs are still released.
            loop.RaiseFault(fault);
        }

        inputs[index] = null;
    }

    void IOahuReleasing.Released()
    {
        _switching = false;
        _inputs = null;
    }

    // The inputs stay as the release left them: those it had finished with are cleared, the others are still watched,
    // and the next release, when the state is again left unused, goes on with them, starting with the one it was at.
    // Until then the state does not follow an input that was released, and an observer that subscribes meanwhile is
    // given values that miss that input's changes. Nothing says so but a fault, so the loop faults, which ends the app.
    // The fault is made here and not in advance: raising one allocates in any case, as the loop records and reports
    // it. Clear the busy flag before calling the sink, which can reenter this state.
    void IOahuReleasing.Abandoned()
    {
        _switching = false;
        var loop = _loop!;
        try
        {
            loop.RaiseTraced(AbandonedMessage);
        }
        catch (Exception)
        {
            // Memory may be exhausted before the fault can be created or recorded. End the process with a constant
            // message so this fallback needs no allocation to describe the failure.
            try
            {
                loop.FailFast(AbandonedMessage);
            }
            catch (Exception)
            {
                // Only a test can replace FailFast with a delegate that throws. StateWatch must finish unwinding the
                // other states and let the original release exception reach its caller.
            }
        }
    }

    private sealed class Watching(DerivedState<T> state, OahuLoop loop, IOahuStateWatcher watcher) : IOahuWatching
    {
        private bool _disposed;

        // Only a derived state holds a watch, and it releases it through the loop in StateWatch.Release, which calls
        // Release below. This is here for what a dispose must mean, and nothing of Oahu's calls it.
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
            nextInputs = state.TakeInputsIfUnused();
            if (nextInputs is not null)
                next = state;
        }
    }
}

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
    : IOahuState<T>, IOahuDerivedState<T>, IOahuLoopEntry, IOahuWatchedState, IOahuStateWatcher, IOahuReleasing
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
    private readonly Action? _releaseAtLoopEnd;

    // The built-in inputs, in order. All inputs are versioned when _seen is non-null.
    private readonly IOahuWatchedState[] _builtInInputs;

    // The kept value. _seen holds each input's version when it was computed, _checked the process's count of changes
    // when the inputs were last found unchanged, and _version moves when a computed value differs from the one
    // before. Read and written wherever Current is read, which is not checked: the loop's thread, by the rules.
    private readonly long[]? _seen;
    private bool _kept;
    private T _value = default!;
    private long _checked;
    private long _version;

    // The loop's thread only. Its monitor is also the binding lock, as a state source's is.
    private readonly StateObservers<T> _observers;

    // Written once, under the binding lock, by the first subscribe; read on any thread, with Volatile.Read.
    private OahuLoop? _loop;

    // The loop's thread only. _inputs is what watching each input returned, while this state is watching them.
    private List<IOahuStateWatcher>? _watchers;
    private IDisposable?[]? _inputs;
    private bool _queued;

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
        _observers = new StateObservers<T>(DisposedOffThreadMessage, StopWatchingIfUnused);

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
            if (_builtInInputs.Length != inputs.Length)
                _releaseAtLoopEnd = StopWatchingInputs;

            _derivedInputs = inputs.OfType<IDerivedStateNode>().ToArray();
            _hasSharedInputs = DerivedEvaluation.HasSharedInputs(_derivedInputs);
        }

        // A state that keeps its value has no derived inputs here, so it is a leaf of its own.
        _leafRange = DerivedLeafRange.ForInputs(_derivedInputs);
    }

    public T Current
    {
        get
        {
            if (_seen is not null)
                return UpToDate();

            var evaluation = new DerivedEvaluation(_hasSharedInputs);
            return Compute(ref evaluation);
        }
    }

    ReadOnlySpan<IDerivedStateNode> IDerivedStateNode.Inputs => _derivedInputs;

    bool IDerivedStateNode.HasSharedInputs => _hasSharedInputs;

    DerivedLeafRange IDerivedStateNode.LeafRange => _leafRange;

    T IOahuDerivedState<T>.Evaluate(ref DerivedEvaluation evaluation) =>
        _seen is not null ? UpToDate() : Compute(ref evaluation);

    // For a state that keeps nothing. Each derived input the function reads is one level deeper.
    private T Compute(ref DerivedEvaluation evaluation)
    {
        StateWatch.EnsureStack();
        return _compute(ref evaluation);
    }

    bool IOahuWatchedState.IsVersioned => _seen is not null;

    long IOahuWatchedState.CurrentVersion()
    {
        UpToDate();
        return _version;
    }

    // The kept value, computed again first if an input's version has moved since it was computed. Only for a state
    // whose inputs are all versioned.
    private T UpToDate()
    {
        // Read before the inputs, so that a change made while this runs is found by the next read.
        var changes = StateWatch.Changes;
        if (_kept && _checked == changes)
            return _value;

        // Each input brought up to date below is one level deeper, and so is each one the function reads.
        StateWatch.EnsureStack();

        // Each input is brought up to date here, which is what makes one read compute each state once. The versions
        // are taken before the function reads the values: a version that is older than its value only costs another
        // computation.
        //
        // The kept value is dropped the moment one version is found moved, before that version is recorded. From
        // then on the recorded versions are those of new values, so the old value must never be given again: not if
        // a later input throws as it is brought up to date, nor if the function or the comparison throws.
        var inputs = _builtInInputs;
        var seen = _seen!;
        var had = _kept;
        var previous = _value;
        for (var i = 0; i < inputs.Length; i++)
        {
            var version = inputs[i].CurrentVersion();
            if (seen[i] != version)
            {
                _kept = false;
                _value = default!;
                seen[i] = version;
            }
        }

        if (!_kept)
        {
            var evaluation = new DerivedEvaluation(reuseInputs: false);
            var value = _compute(ref evaluation);

            // A value equal to the one before is no change: the states computed from this one keep theirs.
            if (!had || !EqualityComparer<T>.Default.Equals(previous, value))
                _version++;
            _value = value;
            _kept = true;
        }

        _checked = changes;
        return _value;
    }

    public IDisposable Subscribe(IObserver<T> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);

        var loop = BindAndCheckThread();
        if (WatchInputs(loop) is { } refusal)
            ExceptionDispatchInfo.Throw(refusal);

        // The inputs are released after the handler has ended, not inside it: a handler runs on top of the stack the
        // failure left, and releasing a deep graph there could overflow it.
        T value;
        ExceptionDispatchInfo? failed = null;
        try
        {
            value = Current;
        }
        catch (Exception failure)
        {
            failed = ExceptionDispatchInfo.Capture(failure);
            value = default!;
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

    void IOahuWatchedState.CheckWatchThread(HashSet<IOahuWatchedState> checkedInputs)
    {
        BindAndCheckThread();
        if (_inputs is null)
            CheckInputWatchThreads(checkedInputs);
    }

    private void CheckInputWatchThreads(HashSet<IOahuWatchedState> checkedInputs)
    {
        foreach (var input in _builtInInputs)
        {
            if (checkedInputs.Add(input))
                input.CheckWatchThread(checkedInputs);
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
        var loop = Volatile.Read(ref _loop)!;
        if (loop.IsOnThread)
        {
            // The input may still be enumerating its observers. Leave subscription disposal to an owner checkpoint.
            if (loop.DropWorkIfEnded())
                return;
        }
        else
        {
            if (!loop.TakesWork)
                return;
            loop.CheckThread(DeliveredOffThreadMessage);
        }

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
        if (_switching)
            throw new InvalidOperationException(BusyMessage);
        return loop;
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

        if (_releaseAtLoopEnd is not null && !loop.TakesWork)
        {
            // Replay still observes the built-in inputs' affinity, even though it does not keep them watched. A
            // refusal is thrown from wherever in the graph it is found, with no handler on the way, and is caught
            // here once, to be handed back as every other refusal is.
            try
            {
                if (_builtInInputs.Length > 0)
                    CheckInputWatchThreads(new HashSet<IOahuWatchedState>(ReferenceEqualityComparer.Instance));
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
            {
                _inputs = inputs;
                if (_releaseAtLoopEnd is not null)
                    loop.ReleaseOnEnd(_releaseAtLoopEnd);
            }

            // A refused attachment rolls back the watches already obtained. None may stay watched.
            if (attached < inputs.Length)
                StopWatchingInputs();
        }

        if (refusal is not null)
            return refusal;

        // An input's Subscribe may have ended the loop before its watch was registered.
        if (_releaseAtLoopEnd is not null && !loop.TakesWork)
            loop.FinishEnding();
        return null;
    }

    private void StopWatchingIfUnused()
    {
        if (_observers.Live == 0 && _watchers is not { Count: > 0 })
            StopWatchingInputs();
    }

    private void StopWatchingInputs()
    {
        if (_switching || _inputs is not { } inputs)
            return;

        // Busy from now until the inputs are released, which StateWatch.Release does without going a level deeper for
        // each derived input: it needs no stack check, and cannot stop halfway for want of stack. Each input is
        // released, with all that leads to, before the next.
        _switching = true;
        StateWatch.Release(this, inputs);
    }

    void IOahuReleasing.ReleaseInput(IDisposable?[] inputs, int index)
    {
        if (inputs[index] is not { } input)
            return;

        var loop = _loop!;
        try
        {
            input.Dispose();
        }
        catch (Exception fault) when (!loop.IsEndOfApp(fault))
        {
            // An input's Dispose must not throw. A state of Oahu's own does not. One that is not, and throws, has
            // broken the state contract: that is a fault, and never thrown to the caller, so that what the caller is
            // thrown is always the outcome of its own call. The remaining inputs are still released.
            loop.RaiseFault(fault);
        }

        // A nested end of the app can interrupt Dispose, and goes on out. That input and all remaining ones are then
        // kept, to be released when the loop's owner tries again.
        inputs[index] = null;
    }

    void IOahuReleasing.Released(bool completed)
    {
        _switching = false;
        if (!completed)
            return;

        _inputs = null;
        if (_releaseAtLoopEnd is not null)
            _loop!.RemoveReleaseOnEnd(_releaseAtLoopEnd);
    }

    private sealed class Watching(DerivedState<T> state, OahuLoop loop, IOahuStateWatcher watcher) : IOahuWatching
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

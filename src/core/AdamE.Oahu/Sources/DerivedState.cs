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

    // Registered with the loop while a release of this state's inputs stands interrupted, for a state that has no
    // _releaseAtLoopEnd: the loop's owner then finishes the release when it tries again. A state that has one is
    // registered through it already, and is never registered twice. The loop's thread only.
    private Action? _finishRelease;

    // The built-in inputs, in order. All inputs are versioned when _seen is non-null.
    private readonly IOahuWatchedState[] _builtInInputs;

    // The kept value. _seen holds each input's version when it was computed, _checked the process's count of changes
    // when the inputs were last found unchanged, _version moves when a stored value differs from the one before, and
    // _generation moves each time the kept value is stored or dropped.
    //
    // All of it is read and written under the monitor of _seen, on whatever thread reads Current: reading Current is
    // not checked, and a read writes here. Without the lock, a read on another thread could leave an old value
    // beside new versions, and the loop's thread would go on giving that value.
    //
    // The lock is held only to read and write these fields. Nothing of the app's runs under it: not the function,
    // not a value's Equals, not an input being brought up to date. So it cannot be part of a deadlock, whatever
    // locks that code takes.
    //
    // Two threads can therefore compute at once. One rule keeps that safe: a result is stored only if the kept value
    // has not been stored or dropped since the read took it. Otherwise the result is discarded and the read starts
    // again from what is kept now. So a computation never replaces one that started after it, and the value a
    // result was compared with is always the one it replaces.
    private readonly long[]? _seen;
    private bool _kept;
    private T _value = default!;
    private long _checked;
    private long _version;
    private long _generation;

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
                return UpToDate(out _);

            var evaluation = new DerivedEvaluation(_hasSharedInputs);
            return Compute(ref evaluation);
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
            // Read before the inputs, so that a change made while this runs is found by the next read.
            var changes = StateWatch.Changes;
            long generation;
            lock (seen)
            {
                if (_kept && _checked == changes)
                {
                    version = _version;
                    return _value;
                }

                generation = _generation;
            }

            // From here on, anything that throws leaves nothing kept: the check for stack, an input as it is brought up
            // to date, the function, or the comparison. The next read then has nothing to compare with, and stores
            // what it computes.
            //
            // That is done in a finally and not in a handler that rethrows. A read goes through this method once for
            // each level of a graph, and a handler at each level would run on top of the stack the failure left: a
            // few hundred of them, nested, overflow it.
            var settled = false;
            try
            {
                // Each input brought up to date below is one level deeper, and so is each one the function reads.
                StateWatch.EnsureStack();

                // Each input is brought up to date here, which is what makes one read compute each state once. The
                // versions are taken before the function reads the values: a version that is older than its value
                // only costs another computation.
                for (var i = 0; i < inputs.Length; i++)
                    versions[i] = inputs[i].CurrentVersion();

                bool had;
                T previous;
                lock (seen)
                {
                    // If another thread has stored a value since this read began, this is that value, and the result
                    // computed below will be discarded for it: the generation is the one this read began with.
                    had = _kept;
                    if (had && versions.SequenceEqual(seen))
                    {
                        _checked = changes;
                        version = _version;
                        settled = true;
                        return _value;
                    }

                    previous = _value;
                }

                // The function and the comparison run with no lock held.
                var evaluation = new DerivedEvaluation(reuseInputs: false);
                var value = _compute(ref evaluation);

                // Another thread may have stored a value while this one computed, perhaps from newer inputs. Then
                // this result is discarded, and the read starts again from what is kept now. Looked at here too, so
                // that a result that is already out of date is not compared with anything.
                lock (seen)
                {
                    if (_generation != generation)
                    {
                        settled = true;
                        continue;
                    }
                }

                var equal = had && EqualityComparer<T>.Default.Equals(previous, value);

                lock (seen)
                {
                    if (_generation != generation)
                    {
                        settled = true;
                        continue;
                    }

                    // A value equal to the kept one is no change: the states computed from this one keep theirs.
                    if (!equal)
                        _version++;
                    _generation++;
                    versions.CopyTo(seen);
                    _value = value;
                    _kept = true;
                    _checked = changes;
                    version = _version;
                    settled = true;
                    return value;
                }
            }
            finally
            {
                if (!settled)
                {
                    // Unless another thread has stored a value since: that one is not this read's to drop.
                    lock (seen)
                    {
                        if (_generation == generation)
                        {
                            _kept = false;
                            _value = default!;
                            _generation++;
                        }
                    }
                }
            }
        }
    }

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
        // No stack check here, as none where a change is collected: this carries no value and stops at an input that
        // is not Oahu's own, so the depth limit bounds the stack it takes to a few kilobytes.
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
            // Nothing is released here, in the middle of the input's delivery, though the input must allow it.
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

        // An input's Subscribe may have ended the loop.
        if (_releaseAtLoopEnd is not null)
            loop.DropWorkIfEnded();
        return null;
    }

    private void StopWatchingIfUnused()
    {
        if (TakeInputsIfUnused() is { } inputs)
            StateWatch.Release(this, inputs);
    }

    // Whatever uses this state: when its loop ends, and to roll back a watch that was refused.
    private void StopWatchingInputs()
    {
        if (TakeInputs() is { } inputs)
            StateWatch.Release(this, inputs);
    }

    // The inputs to release, if no observer and no watcher is left, and null otherwise. Whoever is given them must
    // have StateWatch.Release release them, or hand them to the loop there that asked.
    private IDisposable?[]? TakeInputsIfUnused() =>
        _observers.Live == 0 && _watchers is not { Count: > 0 } ? TakeInputs() : null;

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
        catch (Exception fault) when (!loop.IsEndOfApp(fault))
        {
            // An input's Dispose must not throw. A state of Oahu's own does not. One that is not, and throws, has
            // broken the state contract: that is a fault, and never thrown to the caller, so that what the caller is
            // thrown is always the outcome of its own call. The remaining inputs are still released.
            loop.RaiseFault(fault);
        }

        // A nested end of the app can interrupt Dispose, and goes on out. That input and all remaining ones are then
        // kept, and the loop's owner releases them when it tries again.
        inputs[index] = null;
    }

    void IOahuReleasing.Released(bool completed)
    {
        _switching = false;
        var loop = _loop!;
        if (!completed)
        {
            // The loop's end of the app interrupted the release, and some inputs are still watched. A state with an
            // input that is not Oahu's own is registered with the loop already. Any other is registered now, so that
            // the loop's owner finishes every interrupted release when it tries again, whatever the state's inputs.
            if (_releaseAtLoopEnd is null && _finishRelease is null)
                loop.ReleaseOnEnd(_finishRelease = StopWatchingInputs);
            return;
        }

        _inputs = null;
        if (_releaseAtLoopEnd is not null)
            loop.RemoveReleaseOnEnd(_releaseAtLoopEnd);
        if (_finishRelease is { } finish)
        {
            _finishRelease = null;
            loop.RemoveReleaseOnEnd(finish);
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

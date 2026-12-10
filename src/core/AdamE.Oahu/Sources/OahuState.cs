namespace AdamE.Oahu;

/// <summary>States computed from other states.</summary>
/// <remarks>
/// <para>
/// A forwarding <see cref="IOahuStateAdapter{T}"/> with a single compatible observable view supplies its backing
/// state as the input. The rules below apply to that state, including its depth, the value a derived state keeps
/// and when its delivery is queued. A state with several compatible views follows the rules for custom inputs.
/// </para>
/// <para>
/// <b>Values.</b> A derived state computes from its inputs' current values, so it changes as soon as an input
/// does. The function must be pure: it only reads the values it is given, returns equal results for equal values,
/// and neither changes a source nor subscribes to one. Oahu does not check this.
/// </para>
/// <para>
/// <b>When the function runs.</b> Over <see cref="StateSource{T}"/>, <see cref="EditableSource{T}"/> and derived
/// states over those, a derived state keeps its last value. Its function runs again at the next read of
/// <see cref="IOahuState{T}.Current"/>, subscription replay or delivery after an input's value has changed, with
/// the inputs' values at that time, and not before. So several changes between two reads run it once, with the
/// latest values, and reading it again runs nothing, with or without observers. A result equal to the one before,
/// as <see cref="EqualityComparer{T}.Default"/> compares them, counts as no change for the states computed from it.
/// So a function that reads anything but its inputs gives a stale value, and a derived state holds its last value
/// until it computes another. If the function throws, or the result's own Equals does, nothing is kept and the next
/// read runs the function again. Over any other
/// implementation of <see cref="IOahuState{T}"/>, which cannot say when it changes, nothing is kept, for that
/// derived state or any computed from it: each read, subscription replay and delivery starts a fresh evaluation,
/// within which each shared derived input is computed once. Keep such a function cheap.
/// </para>
/// <para>
/// <b>Delivery.</b> A derived state delivers as <see cref="StateSource{T}"/> does. A new observer receives the
/// computed value during its subscribe, by the same replay rule. After that the state computes its value once in each
/// of its deliveries and gives it to each observer that last received a different one, so two inputs that changed
/// before a turn, or two paths from one input, reach an observer as one value, and a change that leaves the result
/// equal reaches it as none.
/// </para>
/// <para>
/// <b>Order.</b> Over <see cref="StateSource{T}"/>, <see cref="EditableSource{T}"/> and other derived states, a
/// derived state's delivery is queued when a source it is computed from changes, at the first such change since its
/// last delivery. So it takes its place in the order the sources changed: a view model that sets a state and then
/// publishes an event delivers the derived value before the event, even when the dispatcher publishes it inside
/// <see cref="Hosting.IOahuDispatcher.TryPost"/> as it accepts the turn. One change queues the source's own delivery
/// first, and then every derived state it reaches, each behind the derived states it is computed from, however long
/// the chain and whichever paths lead to it. A state that was queued already keeps its place, so a derived state
/// queued by an earlier change of another source delivers ahead of them, with the value current then. Over any other
/// implementation of
/// <see cref="IOahuState{T}"/>, a derived state can only hear the input deliver, and delivers later in that same
/// turn, after the entries already queued.
/// </para>
/// <para>
/// <b>Depth.</b> A derived state over sources has a depth of 1, and a derived state over other derived states is
/// one deeper than its deepest input. A derived state may be at most 256 deep: making a deeper one throws an
/// <see cref="InvalidOperationException"/>. Reading, subscribing to and changing a graph take stack for each level,
/// and a stack overflow ends the process. Compute a long fold, such as a total over the items of a list, in one
/// derived state over the list. An input that is not Oahu's own counts as a source, whatever it is computed from.
/// </para>
/// <para>
/// <b>Stack.</b> The depth limit bounds the number of levels, not the stack each one takes: a level takes more
/// stack the larger the struct values it carries, so a deep graph of large structs can need more stack than its
/// thread has inside the limit. Reading a state, and starting to watch one, first ask the runtime at each level
/// whether enough stack is left, and throw an <see cref="InsufficientExecutionStackException"/> if not; in a
/// delivery that is a fault. Collecting a change, and checking the inputs' threads, do not ask: they carry no value,
/// and the depth limit bounds the stack they take. The runtime tells only whether a fixed reserve is left, and one
/// level takes several times the size of the struct values it carries, the most where several inputs are large
/// structs and are not Oahu's own. So a derived state's value, and each of its inputs' values, may be a struct of
/// at most 4 KiB: making one with a larger struct throws an <see cref="InvalidOperationException"/>. Carry a larger
/// value in a reference type, such as a record class. Disposing a subscription takes the same stack however deep
/// the graph is, through watches and subscriptions of Oahu's own. An input that is not Oahu's own, whose
/// disposable runs code that disposes a subscription in its turn, takes stack for each such one in a row.
/// </para>
/// <para>
/// <b>Lifetime.</b> A derived state watches its inputs only while it has observers, or a derived state over it does,
/// and needs no disposing: once its last observer has disposed its subscription, its inputs no longer refer to it.
/// It still refers to its inputs, and a derived state that keeps its last value goes on holding that value, and
/// what the value refers to, with or without observers, until it computes another or is itself collected.
/// </para>
/// <para>
/// <b>The loop and threads.</b> A derived state binds to a loop at its first subscribe, on a thread that has a loop,
/// and never binds to another. A subscribe on a thread with no loop, before it is bound, throws an
/// <see cref="InvalidOperationException"/> and subscribes nothing. Once it is bound, subscribing or disposing a
/// subscription on another thread is a fault, as for <see cref="StateSource{T}"/>. The first subscribe starts
/// watching the inputs, which binds each of them as a subscribe to it would, and is refused as that subscribe would
/// be. A read of <see cref="IOahuState{T}.Current"/> does not bind a state. Before anything in the graph binds,
/// one thread at a time may set it up and hand it to another thread. Once the state or a built-in input is bound,
/// reading it off the owning thread throws <see cref="InvalidOperationException"/> before evaluation.
/// A graph with built-in inputs bound on different threads has no common owner. Reading it throws
/// <see cref="InvalidOperationException"/> on either thread.
/// A source follows its loop, so once a source's
/// loop has stopped, faulted or been disposed, a change of that source still changes what
/// <see cref="IOahuState{T}.Current"/> computes and delivers nothing, also to a derived state bound to another loop.
/// Once a derived state's own loop has ended, input changes no longer queue delivery through that state.
/// Its <see cref="IOahuState{T}.Current"/> still computes from the inputs' current values.
/// A loop that ends releases no input watch: a derived state stops watching its inputs when its last observer
/// leaves, whether or not its loop has ended, so whoever made a subscription disposes it.
/// A new subscription outside a turn after the loop has ended, to a state with an input that is not Oahu's own, replays the
/// computed value without starting new input watches.
/// A fault during a turn stops the remaining observers and queued deliveries. A fresh subscription outside the turn can replay.
/// </para>
/// <para>
/// <b>Inputs that are not Oahu's own.</b> Starting and stopping to watch such an input calls its
/// <see cref="IObservable{T}.Subscribe"/> and disposes the subscription it returned. That code must not use a
/// derived state computed from the input: a subscribe to the derived state from it throws an
/// <see cref="InvalidOperationException"/> and subscribes nothing. An input whose
/// <see cref="IObservable{T}.Subscribe"/> throws is not watched, nor is any other input, and the exception goes to
/// the code that subscribed to the derived state. An input whose subscription throws when it is disposed is a fault
/// of the loop: the other inputs are still released, and the exception is not thrown to the caller.
/// </para>
/// <para>
/// <b>A function that throws.</b> On a read of <see cref="IOahuState{T}.Current"/> the exception goes to the reader,
/// and during a subscribe to the subscriber, and then nothing is subscribed. In a delivery it is a fault of the
/// loop, and no observer receives a value from that delivery.
/// </para>
/// </remarks>
public static class OahuState
{
    /// <summary>A state whose value is <paramref name="compute"/> of the value of <paramref name="input"/>.</summary>
    /// <param name="input">The state the value is computed from.</param>
    /// <param name="compute">A pure function from the input's value to this state's value.</param>
    /// <returns>The derived state.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The derived state would be more than 256 deep, or its value or an input's is a struct larger than 4 KiB.
    /// Resolving an input would follow more than 256 forwarding adapters, encounter a missing backing state,
    /// or follow a cycle.
    /// </exception>
    public static IOahuState<TResult> Derive<T, TResult>(IOahuState<T> input, Func<T, TResult> compute)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(compute);
        StateWatch.CheckValueSize<T>();
        StateWatch.CheckValueSize<TResult>();

        input = StateWatch.ResolveInput(input);
        return new DerivedState<TResult>(
            (ref DerivedEvaluation evaluation) => compute(evaluation.Read(input)),
            [(IOahuStateWatcher watcher, out IDisposable? watch) => StateWatch.Attach(input, watcher, out watch)],
            StateWatch.DepthOver(input),
            input);
    }

    /// <summary>A state whose value is <paramref name="compute"/> of the values of two states.</summary>
    /// <param name="first">The first state the value is computed from.</param>
    /// <param name="second">The second.</param>
    /// <param name="compute">A pure function from the inputs' values to this state's value.</param>
    /// <returns>The derived state.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The derived state would be more than 256 deep, or its value or an input's is a struct larger than 4 KiB.
    /// Resolving an input would follow more than 256 forwarding adapters, encounter a missing backing state,
    /// or follow a cycle.
    /// </exception>
    public static IOahuState<TResult> Derive<T1, T2, TResult>(
        IOahuState<T1> first, IOahuState<T2> second, Func<T1, T2, TResult> compute)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(compute);
        StateWatch.CheckValueSize<T1>();
        StateWatch.CheckValueSize<T2>();
        StateWatch.CheckValueSize<TResult>();

        first = StateWatch.ResolveInput(first);
        second = StateWatch.ResolveInput(second);
        return new DerivedState<TResult>(
            (ref DerivedEvaluation evaluation) => compute(evaluation.Read(first), evaluation.Read(second)),
            [
                (IOahuStateWatcher watcher, out IDisposable? watch) => StateWatch.Attach(first, watcher, out watch),
                (IOahuStateWatcher watcher, out IDisposable? watch) => StateWatch.Attach(second, watcher, out watch),
            ],
            Math.Max(StateWatch.DepthOver(first), StateWatch.DepthOver(second)),
            first, second);
    }

    /// <summary>A state whose value is <paramref name="compute"/> of the values of three states.</summary>
    /// <param name="first">The first state the value is computed from.</param>
    /// <param name="second">The second.</param>
    /// <param name="third">The third.</param>
    /// <param name="compute">A pure function from the inputs' values to this state's value.</param>
    /// <returns>The derived state.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The derived state would be more than 256 deep, or its value or an input's is a struct larger than 4 KiB.
    /// Resolving an input would follow more than 256 forwarding adapters, encounter a missing backing state,
    /// or follow a cycle.
    /// </exception>
    public static IOahuState<TResult> Derive<T1, T2, T3, TResult>(
        IOahuState<T1> first, IOahuState<T2> second, IOahuState<T3> third, Func<T1, T2, T3, TResult> compute)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(third);
        ArgumentNullException.ThrowIfNull(compute);
        StateWatch.CheckValueSize<T1>();
        StateWatch.CheckValueSize<T2>();
        StateWatch.CheckValueSize<T3>();
        StateWatch.CheckValueSize<TResult>();

        first = StateWatch.ResolveInput(first);
        second = StateWatch.ResolveInput(second);
        third = StateWatch.ResolveInput(third);
        return new DerivedState<TResult>(
            (ref DerivedEvaluation evaluation) =>
                compute(evaluation.Read(first), evaluation.Read(second), evaluation.Read(third)),
            [
                (IOahuStateWatcher watcher, out IDisposable? watch) => StateWatch.Attach(first, watcher, out watch),
                (IOahuStateWatcher watcher, out IDisposable? watch) => StateWatch.Attach(second, watcher, out watch),
                (IOahuStateWatcher watcher, out IDisposable? watch) => StateWatch.Attach(third, watcher, out watch),
            ],
            Math.Max(StateWatch.DepthOver(first), Math.Max(StateWatch.DepthOver(second), StateWatch.DepthOver(third))),
            first, second, third);
    }

    /// <summary>A state whose value is <paramref name="compute"/> of the values of four states.</summary>
    /// <param name="first">The first state the value is computed from.</param>
    /// <param name="second">The second.</param>
    /// <param name="third">The third.</param>
    /// <param name="fourth">The fourth.</param>
    /// <param name="compute">A pure function from the inputs' values to this state's value.</param>
    /// <returns>The derived state.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The derived state would be more than 256 deep, or its value or an input's is a struct larger than 4 KiB.
    /// Resolving an input would follow more than 256 forwarding adapters, encounter a missing backing state,
    /// or follow a cycle.
    /// </exception>
    public static IOahuState<TResult> Derive<T1, T2, T3, T4, TResult>(
        IOahuState<T1> first,
        IOahuState<T2> second,
        IOahuState<T3> third,
        IOahuState<T4> fourth,
        Func<T1, T2, T3, T4, TResult> compute)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(third);
        ArgumentNullException.ThrowIfNull(fourth);
        ArgumentNullException.ThrowIfNull(compute);
        StateWatch.CheckValueSize<T1>();
        StateWatch.CheckValueSize<T2>();
        StateWatch.CheckValueSize<T3>();
        StateWatch.CheckValueSize<T4>();
        StateWatch.CheckValueSize<TResult>();

        first = StateWatch.ResolveInput(first);
        second = StateWatch.ResolveInput(second);
        third = StateWatch.ResolveInput(third);
        fourth = StateWatch.ResolveInput(fourth);
        return new DerivedState<TResult>(
            (ref DerivedEvaluation evaluation) =>
                compute(evaluation.Read(first), evaluation.Read(second), evaluation.Read(third), evaluation.Read(fourth)),
            [
                (IOahuStateWatcher watcher, out IDisposable? watch) => StateWatch.Attach(first, watcher, out watch),
                (IOahuStateWatcher watcher, out IDisposable? watch) => StateWatch.Attach(second, watcher, out watch),
                (IOahuStateWatcher watcher, out IDisposable? watch) => StateWatch.Attach(third, watcher, out watch),
                (IOahuStateWatcher watcher, out IDisposable? watch) => StateWatch.Attach(fourth, watcher, out watch),
            ],
            Math.Max(
                Math.Max(StateWatch.DepthOver(first), StateWatch.DepthOver(second)),
                Math.Max(StateWatch.DepthOver(third), StateWatch.DepthOver(fourth))),
            first, second, third, fourth);
    }
}

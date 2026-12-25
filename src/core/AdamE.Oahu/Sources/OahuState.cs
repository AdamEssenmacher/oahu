using System.ComponentModel;
using System.Windows.Input;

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
/// until it computes another. Over a state made with <see cref="FromNotification{T}"/>, a derived state keeps its
/// value in the same way while it watches its inputs, since only then does that state listen. While nothing watches
/// it, each outermost read, replay or delivery calls that state's read function again and runs the functions over
/// it, and a result equal to the one before runs nothing further up. Within one outermost read, including the reads
/// its functions make, each derived state is computed at most once, and the read function runs once for each version
/// of that state: once, unless it starts listening or is signalled during the read. So a change the other system
/// makes without a signal during an outermost read is not seen until the next outermost read. If the
/// function throws, or the result's own Equals does, nothing is kept and the next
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
/// <b>Order.</b> Over <see cref="StateSource{T}"/>, <see cref="EditableSource{T}"/>, a state made with
/// <see cref="FromNotification{T}"/> and other derived states, a derived state's delivery is queued when a source it is computed from changes, at the first such change since its
/// last delivery. So it takes its place in the order the sources changed: a view model that sets a state and then
/// publishes an event delivers the derived value before the event, even when the dispatcher publishes it inside
/// <see cref="Hosting.IOahuDispatcher.TryPost"/> as it accepts the turn. One change queues the source's own delivery
/// first, and then every derived state it reaches, each behind the derived states it is computed from, however long
/// the chain and whichever paths lead to it. A state that was queued already keeps its place, so a derived state
/// queued by an earlier change of another source delivers ahead of them, with the value current then. Over any other
/// implementation of
/// <see cref="IOahuState{T}"/>, a derived state can only hear the input deliver, and delivers later in that same
/// turn, after the entries already queued. An adapter over a system that notifies without the value can take its
/// place in the order with <see cref="FromNotification{T}"/>.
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

    /// <summary>
    /// A state over a value another system holds, which that system tells of a change without the value, such as a
    /// property with a change notification or an observable stream. <paramref name="read"/> gives the value, and
    /// <paramref name="listen"/> starts the notifications: each call of the first action it is given is a signal that
    /// the value may have changed, and its second reports that the other system failed for good.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Values.</b> <see cref="IOahuState{T}.Current"/> calls <paramref name="read"/> each time it is read on its
    /// own, on the thread that reads it. Reads nested in one outermost read of a derived state over it, on one thread,
    /// share one call of <paramref name="read"/> for each version of the state, and the value it gave is let go when
    /// that outermost read ends; a read on another thread makes its own call. A delivery calls it once, and a
    /// subscribe once for the replay. Keep it cheap, and make it only read.
    /// </para>
    /// <para>
    /// <b>Signals.</b> A signal is to this state what <see cref="StateSource{T}.Set"/> is to a state source. It reads
    /// nothing: it records a change, so that a derived state over this one computes again at its next read and keeps
    /// its value until then, and it queues this state's delivery and every derived state over it, behind it, inside
    /// the signal, at the first signal since its last delivery. So a derived state over it takes its place in the
    /// order the sources changed, in the same round. The delivery reads the value and gives it to each observer that
    /// last received a different one, as <see cref="EqualityComparer{T}.Default"/> compares them: a signal after which
    /// <paramref name="read"/> gives an equal value delivers nothing to an observer, and a derived state over it that
    /// computes an equal result delivers nothing either. A signal during a delivery turn, including one that
    /// <paramref name="read"/> sends itself, is delivered later in that turn, as a set during an observer's callback
    /// is. A read that signals every time it runs never settles, and the turn faults at its round limit.
    /// </para>
    /// <para>
    /// <b>Listening.</b> The state calls <paramref name="listen"/> only while it has an observer, or a derived state
    /// over it has one: at its first subscribe, or as the first such derived state starts watching it, and on the loop's
    /// thread. When the last of them leaves, it disposes what <paramref name="listen"/> returned, and the action it
    /// was given changes nothing from then on, on the loop's thread; a later subscribe calls
    /// <paramref name="listen"/> again with a new action. The action may be called during <paramref name="listen"/>,
    /// as a source that replays its value does. The state disposes what <paramref name="listen"/> returned only when
    /// the last subscription or watch is disposed, also after its loop has ended: whoever subscribed disposes. While
    /// the state does not listen, nothing can tell it of a change: each outermost read of a derived state over it
    /// reads it again, once for each version in that read, so a change made without a signal during that read is seen
    /// by the next one, and a read of a derived state over it from the disposal of what
    /// <paramref name="listen"/> returned reads it again too. When a derived state starts to watch it and that makes
    /// it start listening, a value the derived state kept is computed again before it is given; if the state was
    /// listening already, the value it kept stands unless the state changed since. The state listens whether or not
    /// its loop has ended, so a derived state over it never keeps a stale value.
    /// </para>
    /// <para>
    /// <b>The loop and threads.</b> The state binds to a loop at its first subscribe, or as a derived state over it
    /// starts watching it, on a thread that has a loop, and never to another: before that, a subscribe on a thread with
    /// no loop throws an <see cref="InvalidOperationException"/> and subscribes nothing. Since it listens only once it
    /// is bound, a signal never comes before the binding. Once it is bound, a subscribe, disposing a subscription or a
    /// signal on another thread is a fault, as a set of a bound state source on another thread is: it is reported, the
    /// caller is thrown an <see cref="OahuFaultException"/>, and nothing changes. That holds for a signal through an
    /// action whose listening has ended too. A signal is never posted to the loop's thread: move the notification to
    /// that thread before it reaches the action. Reading <see cref="IOahuState{T}.Current"/> is not checked, except
    /// through a derived state, which checks as it does for a state source. Before the state binds, separate derived
    /// states over it may be read on several threads at once, each by one thread at a time: each outermost read takes
    /// a version of the state of its own, which no other read is given, so a derived state never keeps a value on the
    /// strength of another read. Once its loop has stopped, faulted or been disposed, a signal still records the
    /// change, and no delivery runs.
    /// </para>
    /// <para>
    /// <b>Failures.</b> What <paramref name="read"/> throws goes to the code that read <see cref="IOahuState{T}.Current"/>,
    /// or to the subscriber, and then nothing is subscribed and, if no one else uses the state, it stops listening. In
    /// a delivery it is a fault, and no observer receives a value from that delivery. What <paramref name="listen"/>
    /// throws goes to the code that subscribed, to this state or to a derived state over it, and nothing is subscribed
    /// or listened to, as for an input of a derived state whose <see cref="IObservable{T}.Subscribe"/> throws. A
    /// <paramref name="listen"/> that returns null is refused the same way, with an
    /// <see cref="InvalidOperationException"/>, and its action changes nothing. A disposable that throws when it is
    /// disposed is a fault, never thrown to the code that disposed the last subscription. <paramref name="listen"/>
    /// and the disposable it returns must not subscribe to this state: such a subscribe throws an
    /// <see cref="InvalidOperationException"/> and subscribes nothing.
    /// </para>
    /// <para>
    /// <b>The other system fails.</b> When it fails for good, as an observable stream that calls
    /// <see cref="IObserver{T}.OnError"/> does, <paramref name="listen"/> passes the exception to the second action it
    /// was given, which reports it as a fault of the state's loop, as <see cref="StateSource{T}.ReportFault"/> does: on
    /// any thread, as it is, and once for one exception instance. In an app the call does not return. It reports also
    /// once its listening has ended. A null exception throws an <see cref="ArgumentNullException"/>.
    /// </para>
    /// <para>
    /// <b>In a graph and on a screen.</b> The state counts as a source: a derived state over it has a depth of 1. A
    /// contract property typed <see cref="IOahuState{T}"/> may return it, and the exporter checks its loop as it does
    /// for <see cref="StateSource{T}"/>. It may also return a forwarding <see cref="IOahuStateAdapter{T}"/> over it:
    /// the exporter checks the loop of the state the adapter forwards to, and subscribes through the adapter. This is
    /// the shape for a state adapter: the state listens for as long as anything observes or watches it, a derived
    /// state over the adapter included, which never calls the adapter's own subscribe.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The type of the value: a type a contract value may have.</typeparam>
    /// <param name="read">Gives the value now.</param>
    /// <param name="listen">
    /// Starts telling the first given action of each change, and the second of a failure that ends the changes, and
    /// returns what stops it when it is disposed.
    /// </param>
    /// <returns>The state.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static IOahuState<T> FromNotification<T>(
        Func<T> read, Func<Action, Action<Exception>, IDisposable> listen)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(listen);
        return new NotificationState<T>(read, listen);
    }

    /// <summary>
    /// A state over a property of an object that raises <see cref="INotifyPropertyChanged.PropertyChanged"/>:
    /// <paramref name="read"/> gives the property's value, and each <see cref="INotifyPropertyChanged.PropertyChanged"/>
    /// for the property is a signal that it may have changed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The state is one made with <see cref="FromNotification{T}"/>, and every rule of that state holds for it. It
    /// listens by adding a handler to <see cref="INotifyPropertyChanged.PropertyChanged"/> of
    /// <paramref name="owner"/>, and stops by removing it: the handler is there only while the state is observed or
    /// watched, so an owner that lives longer than the state holds it only while something uses it.
    /// </para>
    /// <para>
    /// <b>Signals.</b> An event whose <see cref="PropertyChangedEventArgs.PropertyName"/> is
    /// <paramref name="propertyName"/>, compared ordinally, is a signal, and so is one whose name is null or empty,
    /// which says that every property may have changed. An event for any other name is not. Pass the name with
    /// <c>nameof</c>. The state reads nothing as the event is raised: its delivery calls <paramref name="read"/>,
    /// later in the turn. An event that is a signal, raised on another thread than the loop's, is a fault, thrown to the
    /// code that raised it, as a signal there is. An event for another property is not looked at, on any thread.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The type of the value: a type a contract value may have.</typeparam>
    /// <param name="owner">The object that raises the event.</param>
    /// <param name="propertyName">The name of the property, as the event gives it.</param>
    /// <param name="read">Gives the property's value now.</param>
    /// <returns>The state.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is empty.</exception>
    public static IOahuState<T> FromProperty<T>(INotifyPropertyChanged owner, string propertyName, Func<T> read)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(read);
        return new NotificationState<T>(
            read, (signal, _) => new PropertyListener(owner, propertyName, signal), NotificationMessages.FromProperty);
    }

    /// <summary>
    /// A state over whether a command can execute: its value is <see cref="ICommand.CanExecute"/> with a null
    /// parameter, and each <see cref="ICommand.CanExecuteChanged"/> is a signal that it may have changed.
    /// </summary>
    /// <remarks>
    /// The state is one made with <see cref="FromNotification{T}"/>, and every rule of that state holds for it. It
    /// listens by adding a handler to <see cref="ICommand.CanExecuteChanged"/> of <paramref name="command"/> only while
    /// it is observed or watched, and removes it when the last observer or watch leaves. What
    /// <see cref="ICommand.CanExecute"/> throws goes where a throw of the read goes. Each event is a signal, and one raised
    /// on another thread than the loop's is a fault, thrown to the code that raised it.
    /// <para>
    /// It is for a command that takes no parameter, as it asks <c>CanExecute(null)</c>. CommunityToolkit's
    /// <c>RelayCommand&lt;T&gt;</c> over a non-nullable value type, such as <c>RelayCommand&lt;int&gt;</c>, answers
    /// false to null without asking its predicate, so a state over one is always false; other commands decide for
    /// themselves what null means. Whether a row's command can run belongs in the row.
    /// </para>
    /// </remarks>
    /// <param name="command">The command.</param>
    /// <returns>The state.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="command"/> is null.</exception>
    public static IOahuState<bool> FromCanExecute(ICommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return new NotificationState<bool>(
            () => command.CanExecute(null), (signal, _) => new CanExecuteListener(command, signal),
            NotificationMessages.FromCanExecute);
    }

    // Removes a handler whose add threw; what the remove throws is let go, as the add's failure is the one thrown.
    private static void RemoveAfterRefusal(Action remove)
    {
        try
        {
            remove();
        }
        catch (Exception)
        {
            // The add's failure is thrown.
        }
    }

    // A handler on PropertyChanged for the time a state made with FromProperty, or an editable made with
    // OahuEditable.FromProperty, listens.
    internal sealed class PropertyListener : IDisposable
    {
        private readonly INotifyPropertyChanged _owner;
        private readonly string _propertyName;
        private readonly Action _signal;

        public PropertyListener(INotifyPropertyChanged owner, string propertyName, Action signal)
        {
            _owner = owner;
            _propertyName = propertyName;
            _signal = signal;
            try
            {
                owner.PropertyChanged += OnPropertyChanged;
            }
            catch
            {
                // The handler counts as added from before its add: one the add kept before it threw is removed. The
                // state does not listen, so the handler changes nothing even if this remove throws too.
                RemoveAfterRefusal(() => owner.PropertyChanged -= OnPropertyChanged);
                throw;
            }
        }

        public void Dispose() => _owner.PropertyChanged -= OnPropertyChanged;

        private void OnPropertyChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (string.IsNullOrEmpty(args.PropertyName) || string.Equals(args.PropertyName, _propertyName, StringComparison.Ordinal))
                _signal();
        }
    }

    // A handler on CanExecuteChanged for the time a state made with FromCanExecute listens.
    private sealed class CanExecuteListener : IDisposable
    {
        private readonly ICommand _command;
        private readonly Action _signal;

        public CanExecuteListener(ICommand command, Action signal)
        {
            _command = command;
            _signal = signal;
            try
            {
                command.CanExecuteChanged += OnCanExecuteChanged;
            }
            catch
            {
                // As for PropertyListener.
                RemoveAfterRefusal(() => command.CanExecuteChanged -= OnCanExecuteChanged);
                throw;
            }
        }

        public void Dispose() => _command.CanExecuteChanged -= OnCanExecuteChanged;

        private void OnCanExecuteChanged(object? sender, EventArgs args) => _signal();
    }
}

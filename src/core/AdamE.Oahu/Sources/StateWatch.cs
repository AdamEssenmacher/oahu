using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>
/// A state of Oahu's own that tells its watchers as it changes, inside the change, so that a derived state takes its
/// place in the loop's queue then, behind this state's own delivery, and not a round later.
/// </summary>
internal interface IOahuWatchedState
{
    /// <summary>
    /// How far the state is from a source: 0 for a source, and for a derived state one more than the greatest of its
    /// inputs. An input always has a smaller depth than a state computed from it.
    /// </summary>
    int Depth { get; }

    /// <summary>
    /// Starts telling <paramref name="watcher"/> of each change. It binds the state and checks the thread as a
    /// subscribe does, and replays nothing. Disposing <paramref name="watch"/> stops it, on the loop's thread.
    /// </summary>
    /// <returns>
    /// Null, or why the state refused the watch, and then <paramref name="watch"/> is null. The refusal is returned
    /// and not thrown: a derived state watches its inputs level by level, and an exception handler at each level,
    /// to release what that level had watched, would run on top of the stack the failure left, and overflow it.
    /// </returns>
    Exception? TryWatch(IOahuStateWatcher watcher, out IDisposable? watch);

    /// <summary>
    /// Binds and checks the thread as a watch would, without adding a watcher. The set avoids checking shared inputs
    /// repeatedly when a derived state checks its graph. For a screen subscription, also checks each built-in
    /// input against the exporter's loop.
    /// </summary>
    void CheckWatchThread(HashSet<IOahuWatchedState> checkedInputs, ExporterStream? stream);

    /// <summary>Checks the thread of each bound built-in input without binding an unbound state.</summary>
    void CheckReadThread(long readToken);

    /// <summary>
    /// Whether every change of the state's value moves <see cref="CurrentVersion"/>: true for a source, and for a
    /// derived state whose inputs are all states of Oahu's own for which it is true. A derived state over such
    /// states keeps its value between reads.
    /// </summary>
    bool IsVersioned { get; }

    /// <summary>
    /// Whether <see cref="CurrentVersion"/> can be relied on between two moves of <see cref="StateWatch.Changes"/>
    /// only while the state is watched: true for a state made with <see cref="OahuState.FromNotification{T}"/>, which
    /// hears of its changes only while it listens, and for a derived state with such a state below it. A derived
    /// state that keeps its value over one takes that value on trust only while it is watching its inputs, or once it
    /// has checked them in the running <see cref="ReadEpoch"/>; a read of any such derived state enters an epoch.
    /// </summary>
    bool VersionedOnlyWhileWatched { get; }

    /// <summary>
    /// A count that moves whenever the state's value changes. A derived state brings itself up to date first, which
    /// runs its function if an input changed, and throws what the function throws. Only when
    /// <see cref="IsVersioned"/> is true.
    /// </summary>
    long CurrentVersion();
}

/// <summary>A derived state whose inputs <see cref="StateWatch.Release"/> stops watching.</summary>
internal interface IOahuReleasing
{
    /// <summary>
    /// Releases what watching one input returned, if it is still there, and then clears it from
    /// <paramref name="inputs"/>. A failure of the input's own code is a fault.
    /// </summary>
    /// <param name="inputs">What watching each input returned.</param>
    /// <param name="index">The one to release.</param>
    /// <param name="next">
    /// The derived state that this left with no observer and no watcher, if the input was a watch or subscription of
    /// Oahu's own: the state to release next. Null otherwise. Assign it only once its inputs have been taken, which
    /// marks it busy: from then on it is the release's to finish, and if this method throws after the assignment, the
    /// release tells the state that it was left.
    /// </param>
    /// <param name="nextInputs">That state's inputs, when <paramref name="next"/> is not null.</param>
    void ReleaseInput(IDisposable?[] inputs, int index, out IOahuReleasing? next, out IDisposable?[]? nextInputs);

    /// <summary>The release is over: every input has been released.</summary>
    void Released();

    /// <summary>
    /// An exception left the release before it was over. The state is no longer releasing, and keeps what it had not
    /// released, for its next release to go on with. It must not throw.
    /// </summary>
    void Abandoned();
}

/// <summary>What watching a state of Oahu's own, or subscribing to one, returned.</summary>
/// <remarks>
/// Its <see cref="IDisposable.Dispose"/> is for anyone: it detaches, and if that leaves its state with no observer and
/// no watcher, it has the state release its own inputs before it returns. <see cref="Release"/> is for the loop in
/// <see cref="StateWatch.Release"/>, which is releasing a graph: it detaches in the same way, and hands the state back
/// to that loop to release, so that the loop does not go a level deeper for each state. Both operations check the
/// bound loop's thread before detaching, even after the loop ends.
/// </remarks>
internal interface IOahuWatching : IDisposable
{
    /// <summary>Detaches, and gives the state this leaves unused, with its inputs, or null.</summary>
    void Release(out IOahuReleasing? next, out IDisposable?[]? nextInputs);
}

/// <summary>Has a watcher hear of one input's changes, as <see cref="StateWatch.Attach"/> does.</summary>
internal delegate Exception? WatchInput(IOahuStateWatcher watcher, out IDisposable? watch);

/// <summary>What a watched state, or the observer of any other state, tells a derived state.</summary>
internal interface IOahuStateWatcher
{
    /// <summary>As <see cref="IOahuWatchedState.Depth"/>, for the derived state that is watching.</summary>
    int Depth { get; }

    /// <summary>
    /// Adds this watcher to <paramref name="changed"/>, and then the watchers of its own state, unless
    /// <paramref name="change"/> has reached it already by another path. It runs no user code.
    /// </summary>
    void Collect(List<IOahuStateWatcher> changed, long change);

    /// <summary>Marks the watcher queued and returns its entry if it has observers and needs delivery.</summary>
    IOahuLoopEntry? TakeDelivery();

    /// <summary>A state that cannot be watched delivered a value to the watcher's observer.</summary>
    void InputDelivered();
}

// Keep the closed interface chosen by each adapter when Derive accepts a wider value type.
internal interface IStateBacking<out T>
{
    IStateBacking<T>? GetNext(bool atLimit);
    IOahuState<T> Input { get; }
}

internal sealed class StateBacking<T>(IOahuState<T> state) : IStateBacking<T>, IOahuState<T>
{
    private IOahuState<T> State { get; } = state;

    public IStateBacking<T>? GetNext(bool atLimit) => StateWatch.BackingFor(State, atLimit);

    // Built-in states have a single value interface and the graph needs their watch, version and depth.
    // For a custom state, dispatch both operations through the interface the adapter actually forwards to.
    public IOahuState<T> Input => State is IOahuWatchedState ? State : this;
    public T Current => State.Current;
    public IDisposable Subscribe(IObserver<T> observer) => State.Subscribe(observer);

    // A cycle revisits the same object through the same closed interface, regardless of its own equality.
    public override bool Equals(object? obj) => obj is StateBacking<T> other && ReferenceEquals(State, other.State);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(State);
}

/// <summary>
/// The outermost read of a derived state over a state made with <see cref="OahuState.FromNotification{T}"/>, on this
/// thread. While such a state does not listen, nothing tells it of a change, so each read must look at it afresh; but
/// within one read every state of the graph is computed once. An epoch is that one read: it starts when the outermost
/// <see cref="IOahuState{T}.Current"/> of such a derived state starts on the thread, including the read a replay or a
/// delivery makes, and ends when it returns or throws. Reads nested in it, by the graph's own functions or by a
/// notification state's read function, share it.
/// </summary>
/// <remarks>
/// <para>
/// Its number is unique in the process, never 0, and never reused, so a state that recorded an epoch on one thread
/// never mistakes it for a later read on this or another thread. Only reads of derived states with such an input
/// below them enter an epoch: no other read pays for it.
/// </para>
/// <para>
/// What a notification state remembers for one read, the version it gave and the value it read, belongs to the read
/// and not to the state: it is kept in tables of the thread, which the outermost read clears as it ends. So another
/// thread's read never sees or replaces it, and nothing it refers to outlives the read. The tables are kept for the
/// thread's next read, so a read allocates nothing once they have grown.
/// </para>
/// </remarks>
internal static class ReadEpoch
{
    // The tables written in the running epoch, to clear as it ends. Kept, emptied, for the next one.
    [ThreadStatic]
    private static List<IEpochTable>? t_written;

    private static long s_last;

    [ThreadStatic]
    private static long t_current;

    [ThreadStatic]
    private static int t_depth;

    /// <summary>The epoch of the read running on this thread, or 0 outside one.</summary>
    internal static long Current => t_current;

    /// <summary>Enters a read: the outermost one starts a new epoch. Pair with <see cref="Exit"/> in a finally.</summary>
    internal static void Enter()
    {
        if (t_depth++ == 0)
            t_current = Interlocked.Increment(ref s_last);
    }

    internal static void Exit()
    {
        if (--t_depth != 0)
            return;

        t_current = 0;
        if (t_written is { Count: > 0 } written)
        {
            foreach (var table in written)
                table.Clear();
            written.Clear();
        }
    }

    /// <summary>Has the running epoch clear <paramref name="table"/> as it ends. Once for each epoch.</summary>
    internal static void Written(IEpochTable table) => (t_written ??= []).Add(table);
}

/// <summary>What one thread's running read remembers, cleared as the read ends. It runs no user code.</summary>
internal interface IEpochTable
{
    void Clear();
}

internal static class StateWatch
{
    private const string OutOfStackMessage =
        "A derived state ran out of stack. Reading, subscribing to and changing a derived state take stack for each " +
        "derived state it is computed through, and more the larger a struct value is. Make the graph shallower, or " +
        "carry large values in a reference type, such as a record class.";

    /// <summary>
    /// Throws if the thread is nearly out of stack. Called by each step that goes one derived state deeper, before
    /// it changes anything, so that a graph too deep for its thread fails with an exception that can be caught. A
    /// stack overflow ends the process.
    /// </summary>
    /// <remarks>
    /// The runtime tells only whether a fixed reserve is left: about 118 KiB as measured on the desktop runtime on
    /// arm64, and not measured elsewhere. One level of a read takes about five times the size of a struct value,
    /// measured there in a Release build. So the check covers values of up to a few kilobytes. One level of a
    /// larger struct can take more than the reserve, and then the stack overflows after the check has passed, which
    /// is why <see cref="CheckValueSize"/> refuses one.
    /// </remarks>
    /// <exception cref="InsufficientExecutionStackException">The thread is nearly out of stack.</exception>
    internal static void EnsureStack()
    {
        if (OutOfStack() is { } failure)
            throw failure;
    }

    // The releases in progress on this thread, innermost last.
    [ThreadStatic]
    private static List<Releasing>? t_releasing;

    /// <summary>
    /// Has <paramref name="state"/> stop watching <paramref name="inputs"/>, one after another, each with all that
    /// its release leads to, before the next. It is done when this returns.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Releasing an input that is a derived state can leave that state unused, so that it releases its own inputs,
    /// and so on down a graph. Done by one call inside another, that takes stack for every level, and a release
    /// cannot be undone halfway if the stack runs out. So the states that are releasing are kept in a list, and this
    /// loop works through them, innermost first, which is the order the calls would have had.
    /// </para>
    /// <para>
    /// A watch or subscription of Oahu's own, released by this loop, does not release its state: it hands the state
    /// back, and the loop adds it to the list. Nothing else tells the loop what comes next. An input's own
    /// disposable is disposed by calling it. If its code releases a state of Oahu's, by disposing a subscription,
    /// that is a call of this method from inside this one, and it is finished before that code goes on. That takes
    /// a level of stack for each such disposable in a row, as its own code does.
    /// </para>
    /// </remarks>
    /// <param name="state">The state that stops watching <paramref name="inputs"/>.</param>
    /// <param name="inputs">The state's input watches, released in order.</param>
    /// <param name="insert">
    /// For tests only: puts each state this call releases on the list in place of <see cref="List{T}.Add"/>. It
    /// must either add the entry or throw without adding it, as <see cref="List{T}.Add"/> does when it cannot grow
    /// the list. A state it adds and then throws for would be told twice that its release was left.
    /// </param>
    internal static void Release(
        IOahuReleasing state, IDisposable?[] inputs, Action<List<Releasing>, Releasing>? insert = null)
    {
        var outer = t_releasing?.Count ?? 0;
        IOahuReleasing? pending = state;
        IDisposable?[]? pendingInputs = inputs;

        // No rule of Oahu's has an exception leave this loop: what an input's own code throws is a fault, raised where
        // it is caught, and a fault unwinds nothing. What nobody expects still can, such as running out of memory as
        // the list grows.
        try
        {
            var releasing = t_releasing ??= [];
            do
            {
                if (pending is not null)
                {
                    // Tests can interrupt this call's insertion without exhausting memory or affecting other releases.
                    var entry = new Releasing(pending, pendingInputs!);
                    if (insert is null)
                        releasing.Add(entry);
                    else
                        insert(releasing, entry);
                    pending = null;
                }

                var innermost = releasing[^1];
                if (innermost.Next == innermost.Inputs.Length)
                {
                    releasing.RemoveAt(releasing.Count - 1);
                    innermost.State.Released();
                    continue;
                }

                var index = innermost.Next;
                releasing[^1] = innermost with { Next = index + 1 };
                innermost.State.ReleaseInput(innermost.Inputs, index, out pending, out pendingInputs);
            }
            while (releasing.Count > outer);
        }
        finally
        {
            // Taking a state's inputs marks it busy. It stays pending until the list holds it, even if
            // ReleaseInput throws after handing it back. Abandon it before unwinding its parents.
            pending?.Abandoned();

            // Only after such an exception is anything of this call's left. The list is the thread's: it would keep
            // those states and their inputs for as long as the thread lives, and a release this one runs inside would
            // go on with them as its own. Each is told that its release was left, innermost first, so that it does not
            // stay busy for good. It is not told that the release is over, as it is not.
            while (t_releasing is { } releasing && releasing.Count > outer)
            {
                var left = releasing[^1];
                releasing.RemoveAt(releasing.Count - 1);
                left.State.Abandoned();
            }
        }
    }

    internal readonly record struct Releasing(IOahuReleasing State, IDisposable?[] Inputs, int Next = 0);

    /// <summary>The largest struct a derived state's value, or one of its inputs' values, may be, in bytes.</summary>
    internal const int MaxValueSize = 4096;

    /// <summary>
    /// Throws if <typeparamref name="T"/> is a struct larger than <see cref="MaxValueSize"/>. At that size one level
    /// of a read takes about 20 KiB for a state that keeps its value, whatever the number of inputs: its inputs are
    /// brought up to date before its function is called, so only its own value is on the stack while a read goes
    /// deeper. For a state that keeps nothing, the function's arguments are on the stack as the last one is read:
    /// with four inputs of this size a level takes about 36 KiB. Both are inside the reserve
    /// <see cref="EnsureStack"/> can vouch for, which is about 118 KiB where it was measured.
    /// </summary>
    /// <exception cref="InvalidOperationException">The type is a struct that is too large.</exception>
    internal static void CheckValueSize<T>()
    {
        if (typeof(T).IsValueType && System.Runtime.CompilerServices.Unsafe.SizeOf<T>() > MaxValueSize)
        {
            // The same text whatever the culture of the thread, as every message of Oahu's is.
            var size = System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
            throw new InvalidOperationException(string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"A derived state's value, and the values of its inputs, may be structs of at most {MaxValueSize:N0} " +
                $"bytes, and {typeof(T)} takes {size:N0}. Reading a derived state takes stack in proportion to the " +
                $"size of a struct value, for each derived state it is computed through. Carry the value in a " +
                $"reference type, such as a record class."));
        }
    }

    /// <summary>As <see cref="EnsureStack"/>, giving the exception to the caller to return and not throw.</summary>
    /// <remarks>It is given this call's stack trace, which names the state that ran out, since it may never be thrown
    /// from here.</remarks>
    internal static InsufficientExecutionStackException? OutOfStack() =>
        System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? null
            : (InsufficientExecutionStackException)System.Runtime.ExceptionServices.ExceptionDispatchInfo
                .SetCurrentStackTrace(new InsufficientExecutionStackException(OutOfStackMessage));

    // Moves on every change of every source, on any thread. A derived state that has checked its inputs since the
    // last move need not check them again, so one change costs each derived state one check, whatever the paths.
    private static long s_changes;

    /// <summary>The number of source changes so far, in the whole process.</summary>
    internal static long Changes => Volatile.Read(ref s_changes);

    /// <summary>Records that a source's value changed. After the source has written its value and its version.</summary>
    internal static void NoteChange() => Interlocked.Increment(ref s_changes);

    // Every state of a loop changes on that loop's thread, so a number is never reused there, and the list is free
    // whenever a change starts: telling the watchers runs no user code.
    [ThreadStatic]
    private static long t_lastChange;

    [ThreadStatic]
    private static List<IOahuStateWatcher>? t_changed;

    /// <summary>
    /// Queues the deliveries of every derived state a change reaches through <paramref name="watchers"/>, each once,
    /// and each behind the derived states it is computed from: in the order of their depth, and, at one depth, in the
    /// order the change reached them.
    /// </summary>
    internal static void EnqueueDeliveries(List<IOahuStateWatcher> watchers, Queue<IOahuLoopEntry> queue)
    {
        var change = ++t_lastChange;

        var changed = t_changed ??= [];
        try
        {
            for (var i = 0; i < watchers.Count; i++)
                watchers[i].Collect(changed, change);

            // An insertion sort: it keeps the order of equal depths, and a chain arrives sorted.
            for (var i = 1; i < changed.Count; i++)
            {
                var moving = changed[i];
                var to = i;
                for (; to > 0 && changed[to - 1].Depth > moving.Depth; to--)
                    changed[to] = changed[to - 1];
                changed[to] = moving;
            }

            for (var i = 0; i < changed.Count; i++)
            {
                if (changed[i].TakeDelivery() is { } entry)
                    queue.Enqueue(entry);
            }
        }
        finally
        {
            changed.Clear();
        }
    }

    /// <summary>
    /// The greatest depth a derived state may have. Watching, collecting a change and computing a value each take
    /// stack for every level, and a stack overflow ends the process and cannot be caught. A graph
    /// overflows a 512 KB stack at about 1,900 levels in a Release build on arm64, so this leaves room for larger
    /// frames: a Debug build, another processor, the functions' own locals. It does not make a graph safe whatever
    /// its values are: a level's frames grow with the size of a struct value, by how much depending on the platform
    /// and on how the runtime compiled the code, so a graph inside the limit can need more stack than its thread
    /// has. <see cref="EnsureStack"/> is what keeps that from ending the process.
    /// </summary>
    internal const int MaxDepth = 256;

    internal static IStateBacking<T>? BackingFor<T>(IOahuState<T> input, bool atLimit) =>
        input is IOahuStateAdapter<T> adapter ? CaptureBacking(adapter, atLimit) : null;

    // A runtime type can have one compatible view for one T and several for another.
    private static class AdapterCaptures<T>
    {
        internal static readonly ConditionalWeakTable<Type, Func<IOahuStateAdapter<T>, IStateBacking<T>>?> ByType = new();
    }

    private static IStateBacking<T>? CaptureBacking<T>(IOahuStateAdapter<T> adapter, bool atLimit)
    {
        var capture = AdapterCaptures<T>.ByType.GetOrAdd(adapter.GetType(), static (_, instance) => FindCapture(instance), adapter);
        if (capture is null)
            return null;
        if (atLimit)
            throw new InvalidOperationException($"A backing chain can have at most {MaxDepth} forwarding adapters.");
        return capture(adapter);
    }

    [DynamicDependency(nameof(IOahuStateAdapter<>.CaptureBacking), typeof(IOahuStateAdapter<>))]
    private static Func<IOahuStateAdapter<T>, IStateBacking<T>>? FindCapture<T>(IOahuStateAdapter<T> adapter)
    {
        // Current and Subscribe can dispatch to different implementations when several views widen to T.
        // Only unwrap a view when both operations have a single compatible interface.
        Type? declaredAdapter = null;
        var foundObservable = false;
        foreach (var view in adapter.GetType().GetInterfaces())
        {
            if (!view.IsGenericType)
                continue;

            var definition = view.GetGenericTypeDefinition();
            if (definition == typeof(IOahuStateAdapter<>) &&
                typeof(IOahuStateAdapter<T>).IsAssignableFrom(view))
                declaredAdapter = view;
            if (definition != typeof(IObservable<>) || !typeof(IObservable<T>).IsAssignableFrom(view))
                continue;

            if (foundObservable)
                return null;
            foundObservable = true;
        }

        if (declaredAdapter is null)
            return null;
        if (declaredAdapter == typeof(IOahuStateAdapter<T>))
            return static instance => instance.CaptureBacking();

        // Bind the same nonvirtual helper on the declared adapter interface so the next hop retains its value type.
        var capture = typeof(IOahuStateAdapter<T>).GetMethod(nameof(adapter.CaptureBacking),
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var declaredCapture = (MethodInfo)declaredAdapter.GetMemberWithSameMetadataDefinitionAs(capture);
        var invoker = MethodInvoker.Create(declaredCapture);
        return instance => (IStateBacking<T>)invoker.Invoke(instance)!;
    }

    /// <summary>Resolves forwarding adapters once, before the derived state captures its inputs.</summary>
    internal static IOahuState<T> ResolveInput<T>(IOahuState<T> input)
    {
        if (BackingFor(input, atLimit: false) is not { } backing)
            return input;

        HashSet<IStateBacking<T>>? visited = null;
        for (var hops = 1; backing.GetNext(atLimit: hops == MaxDepth) is { } next; hops++)
        {
            visited ??= [];
            if (!visited.Add(backing))
                throw new InvalidOperationException("A state adapter's backing states form a cycle.");

            backing = next;
        }

        return backing.Input;
    }

    /// <summary>The depth of a state computed from <paramref name="input"/>, if it were its only input.</summary>
    internal static int DepthOver<T>(IOahuState<T> input) => input is IOahuWatchedState watched ? watched.Depth + 1 : 1;

    /// <summary>
    /// Has <paramref name="watcher"/> hear of the changes of <paramref name="input"/>: as it changes, if it is a state
    /// of Oahu's own, and otherwise as it delivers.
    /// </summary>
    /// <returns>Null, or why the input refused, as <see cref="IOahuWatchedState.TryWatch"/> says.</returns>
    internal static Exception? Attach<T>(IOahuState<T> input, IOahuStateWatcher watcher, out IDisposable? watch)
    {
        if (input is IOahuWatchedState watched)
            return watched.TryWatch(watcher, out watch);

        // The one place an input's own code runs. Caught here, at the level it was thrown, and handed back.
        try
        {
            watch = input.Subscribe(new Delivered<T>(watcher));
            return null;
        }
        catch (Exception refusal)
        {
            watch = null;
            return refusal;
        }
    }

    // The observer a derived state gives a state that cannot be watched. Such a state never completes or fails; one
    // that does anyway tells the derived state nothing.
    private sealed class Delivered<T>(IOahuStateWatcher watcher) : IObserver<T>
    {
        public void OnNext(T value) => watcher.InputDelivered();

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }
}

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
    /// subscribe does, and replays nothing. Disposing the result stops it, on the loop's thread.
    /// </summary>
    IDisposable Watch(IOahuStateWatcher watcher);

    /// <summary>
    /// Binds and checks the thread as a watch would, without adding a watcher. The set avoids checking shared inputs
    /// repeatedly when a derived state checks its graph.
    /// </summary>
    void CheckWatchThread(HashSet<IOahuWatchedState> checkedInputs);

    /// <summary>
    /// Whether every change of the state's value moves <see cref="CurrentVersion"/>: true for a source, and for a
    /// derived state whose inputs are all states of Oahu's own for which it is true. A derived state over such
    /// states keeps its value between reads.
    /// </summary>
    bool IsVersioned { get; }

    /// <summary>
    /// A count that moves whenever the state's value changes. A derived state brings itself up to date first, which
    /// runs its function if an input changed, and throws what the function throws. Only when
    /// <see cref="IsVersioned"/> is true.
    /// </summary>
    long CurrentVersion();
}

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

    /// <summary>Queues the watcher's delivery, if it has observers and is not queued. It runs no user code.</summary>
    void QueueDelivery();

    /// <summary>A state that cannot be watched delivered a value to the watcher's observer.</summary>
    void InputDelivered();
}

internal static class StateWatch
{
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
    internal static void Changed(List<IOahuStateWatcher> watchers)
    {
        var change = ++t_lastChange;

        // Taken for the duration, so that a change made from inside a host's dispatcher, as a delivery is queued,
        // would use a list of its own.
        var changed = t_changed ?? [];
        t_changed = null;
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
                changed[i].QueueDelivery();
        }
        finally
        {
            changed.Clear();
            t_changed = changed;
        }
    }

    /// <summary>
    /// The greatest depth a derived state may have. Watching, collecting a change, releasing a watch and computing a
    /// value each take stack for every level, and a stack overflow ends the process and cannot be caught. A graph
    /// overflows a 512 KB stack at about 1,900 levels in a Release build on arm64, so this leaves room for larger
    /// frames: a Debug build, another processor, the functions' own locals. It does not make a graph safe whatever
    /// its values are: a level's frames grow with the size of a struct value, and 256 levels of 1 KiB structs
    /// overflow a 1 MiB stack.
    /// </summary>
    internal const int MaxDepth = 256;

    /// <summary>The depth of a state computed from <paramref name="input"/>, if it were its only input.</summary>
    internal static int DepthOver<T>(IOahuState<T> input) => input is IOahuWatchedState watched ? watched.Depth + 1 : 1;

    /// <summary>
    /// Has <paramref name="watcher"/> hear of the changes of <paramref name="input"/>: as it changes, if it is a state
    /// of Oahu's own, and otherwise as it delivers.
    /// </summary>
    internal static IDisposable Attach<T>(IOahuState<T> input, IOahuStateWatcher watcher) =>
        input is IOahuWatchedState watched ? watched.Watch(watcher) : input.Subscribe(new Delivered<T>(watcher));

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

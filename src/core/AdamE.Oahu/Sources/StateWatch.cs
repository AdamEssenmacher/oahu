namespace AdamE.Oahu;

/// <summary>
/// A state of Oahu's own that tells its watchers as it changes, inside the change, so that a derived state takes its
/// place in the loop's queue then, behind this state's own delivery, and not a round later.
/// </summary>
internal interface IOahuWatchedState
{
    /// <summary>
    /// Starts telling <paramref name="watcher"/> of each change. It binds the state and checks the thread as a
    /// subscribe does, and replays nothing. Disposing the result stops it, on the loop's thread.
    /// </summary>
    IDisposable Watch(IOahuStateWatcher watcher);
}

/// <summary>What a watched state, or the observer of any other state, tells a derived state.</summary>
internal interface IOahuStateWatcher
{
    /// <summary>
    /// A watched state changed. Called inside the change, on the loop's thread. It only queues: it runs no user code.
    /// A watcher reached by several paths from one change is called once for each.
    /// </summary>
    void InputChanged();

    /// <summary>A state that cannot be watched delivered a value to the watcher's observer.</summary>
    void InputDelivered();
}

internal static class StateWatch
{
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

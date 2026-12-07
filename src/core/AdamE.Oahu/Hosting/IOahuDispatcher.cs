namespace AdamE.Oahu.Hosting;

/// <summary>
/// The thread an <see cref="OahuLoop"/> serves, as its host provides it: a check for whether the caller is on that
/// thread, and a way to run work on it later. In an app it is the UI thread and its run loop.
/// </summary>
/// <remarks>
/// <para>
/// A host implements it for its platform's UI thread. One dispatcher serves one thread, for as long as the loops
/// created over it are alive.
/// </para>
/// <para>
/// Both members may be called on any thread, at the same time, so an implementation must be thread-safe. The loop
/// calls them on its own thread, and on others too: <see cref="TryPost"/> on a thread that posts work to the loop,
/// or that disposes it, as an <see langword="async"/> test's teardown can, and either member on the thread a fault
/// was raised on.
/// </para>
/// <para>
/// The host must also make sure the dispatcher's thread has a <see cref="SynchronizationContext"/> that posts back to
/// that thread, because the loop installs none. An app needs it: the code after an <see langword="await"/> in a view
/// model's method must resume on the loop's thread, since changing a source bound to the loop on another thread is a
/// fault.
/// </para>
/// <para>
/// Ending the app after a fault needs nothing from the dispatcher: the loop asks its <see cref="IOahuFaultSink"/>,
/// on the thread where the fault was raised. So a fault on a loop whose dispatcher has stopped taking work still
/// ends the process, and while an app shuts down, nothing may change a source off the UI thread.
/// </para>
/// </remarks>
public interface IOahuDispatcher
{
    /// <summary>Whether the caller is on the dispatcher's thread.</summary>
    /// <remarks>
    /// May be called on any thread; it must be thread-safe. It must be <see langword="true"/> exactly on the thread the
    /// loop was created on, and <see langword="false"/> on every other. It must not throw, and it must give the same
    /// answer for a thread every time it is asked.
    /// </remarks>
    bool IsOnThread { get; }

    /// <summary>
    /// Queues <paramref name="action"/> to run on the dispatcher's thread, in a later pass of its run loop, unless the
    /// dispatcher has stopped taking work.
    /// </summary>
    /// <remarks>
    /// <para>
    /// May be called on any thread; it must be thread-safe. Actions run in the order they were posted. The loop posts
    /// its delivery turns with it, and other work that must run on the dispatcher's thread.
    /// </para>
    /// <para>
    /// <see cref="TryPost"/> only queues the action. When called on the dispatcher's thread, it returns before the
    /// action runs, and until it returns it runs nothing of the loop's: no action the loop posted, this one or an
    /// older one, no pass of the run loop, and no call into an <see cref="OahuExporter"/>. The loop treats a delivery
    /// turn or other work of its own run inside <see cref="TryPost"/> on the dispatcher's thread as a fault, and does
    /// not run it there. A call into an exporter from inside it is a fault too, and does nothing. Changing a source
    /// from inside it only queues, and is allowed, and so is disposing the loop. A dispatcher that closes its screens
    /// as it stops taking work returns <see langword="false"/> first and disposes their exporters once
    /// <see cref="TryPost"/> has returned, or disposes the loop, which it may do inside <see cref="TryPost"/>.
    /// </para>
    /// <para>
    /// The platform APIs a dispatcher wraps promise only that the action is queued. That nothing of the loop's runs
    /// inside the call is Oahu's own rule. Some APIs that post to the UI thread run the action at once when they are
    /// called on that thread, such as MAUI's <c>MainThread.BeginInvokeOnMainThread</c> and Android's
    /// <c>Activity.RunOnUiThread</c>, so they cannot be used for it. When called on another thread, the dispatcher
    /// may dequeue and run the action while the posting thread is still returning: the rule is the dispatcher
    /// thread's own.
    /// </para>
    /// <para>
    /// The actions the loop posts throw nothing. What the code they run throws is a fault, and a fault ends the app
    /// through the <see cref="IOahuFaultSink"/>, by a call made where it was raised, and never as an exception that
    /// comes out of a posted action. So the dispatcher has no exception of the loop's to pass on or to catch.
    /// </para>
    /// <para>
    /// An exception thrown by <see cref="TryPost"/> itself is treated as <see langword="false"/>. A loop whose delivery
    /// turn or other work is refused stops, as <see cref="OahuLoop"/> describes. The one exception is the drop that
    /// <see cref="OahuLoop.Dispose"/> posts when it is called on another thread: the loop has ended already, so a
    /// refusal of it stops nothing, and the loop ignores it.
    /// </para>
    /// </remarks>
    /// <param name="action">The work to run.</param>
    /// <returns>
    /// <see langword="true"/> when the dispatcher accepted <paramref name="action"/> for exactly one execution on its thread;
    /// <see langword="false"/> when the dispatcher has stopped taking work, as a UI thread does while the app shuts
    /// down, and the action will never run. A platform API that reports whether it took the work, such as Android's
    /// <c>Handler.post</c> or WinUI's <c>DispatcherQueue.TryEnqueue</c>, gives the answer to return. A dispatcher that
    /// returns <see langword="true"/> must run the action: the loop posts no other turn while one is pending, so a turn
    /// that never runs makes the loop stop delivering, and nothing reports it.
    /// </returns>
    bool TryPost(Action action);
}

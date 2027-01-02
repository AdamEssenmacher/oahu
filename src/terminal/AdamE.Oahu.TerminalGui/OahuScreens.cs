using AdamE.Oahu.Hosting;
using AdamE.Oahu.TerminalGui;
using Terminal.Gui.App;

namespace AdamE.Oahu;

/// <summary>Runs Oahu on the UI thread of a Terminal.Gui application.</summary>
/// <remarks>
/// A view reads its C# contract directly: it reads <c>Current</c> and <c>Items</c>, proposes edits with
/// <c>Edit</c> and calls the view model's methods. The app owns its <see cref="IApplication"/>, its views and its
/// navigation.
/// </remarks>
public static class OahuScreens
{
    /// <summary>
    /// Creates the Oahu loop on the calling thread, builds the root with <paramref name="createRoot"/> and runs it
    /// until its session ends.
    /// </summary>
    /// <param name="app">An initialized application, whose <c>Init</c> was called on this thread.</param>
    /// <param name="createRoot">
    /// Builds the view models and the runnable to run. It is called once the loop exists, so it can mount and
    /// subscribe.
    /// </param>
    /// <param name="options">Handlers for failures, faults and tracing, or null for the defaults.</param>
    /// <remarks>
    /// <para>
    /// While the run lasts, the thread's <see cref="SynchronizationContext"/> is the host's, also inside a dialog
    /// run with <c>app.Run</c>: the code after an <c>await</c> resumes on this thread, in a later pass of the host's
    /// queue. Each iteration of Terminal.Gui's main loop starts with a pass, and goes on to another while the queue
    /// holds work, for a few milliseconds. Work posted from another thread runs in the next iteration. A callback
    /// that throws there is a fault, which ends the process.
    /// </para>
    /// <para>
    /// Run a dialog from a view's own event, such as a button's, from the code after an <c>await</c>, from a
    /// refresh or from an event's handler given to <see cref="OahuObservations"/>: the loop goes on delivering to
    /// the dialog's views and to the views behind it. An observer the app subscribes itself runs inside the loop's
    /// turn, and a dialog run there shows no change until it closes.
    /// </para>
    /// <para>
    /// When the session ends, the host disposes the runnable, closes the mounts that are still open, newest first,
    /// disposes the loop, runs the callbacks it had already accepted and restores the thread's previous context. An
    /// exception from the factory or from the session reaches the caller after the same teardown. The app disposes
    /// <paramref name="app"/> itself, which restores the terminal.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> or <paramref name="createRoot"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The application is not initialized, the call is not on its main thread, the thread is already inside a run
    /// or has another loop, or the factory returned null.
    /// </exception>
    public static void Run(IApplication app, Func<IRunnable> createRoot, OahuHostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(createRoot);
        if (!app.Initialized)
            throw new InvalidOperationException("Call Init on the application before OahuScreens.Run.");
        if (app.MainThreadId != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Call OahuScreens.Run on the thread that initialized the application.");

        new TerminalGuiThreadHost(options, OahuLoop.EndProcess).Run(app, createRoot);
    }

    /// <summary>A snapshot of the open screens of this thread's run, in opening order. Empty outside a run.</summary>
    /// <remarks>A closed screen leaves the list even if an outgoing view still holds a lease.</remarks>
    public static IReadOnlyList<OahuOpenScreen> OpenScreens => TerminalGuiThreadHost.Active?.OpenScreens ?? [];

    /// <summary>Mounts a view model under its contract interface. Dispose the mount to withdraw its ID.</summary>
    /// <remarks>
    /// Mount on the UI thread inside <see cref="Run"/>. The contract needs an exporter registration, which the
    /// core's source generator writes. Use the interface explicitly, as in
    /// <c>Mount&lt;IBookViewModel&gt;(book)</c>. This overload leaves ownership of the model with the caller.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The calling thread is not inside a run.</exception>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return Mounts().Mount(viewModel, null);
    }

    /// <summary>Mounts a model and disposes the resource after close and the last view's release.</summary>
    /// <remarks>After the argument and thread checks, even a failed mount disposes the resource.</remarks>
    /// <exception cref="InvalidOperationException">The calling thread is not inside a run.</exception>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel, IDisposable owned)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(owned);
        return Mounts().Mount(viewModel, owned);
    }

    /// <summary>Builds a model with a new scope. The scope owns the model and the resources added to it.</summary>
    /// <remarks>
    /// A failed factory closes the scope. Otherwise it closes after the mount and the last view's release.
    /// Release child views before releasing the parent whose scope owns their mounts.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The calling thread is not inside a run.</exception>
    public static OahuMount Mount<[OahuContractLookup] TContract>(Func<OahuScope, TContract> factory)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        return Mounts().Mount(factory);
    }

    /// <summary>Acquires a view's lease for an open mount of exactly this contract on the calling UI thread.</summary>
    /// <returns>Null for an unknown, closed, other-thread or mismatched mount, and outside a run.</returns>
    public static OahuScreenLease<TContract>? Resolve<TContract>(long id) where TContract : class =>
        TerminalGuiThreadHost.Active?.Mounts.Resolve<TContract>(id);

    private static MountRegistry Mounts() =>
        (TerminalGuiThreadHost.Active ?? throw new InvalidOperationException(
            "Mount on the UI thread inside OahuScreens.Run, for example in the factory that builds the root.")).Mounts;
}

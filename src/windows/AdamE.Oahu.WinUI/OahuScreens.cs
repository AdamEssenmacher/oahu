using AdamE.Oahu.Hosting;
using AdamE.Oahu.WinUI;
using Microsoft.UI.Dispatching;

namespace AdamE.Oahu;

/// <summary>Starts Oahu on a WinUI 3 UI thread.</summary>
/// <remarks>
/// Call from <c>App.OnLaunched</c> before creating view models. Windows on the same thread share the loop. The
/// loop lives with the thread, so closing one window leaves other windows running. WinUI's synchronization
/// context brings an awaited call back to that thread.
/// </remarks>
public static class OahuScreens
{
    [ThreadStatic]
    private static OahuLoop? t_loop;

    /// <summary>Starts the loop with default handlers. Does nothing if this host already started it.</summary>
    /// <exception cref="InvalidOperationException">
    /// The thread lacks a WinUI dispatcher or its synchronization context, or already has another host's loop.
    /// </exception>
    public static void Initialize() => Start(null);

    /// <summary>Starts the loop with the supplied handlers. Only the first call can set them.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The thread lacks a WinUI dispatcher or its synchronization context, or already has a loop.
    /// </exception>
    public static void Initialize(OahuHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Start(options);
    }

    [ThreadStatic]
    private static MountRegistry? t_mounts;

    /// <summary>A snapshot of the open screens on this UI thread, in opening order. Empty before initialization.</summary>
    /// <remarks>A closed screen leaves the list even if an outgoing view still holds a lease.</remarks>
    public static IReadOnlyList<OahuOpenScreen> OpenScreens => t_loop?.OpenScreens ?? [];

    /// <summary>Mounts a view model under its contract interface. Dispose the mount to withdraw its ID.</summary>
    /// <remarks>
    /// Mount on the WinUI thread. The first mount initializes the loop with defaults if necessary. The
    /// contract needs an exporter registration. Use the interface explicitly, as in
    /// <c>Mount&lt;IBookViewModel&gt;(book)</c>. This overload leaves ownership of the model with the caller.
    /// </remarks>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Initialize();
        return t_mounts!.Mount(viewModel, null);
    }

    /// <summary>Mounts a model and disposes the resource after close and the last view's release.</summary>
    /// <remarks>After argument checks and loop initialization, even a failed mount disposes the resource.</remarks>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel, IDisposable owned)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(owned);
        Initialize();
        return t_mounts!.Mount(viewModel, owned);
    }

    /// <summary>Builds a model with a new scope. The scope owns the model and the resources added to it.</summary>
    /// <remarks>
    /// A failed factory closes the scope. Otherwise it closes after the mount and the last view's release.
    /// Release child views before releasing the parent whose scope owns their mounts.
    /// </remarks>
    public static OahuMount Mount<[OahuContractLookup] TContract>(Func<OahuScope, TContract> factory)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        Initialize();
        return t_mounts!.Mount(factory);
    }

    /// <summary>Acquires a view's lease for an open mount of exactly this contract on the calling UI thread.</summary>
    /// <returns>Null for an unknown, closed, other-thread or mismatched mount.</returns>
    public static OahuScreenLease<TContract>? Resolve<TContract>(long id) where TContract : class =>
        t_mounts?.Resolve<TContract>(id);

    private static void Start(OahuHostOptions? options)
    {
        if (t_loop is not null)
        {
            if (options is not null)
                throw new InvalidOperationException(
                    "This UI thread already has an Oahu loop. Supply options on the first call to Initialize.");
            return;
        }

        var queue = DispatcherQueue.GetForCurrentThread();
        if (queue is null || SynchronizationContext.Current is not DispatcherQueueSynchronizationContext)
        {
            throw new InvalidOperationException(
                "Call OahuScreens.Initialize on the WinUI UI thread after WinUI has installed its dispatcher " +
                "and synchronization context, for example in App.OnLaunched.");
        }

        var host = new WinUIThreadHost(action => queue.TryEnqueue(action.Invoke), options, OahuLoop.EndProcess);
        t_loop = host.CreateLoop();
        t_mounts = new MountRegistry(host);
    }
}

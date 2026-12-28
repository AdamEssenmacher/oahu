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
    }
}

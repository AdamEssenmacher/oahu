namespace AdamE.Oahu;

/// <summary>A screen registered with the native mount registry, which the app's native views find by its ID.</summary>
/// <remarks>
/// <para>
/// Only the core creates a mount: a host gets one from <see cref="Hosting.OahuScreen{TScreen}.RegisterMount"/>.
/// From then on the mount stands for the screen, and code that knows nothing of the platform can hold it, such as a
/// view model that composes a child screen and publishes the child's <see cref="Id"/> in its own contract values.
/// Holding or closing a child's mount is composition. It tells a view model nothing about its own screen.
/// </para>
/// <para>
/// Disposing the mount, its screen's owner or the screen's exporter requests the same ordered close, and each resource
/// is closed once whichever of them is disposed, and however often.
/// </para>
/// </remarks>
public sealed class OahuMount : IDisposable
{
    // Dropped once the mount sees its screen closed, so a mount kept after the close keeps nothing of the screen.
    private IOahuMountedScreen? _screen;

    internal OahuMount(long id, IOahuMountedScreen screen)
    {
        Id = id;
        _screen = screen;
    }

    /// <summary>The ID the native registry returned for this screen. It can be read on any thread.</summary>
    /// <remarks>
    /// The registry issues a positive ID and never issues it again within the process, so a stale ID never names
    /// another screen. The core refuses an ID that is not positive; that it is not repeated is the registry's duty.
    /// The ID is a plain value: it can be copied anywhere, including into a contract value as a <see langword="long"/>,
    /// and it carries no authority. Only the mount, the screen's owner or its exporter closes the screen. Oahu calls
    /// the host's <c>unregister</c> callback once, when the screen's close is requested, or, if the close was requested
    /// before <c>register</c> returned, when the close runs. The ID stops resolving once that callback has removed the
    /// registry entry: Oahu does not call it again after it throws, so an entry it left in place still resolves.
    /// </remarks>
    public long Id { get; }

    /// <summary>Where the screen's close has got to, however it was requested.</summary>
    /// <remarks>
    /// Read it on the UI thread. A read on another thread is not checked and can see a stale state, while
    /// <see cref="Dispose"/> on another thread reports a fault. After <see cref="Dispose"/> returns on the UI thread,
    /// the state is <see cref="OahuMountState.Closed"/> if the close began then, or <see cref="OahuMountState.Closing"/>
    /// if it waits for a later dispatcher pass. Once the mount has read <see cref="OahuMountState.Closed"/>, here or in
    /// <see cref="Dispose"/>, it lets go of the screen and answers <see cref="OahuMountState.Closed"/> from then on.
    /// </remarks>
    public OahuMountState State
    {
        get
        {
            if (_screen is not { } screen)
                return OahuMountState.Closed;
            var state = screen.MountState;
            if (state == OahuMountState.Closed)
                _screen = null;
            return state;
        }
    }

    /// <summary>
    /// Closes the screen as disposing its owner does: removes the mount, closes the native screen, disposes its
    /// exporter, then disposes the host-owned resource, once.
    /// </summary>
    /// <remarks>
    /// Call on the UI thread; a call on another thread reports a fault and closes nothing. Once the mount has seen its
    /// screen closed, this does nothing. Inside a native call the unregister callback runs at once, the rest of the
    /// close waits for a later UI pass, and <see cref="State"/> reads <see cref="OahuMountState.Closing"/> until then.
    /// If shutdown leaves no dispatcher pass to run it, call Dispose again on the UI thread after the loop ends and
    /// native calls return. Work that must follow teardown belongs in the resource given to
    /// <see cref="Hosting.OahuExporter.CreateOwnedScreen{TScreen}"/>, which is disposed last. A host can hold the
    /// resource back: the Blazor host disposes it once no component shows the screen, which can be after this returns
    /// and <see cref="State"/> reads <see cref="OahuMountState.Closed"/>. Cleanup failures reach the loop's failure sink;
    /// a broken seam rule follows the loop's fault path.
    /// </remarks>
    public void Dispose()
    {
        if (_screen is not { } screen)
            return;
        // The screen's owner is the once-guard: a repeated request reaches it until the mount sees the close.
        screen.Dispose();
        if (screen.MountState == OahuMountState.Closed)
            _screen = null;
    }
}

// The screen a mount stands for, without its platform handle type.
internal interface IOahuMountedScreen : IDisposable
{
    OahuMountState MountState { get; }
}

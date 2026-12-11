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
    private readonly IOahuMountedScreen _screen;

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
    /// and it carries no authority. Only the mount, the screen's owner or its exporter closes the screen.
    /// </remarks>
    public long Id { get; }

    /// <summary>Where the screen's close has got to, however it was requested. Read it on the UI thread.</summary>
    /// <remarks>
    /// After <see cref="Dispose"/> returns, the state is <see cref="OahuMountState.Closed"/> if the close ran then, or
    /// <see cref="OahuMountState.Closing"/> if it waits for a later dispatcher pass.
    /// </remarks>
    public OahuMountState State => _screen.MountState;

    /// <summary>
    /// Closes the screen as disposing its owner does: removes the mount, closes the native screen, disposes its
    /// exporter, then disposes the host-owned resource, once.
    /// </summary>
    /// <remarks>
    /// Call on the UI thread. Inside a native call the close waits for a later UI pass and <see cref="State"/> reads
    /// <see cref="OahuMountState.Closing"/> until then. If shutdown leaves no dispatcher pass to run it, call Dispose
    /// again on the UI thread after the loop ends and native calls return. Work that must follow teardown belongs in
    /// the resource given to <see cref="Hosting.OahuExporter.CreateOwnedScreen{TScreen}"/>, which is disposed last.
    /// Cleanup failures reach the loop's failure sink; a broken seam rule follows the loop's fault path.
    /// </remarks>
    public void Dispose() => _screen.Dispose();
}

// The screen a mount stands for, without its platform handle type.
internal interface IOahuMountedScreen : IDisposable
{
    OahuMountState MountState { get; }
}

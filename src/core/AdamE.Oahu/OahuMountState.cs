namespace AdamE.Oahu;

/// <summary>Where the close of a mounted screen has got to, as <see cref="OahuMount.State"/> reports it.</summary>
/// <remarks>
/// A mount is <see cref="Open"/> until a close is requested, and is never open again after that. The state says
/// whether the close has begun, not whether it succeeded: teardown failures go to the loop's failure sink.
/// </remarks>
public enum OahuMountState
{
    /// <summary>No close has been requested.</summary>
    Open,

    /// <summary>
    /// A close was requested inside a native call and waits for a later dispatcher pass. The host's unregister callback
    /// ran at the request, so the ID no longer resolves if it removed the registry entry; one it left in place before
    /// throwing still resolves, as the callback is not called again. Until that pass runs the close, the screen
    /// otherwise works as before.
    /// If the loop has ended and no pass is left to run it, call <see cref="OahuMount.Dispose"/>
    /// again on the UI thread after native calls return.
    /// </summary>
    Closing,

    /// <summary>
    /// The close has begun on the UI thread and will not run again. It is final. Teardown may still be running when
    /// code it calls reads this state; work that must follow teardown goes in the <c>owned</c> resource given to
    /// <see cref="Hosting.OahuExporter.CreateOwnedScreen{TScreen}"/>.
    /// </summary>
    Closed,
}

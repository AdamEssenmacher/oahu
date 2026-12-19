namespace AdamE.Oahu.Hosting;

/// <summary>What a screen's <see cref="OahuTraceEvent"/> reports.</summary>
/// <remarks>
/// Each call to <see cref="OahuExporter.CreateOwnedScreen{TScreen}"/> that passes its argument checks raises
/// <see cref="ScreenOpening"/>, then exactly one of <see cref="ScreenOpened"/> and <see cref="ScreenOpenFailed"/>. A
/// screen that opened then raises <see cref="ScreenCloseRequested"/> at most once, and <see cref="ScreenClosed"/> at most
/// once, after it. Every way a screen closes, by its owner, its mount or its exporter, is a request first. A close that
/// waits for a later pass raises <see cref="ScreenClosed"/> whenever it runs, after the loop has ended too. One that
/// never runs, because the dispatcher refused it or ran no further pass and the host did not dispose the owner again,
/// raises none. <see cref="OahuScreenState.CloseRequested"/> gives the host's part.
/// </remarks>
public enum OahuTraceKind
{
    /// <summary>The core has begun to create a screen: the provider's hash is read next.</summary>
    ScreenOpening,

    /// <summary>The screen was created and its owner is about to be returned.</summary>
    ScreenOpened,

    /// <summary>
    /// Creating the screen failed and its exception is about to reach the caller, whatever the cause: the exporter was
    /// disposed, already used for a screen or refused by an earlier hash check, the loop had ended, the hash check
    /// refused the provider, the provider threw or returned no handle, or the exporter was disposed while the screen was
    /// being created.
    /// </summary>
    ScreenOpenFailed,

    /// <summary>
    /// The screen's close was requested, by its owner, its mount or its exporter. Inside a native call the close waits for
    /// a later pass of the UI thread: before the handler is called it is queued and a mount's unregister callback has
    /// run, so the mount reads <see cref="OahuMountState.Closing"/>. Outside one nothing has closed while the handler
    /// runs: a mount reads <see cref="OahuMountState.Open"/> and its ID still resolves. The close runs after the handler
    /// returns, or inside it if the handler closes the screen again.
    /// </summary>
    ScreenCloseRequested,

    /// <summary>The close has finished: every step has run and its failures have been reported.</summary>
    ScreenClosed,
}

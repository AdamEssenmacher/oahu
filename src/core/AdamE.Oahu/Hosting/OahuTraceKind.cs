namespace AdamE.Oahu.Hosting;

/// <summary>What a screen's <see cref="OahuTraceEvent"/> reports.</summary>
/// <remarks>
/// Each call to <see cref="OahuExporter.CreateOwnedScreen{TScreen}"/> that passes its argument checks raises
/// <see cref="ScreenOpening"/>, then exactly one of <see cref="ScreenOpened"/> and <see cref="ScreenOpenFailed"/>. A
/// screen that opened then raises <see cref="ScreenCloseRequested"/> at most once, and <see cref="ScreenClosed"/> at most
/// once, after it. Every way a screen closes, by its owner, its mount or its exporter, is a request first. A close that
/// waits for a later pass and never runs, as when the loop ends first, raises no <see cref="ScreenClosed"/>.
/// </remarks>
public enum OahuTraceKind
{
    /// <summary>The core has begun to create a screen: the provider's hash is read next.</summary>
    ScreenOpening,

    /// <summary>The screen was created and its owner is about to be returned.</summary>
    ScreenOpened,

    /// <summary>
    /// Creating the screen failed and its exception is about to reach the caller: the hash check refused it, the provider
    /// threw or returned no handle, or the exporter was disposed while the screen was being created.
    /// </summary>
    ScreenOpenFailed,

    /// <summary>
    /// The screen's close was requested, by its owner, its mount or its exporter. The close runs now, or, inside a native
    /// call, on a later pass of the UI thread.
    /// </summary>
    ScreenCloseRequested,

    /// <summary>The close has finished: every step has run and its failures have been reported.</summary>
    ScreenClosed,
}

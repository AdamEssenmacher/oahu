namespace AdamE.Oahu.Hosting;

/// <summary>Where a screen listed in <see cref="OahuLoop.OpenScreens"/> has got to.</summary>
public enum OahuScreenState
{
    /// <summary>No close has been requested.</summary>
    Open,

    /// <summary>
    /// A close was requested and has not begun. A close requested outside a native call begins after the
    /// <see cref="OahuTraceKind.ScreenCloseRequested"/> handler is called; one requested inside a native call stays here
    /// until a later pass of the UI thread. A screen that stays here has a close that never ran: if the loop has ended,
    /// the host disposes its owner again on the UI thread.
    /// </summary>
    CloseRequested,

    /// <summary>
    /// The close has begun and has not finished. A screen that stays here is held up in a step of its close, such as the
    /// native close callback or the disposal of the host's resource.
    /// </summary>
    Closing,
}

namespace AdamE.Oahu;

/// <summary>Where the close of a mounted screen has got to, as <see cref="OahuMount.State"/> reports it.</summary>
/// <remarks>
/// A mount is <see cref="Open"/> until a close is requested, and is never open again after that. The state says
/// whether the close has run, not whether it succeeded: teardown failures go to the loop's failure sink.
/// </remarks>
public enum OahuMountState
{
    /// <summary>No close has been requested.</summary>
    Open,

    /// <summary>
    /// A close was requested inside a native call and waits for a later dispatcher pass. Until that pass runs it, the
    /// screen works as before. If the loop has ended and no pass is left to run it, call <see cref="OahuMount.Dispose"/>
    /// again on the UI thread after native calls return.
    /// </summary>
    Closing,

    /// <summary>
    /// The close has run, from the moment it began, so code that teardown calls reads this state too. It is final.
    /// </summary>
    Closed,
}

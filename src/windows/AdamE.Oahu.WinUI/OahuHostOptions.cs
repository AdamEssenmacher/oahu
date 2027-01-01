using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>Handlers for the WinUI loop created by <see cref="OahuScreens.Initialize(OahuHostOptions)"/>.</summary>
/// <remarks>
/// By default, failures and faults go to the Windows debugger. The log includes exception types and Oahu's own
/// diagnostics and omits application exception messages, which may contain user data.
/// </remarks>
public sealed class OahuHostOptions
{
    /// <summary>Receives each failure the loop reports on the UI thread. Throwing here faults the loop.</summary>
    /// <remarks>
    /// A WinUI view calls its contract directly. The caller handles exceptions from those calls, including failed
    /// tasks. They do not pass through this handler.
    /// </remarks>
    public Action<OahuFailure>? OnFailure { get; init; }

    /// <summary>Receives a fault on the thread that raised it, immediately before the process ends.</summary>
    /// <remarks>
    /// This can be a worker thread. Do not wait for the UI thread or throw. The loop ends the process itself if
    /// the handler throws.
    /// </remarks>
    public Action<Exception>? OnFault { get; init; }

    /// <summary>Receives screen lifetime events on the UI thread, as described by <see cref="OahuLoop.OnTrace"/>.</summary>
    public Action<OahuTraceEvent>? OnTrace { get; init; }
}

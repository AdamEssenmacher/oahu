using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>Handlers for the loop that <see cref="OahuScreens.Run"/> creates.</summary>
/// <remarks>
/// Terminal.Gui owns the screen, so the defaults never write to a terminal while the app runs. A failure is logged
/// as an error through Terminal.Gui's <c>Logging</c> and written to standard error when that is redirected. A fault
/// is written to standard error as the process ends, after the host has left the alternate screen. Both name
/// exception types and Oahu's own diagnostics and omit application exception messages, which may contain user data.
/// </remarks>
public sealed class OahuHostOptions
{
    /// <summary>Receives each failure the loop reports on the UI thread. Throwing here faults the loop.</summary>
    /// <remarks>
    /// A Terminal.Gui view calls its contract directly. The caller handles exceptions from those calls, including
    /// failed tasks. They do not pass through this handler.
    /// </remarks>
    public Action<OahuFailure>? OnFailure { get; init; }

    /// <summary>Receives a fault on the thread that raised it, immediately before the process ends.</summary>
    /// <remarks>
    /// This can be a worker thread. Do not wait for the UI thread or throw. The process ends when the handler
    /// returns or throws. The host has left the alternate screen and stopped mouse reports by then, so what the
    /// handler writes stays on the terminal. For a fault on a worker the host first stops the UI thread at the
    /// start of its next iteration, and waits up to two seconds for that, so the app draws nothing over it. The UI
    /// thread does not run again. The terminal's input mode is not restored: Terminal.Gui restores it only when the
    /// application is disposed, which a fault does not wait for.
    /// </remarks>
    public Action<Exception>? OnFault { get; init; }

    /// <summary>Receives screen lifetime events on the UI thread, as described by <see cref="OahuLoop.OnTrace"/>.</summary>
    public Action<OahuTraceEvent>? OnTrace { get; init; }
}

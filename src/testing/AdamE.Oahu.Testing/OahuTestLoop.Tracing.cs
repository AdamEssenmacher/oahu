using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Testing;

public sealed partial class OahuTestLoop
{
    // The loop's trace since the last TakeTrace. Locked, as TakeTrace may be called on any thread.
    private readonly List<OahuTraceEvent> _trace = [];

    /// <summary>
    /// The screens of <see cref="Loop"/> whose close has not finished, in the order they opened, as
    /// <see cref="OahuLoop.OpenScreens"/> gives them: the screens of <see cref="Mount{TContract}"/>, and any other screen
    /// the test owns through <see cref="OahuExporter.CreateOwnedScreen{TScreen}"/>. Read it on the test loop's thread.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is read on another thread.</exception>
    public IReadOnlyList<OahuOpenScreen> OpenScreens => Loop.OpenScreens;

    /// <summary>
    /// Returns the screen events the loop has raised since the last call, oldest first, and forgets them.
    /// </summary>
    /// <remarks>
    /// The test loop traces every screen of its loop, as <see cref="OahuLoop.OnTrace"/> describes, so a test can assert
    /// when a screen opened and closed, and in what order. <see cref="OahuTraceEvent.Elapsed"/> is a measured time and
    /// differs from run to run. Any thread, at any time.
    /// </remarks>
    /// <returns>The events, oldest first. Empty if there are none.</returns>
    public IReadOnlyList<OahuTraceEvent> TakeTrace()
    {
        lock (_trace)
        {
            if (_trace.Count == 0)
                return [];

            var taken = _trace.ToArray();
            _trace.Clear();
            return taken;
        }
    }

    private void Record(OahuTraceEvent traced)
    {
        lock (_trace)
            _trace.Add(traced);
    }
}

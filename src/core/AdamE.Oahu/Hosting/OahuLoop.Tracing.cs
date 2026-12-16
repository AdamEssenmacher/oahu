using System.Diagnostics;

namespace AdamE.Oahu.Hosting;

public sealed partial class OahuLoop
{
    // The last screen number issued. The loop's thread only.
    private long _lastScreenId;

    // Each screen from its opening until its close has finished, by its number. Made at the first screen, and holding
    // only names and numbers: nothing of the screen, its exporter or its view model. The loop's thread only.
    private Dictionary<long, OahuOpenScreen>? _openScreens;

    /// <summary>
    /// Receives each point in the life of a screen owned through <see cref="OahuExporter.CreateOwnedScreen{TScreen}"/>, or
    /// <see langword="null"/> for none, the default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is called on the loop's thread, at the moment each <see cref="OahuTraceKind"/> describes, and in the order
    /// that kind gives. A screen created with <see cref="OahuExporter.CreateScreen{TScreen}"/>, whose handle the host
    /// owns, is not traced. When it is <see langword="null"/>, no clock is read and nothing is built for an event.
    /// </para>
    /// <para>
    /// It must not throw: what it throws is a fault, as for the failure sink. It is called after the loop has ended too,
    /// as failures are still reported then. It may open or close a screen: the loop has recorded each event's state
    /// before the call, so a close it requests of the screen being traced is the one request, and is not raised twice.
    /// </para>
    /// </remarks>
    public Action<OahuTraceEvent>? OnTrace { get; init; }

    /// <summary>
    /// The screens owned through <see cref="OahuExporter.CreateOwnedScreen{TScreen}"/> that opened and whose close has not
    /// finished, in the order they opened. Read it on the loop's thread, to find a screen that was never closed.
    /// </summary>
    /// <remarks>
    /// It is a copy, made at the call. A screen is listed from <see cref="OahuTraceKind.ScreenOpened"/> until just
    /// before <see cref="OahuTraceKind.ScreenClosed"/>, with a <see cref="OahuScreenState"/> that shows whether its close
    /// has been requested or has begun. It is kept whether or not <see cref="OnTrace"/> is set: one entry for each open
    /// screen, with no reference to the screen.
    /// </remarks>
    /// <exception cref="InvalidOperationException">It is read on another thread.</exception>
    public IReadOnlyList<OahuOpenScreen> OpenScreens
    {
        get
        {
            if (!_dispatcher.IsOnThread)
                throw new InvalidOperationException("OahuLoop.OpenScreens must be read on the loop's thread.");
            if (_openScreens is not { Count: > 0 } open)
                return [];

            var screens = open.Values.ToArray();
            Array.Sort(screens, static (left, right) => left.ScreenId.CompareTo(right.ScreenId));
            return screens;
        }
    }

    // A clock reading for an event's elapsed time, or 0 when nothing is traced.
    private long Now() => OnTrace is null ? 0 : Stopwatch.GetTimestamp();

    // Issues the screen's number and raises ScreenOpening. Returns the number, and the clock reading at the start.
    internal long ScreenOpening(string contractName, out long openingAt)
    {
        var screenId = ++_lastScreenId;
        openingAt = Now();
        Trace(OahuTraceKind.ScreenOpening, contractName, screenId, null, null);
        return screenId;
    }

    internal void ScreenOpenFailed(string contractName, long screenId, long openingAt) =>
        TraceSince(OahuTraceKind.ScreenOpenFailed, contractName, screenId, null, openingAt, Now());

    // Lists the screen, then raises ScreenOpened. Returns the clock reading when it opened.
    internal long ScreenOpened(string contractName, long screenId, long openingAt)
    {
        (_openScreens ??= []).Add(screenId, new OahuOpenScreen(contractName, screenId, null, OahuScreenState.Open));
        var openedAt = Now();
        TraceSince(OahuTraceKind.ScreenOpened, contractName, screenId, null, openingAt, openedAt);
        return openedAt;
    }

    internal void ScreenMounted(long screenId, long mountId)
    {
        if (_openScreens is { } open && open.TryGetValue(screenId, out var entry))
            open[screenId] = entry with { MountId = mountId };
    }

    // Marks the request, then raises ScreenCloseRequested. Returns the clock reading at the request.
    internal long ScreenCloseRequested(string contractName, long screenId, long? mountId, long openedAt)
    {
        SetState(screenId, OahuScreenState.CloseRequested);
        var requestedAt = Now();
        TraceSince(OahuTraceKind.ScreenCloseRequested, contractName, screenId, mountId, openedAt, requestedAt);
        return requestedAt;
    }

    internal void ScreenClosing(long screenId) => SetState(screenId, OahuScreenState.Closing);

    // Takes the screen off the list, then raises ScreenClosed.
    internal void ScreenClosed(string contractName, long screenId, long? mountId, long requestedAt)
    {
        _openScreens?.Remove(screenId);
        TraceSince(OahuTraceKind.ScreenClosed, contractName, screenId, mountId, requestedAt, Now());
    }

    private void SetState(long screenId, OahuScreenState state)
    {
        if (_openScreens is { } open && open.TryGetValue(screenId, out var entry))
            open[screenId] = entry with { State = state };
    }

    // Raises an event whose elapsed time runs from one clock reading to another.
    private void TraceSince(OahuTraceKind kind, string contractName, long screenId, long? mountId, long since, long now)
    {
        if (OnTrace is not { } onTrace)
            return;

        Trace(onTrace, new OahuTraceEvent(kind, contractName, screenId, mountId, Stopwatch.GetElapsedTime(since, now)));
    }

    private void Trace(OahuTraceKind kind, string contractName, long screenId, long? mountId, TimeSpan? elapsed)
    {
        if (OnTrace is { } onTrace)
            Trace(onTrace, new OahuTraceEvent(kind, contractName, screenId, mountId, elapsed));
    }

    private void Trace(Action<OahuTraceEvent> onTrace, OahuTraceEvent traced)
    {
        Debug.Assert(_dispatcher.IsOnThread, "A screen is traced on the loop's thread.");
        try
        {
            onTrace(traced);
        }
        catch (Exception fault)
        {
            RaiseFault(fault);
        }
    }
}

using System.Diagnostics;

namespace AdamE.Oahu.Hosting;

public sealed partial class OahuLoop
{
    // The last screen number issued. The loop's thread only.
    private long _lastScreenId;

    // Each screen from its opened event until its close has finished, in the order of those events. Made at the first
    // screen, and holding only names and numbers: nothing of the screen, its exporter or its view model. The loop's
    // thread only.
    private List<OahuOpenScreen>? _openScreens;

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
    /// as failures are still reported then. It may open or close a screen: the loop has recorded each event's state,
    /// and queued a deferred close, before the call, so a close it requests of the screen being traced is the one
    /// request, and is not raised twice.
    /// </para>
    /// </remarks>
    public Action<OahuTraceEvent>? OnTrace { get; init; }

    /// <summary>
    /// The screens owned through <see cref="OahuExporter.CreateOwnedScreen{TScreen}"/> that opened and whose close has not
    /// finished, in the order of their <see cref="OahuTraceKind.ScreenOpened"/> events, so a screen opened while another
    /// was opening comes first. Read it on the loop's thread, to find a screen that was never closed.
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
            return _openScreens is { Count: > 0 } open ? open.ToArray() : [];
        }
    }

    // A clock reading for an event's elapsed time, or 0 when nothing is traced.
    internal long Now() => OnTrace is null ? 0 : Stopwatch.GetTimestamp();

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

    // Lists the screen, then raises ScreenOpened. The caller has stored openedAt, a reading of Now, first: the handler
    // can close the screen, and that close's elapsed time runs from it.
    internal void ScreenOpened(string contractName, long screenId, long openingAt, long openedAt)
    {
        (_openScreens ??= []).Add(new OahuOpenScreen(contractName, screenId, null, OahuScreenState.Open));
        TraceSince(OahuTraceKind.ScreenOpened, contractName, screenId, null, openingAt, openedAt);
    }

    internal void ScreenMounted(long screenId, long mountId)
    {
        if (IndexOf(screenId) is var index and >= 0)
            _openScreens![index] = _openScreens[index] with { MountId = mountId };
    }

    internal void ScreenCloseRecorded(long screenId) => SetState(screenId, OahuScreenState.CloseRequested);

    // Raises ScreenCloseRequested. The caller has recorded the request and stored requestedAt, a reading of Now, first:
    // the handler can finish the close, and ScreenClosed's elapsed time runs from it.
    internal void ScreenCloseRequested(string contractName, long screenId, long? mountId, long openedAt, long requestedAt) =>
        TraceSince(OahuTraceKind.ScreenCloseRequested, contractName, screenId, mountId, openedAt, requestedAt);

    internal void ScreenClosing(long screenId) => SetState(screenId, OahuScreenState.Closing);

    // Takes the screen off the list, then raises ScreenClosed.
    internal void ScreenClosed(string contractName, long screenId, long? mountId, long requestedAt)
    {
        if (IndexOf(screenId) is var index and >= 0)
            _openScreens!.RemoveAt(index);
        TraceSince(OahuTraceKind.ScreenClosed, contractName, screenId, mountId, requestedAt, Now());
    }

    private void SetState(long screenId, OahuScreenState state)
    {
        if (IndexOf(screenId) is var index and >= 0)
            _openScreens![index] = _openScreens[index] with { State = state };
    }

    // The screen's place in the list, or -1. The list holds only the screens still open, so a search is short.
    private int IndexOf(long screenId)
    {
        if (_openScreens is not { } open)
            return -1;
        for (var index = 0; index < open.Count; index++)
        {
            if (open[index].ScreenId == screenId)
                return index;
        }
        return -1;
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

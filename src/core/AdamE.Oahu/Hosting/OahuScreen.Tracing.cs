namespace AdamE.Oahu.Hosting;

public sealed partial class OahuScreen<TScreen>
{
    // The screen's number from the loop, once it has opened; 0 for a screen whose opening failed, which is not traced.
    private long _screenId;
    private string? _contractName;
    private long? _mountId;

    // Clock readings, taken only when the loop traces, and stored before the event they start is raised.
    private long _openedAt;
    private long _requestedAt;

    // The close request has been traced. Set before the event, so that a request the handler makes is not traced again.
    private bool _requestTraced;

    // The opening succeeded: the screen is listed and traced from here on.
    internal void Opened(string contractName, long screenId, long openingAt)
    {
        _contractName = contractName;
        _screenId = screenId;
        _openedAt = _loop.Now();
        _loop.ScreenOpened(contractName, screenId, openingAt, _openedAt);
    }

    private static void Mounted(OahuScreen<TScreen> screen, long mountId)
    {
        if (screen._screenId == 0)
            return;
        screen._mountId = mountId;
        screen._loop.ScreenMounted(screen._screenId, mountId);
    }

    // Lists the request and reads its time, before any code of the host's runs for it. TraceCloseRequested follows.
    private void RecordCloseRequested()
    {
        if (_screenId == 0 || _requestTraced)
            return;
        _requestedAt = _loop.Now();
        _loop.ScreenCloseRecorded(_screenId);
    }

    private void TraceCloseRequested()
    {
        if (_screenId == 0 || _requestTraced)
            return;
        _requestTraced = true;
        _loop.ScreenCloseRequested(_contractName!, _screenId, _mountId, _openedAt, _requestedAt);
    }

    // The close has begun. Every close was requested first, and traced then.
    private void TraceClosing()
    {
        if (_screenId != 0)
            _loop.ScreenClosing(_screenId);
    }

    private void TraceClosed()
    {
        if (_screenId != 0)
            _loop.ScreenClosed(_contractName!, _screenId, _mountId, _requestedAt);
    }
}

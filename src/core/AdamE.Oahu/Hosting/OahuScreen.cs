namespace AdamE.Oahu.Hosting;

/// <summary>Owns a native screen, its exporter and the optional resource supplied by the host.</summary>
/// <typeparam name="TScreen">The native screen handle.</typeparam>
public sealed class OahuScreen<TScreen> : IDisposable where TScreen : class
{
    private readonly OahuLoop _loop;
    private OahuExporter? _exporter;
    private TScreen? _handle;
    private Action<TScreen>? _closeScreen;
    private IDisposable? _owned;
    private bool _closeRequested;

    internal OahuScreen(OahuLoop loop, OahuExporter exporter, TScreen handle, Action<TScreen> closeScreen, IDisposable? owned)
    {
        _loop = loop;
        _exporter = exporter;
        _handle = handle;
        _closeScreen = closeScreen;
        _owned = owned;
    }

    /// <summary>The native screen handle. Read it on the UI thread.</summary>
    /// <exception cref="ObjectDisposedException">Teardown has begun.</exception>
    public TScreen Handle => _handle ?? throw new ObjectDisposedException(nameof(OahuScreen<TScreen>));

    /// <summary>Closes the native screen, disposes its exporter, then disposes the host-owned resource, once.</summary>
    /// <remarks>
    /// When teardown begins, the exporter stops sending messages to this screen. It unsubscribes streams
    /// and cancels the token after the native close callback returns.
    /// Call on the UI thread. Inside a native call the request waits for a later UI pass. A close already posted
    /// can finish after the loop ends. If shutdown leaves no dispatcher pass to run it, the host must call Dispose
    /// again on the UI thread after the loop ends and native calls return. Cleanup failures are reported together to the
    /// loop's failure sink after all steps have been attempted. A broken seam rule follows the loop's fault path.
    /// </remarks>
    public void Dispose()
    {
        try
        {
            _loop.CheckExporterCall("A screen must be closed on its exporter's UI thread.");
        }
        catch (OahuFaultException)
        {
            return;
        }

        if (_handle is null)
            return;

        if (_loop.InNativeCall)
        {
            if (!_closeRequested)
            {
                _closeRequested = true;
                _loop.DeferScreenClose(Close);
            }
            return;
        }

        if (!_closeRequested || !_loop.TakesWork)
            Close();
    }

    private void Close()
    {
        if (_handle is not { } handle)
            return;

        var closeScreen = _closeScreen!;
        var exporter = _exporter!;
        var owned = _owned;
        _handle = null;
        _closeScreen = null;
        _exporter = null;
        _owned = null;

        List<Exception>? failures = null;
        void Collect(Exception failure)
        {
            if (!_loop.HasReported(failure))
                (failures ??= []).Add(failure);
        }

        exporter.BeginScreenClose();
        _loop.EnterNativeCall();
        try
        {
            closeScreen(handle);
        }
        catch (Exception failure)
        {
            Collect(failure);
        }
        finally
        {
            _loop.ExitNativeCall(drain: false);
        }

        try
        {
            exporter.DisposeCore(Collect);
        }
        catch (Exception failure)
        {
            Collect(failure);
        }

        try
        {
            owned?.Dispose();
        }
        catch (Exception failure)
        {
            Collect(failure);
        }

        if (failures is not null)
            _loop.ReportFailure(new AggregateException("Closing the hosted screen failed.", failures));
    }
}

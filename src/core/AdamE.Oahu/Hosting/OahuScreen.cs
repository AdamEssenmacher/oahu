namespace AdamE.Oahu.Hosting;

/// <summary>Owns a native screen, its exporter and the optional resource supplied by the host.</summary>
/// <typeparam name="TScreen">The native screen handle.</typeparam>
public sealed partial class OahuScreen<TScreen> : IOahuMountedScreen where TScreen : class
{
    private readonly OahuLoop _loop;
    private OahuExporter? _exporter;
    private TScreen? _handle;
    private Action<TScreen>? _closeScreen;
    private Action? _releasePresentation;
    // A mount's removal runs when a deferred close is requested, a container's release when the close runs.
    private bool _releaseAtRequest;
    // What a removal at the request threw. The close reports it first, unless the loop reported it as a fault.
    private Exception? _requestFailure;
    private IDisposable? _owned;
    private bool _closeRequested;
    private bool _presentationRequested;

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

    /// <summary>Asks the platform to put this screen in a view controller, once, on the UI thread.</summary>
    /// <typeparam name="TController">The platform's controller type.</typeparam>
    /// <param name="createController">Builds a controller for the checked native screen handle.</param>
    /// <param name="releaseUnreturnedController">
    /// Releases a completed controller on the UI thread if this method fails before returning it.
    /// Supply a no-op if the controller needs no separate cleanup.
    /// </param>
    /// <returns>The controller the host presents.</returns>
    /// <remarks>
    /// Keep this owner until the controller is dismissed and dispose it to close the screen. If the adapter
    /// throws, it must first release anything it built; the owner requests close and the creation error reaches
    /// the caller. If the adapter returns null, the owner requests close and the caller receives
    /// <see cref="InvalidOperationException"/>. If the adapter returns a controller but the screen closes
    /// or the loop ends before handoff, teardown calls <paramref name="releaseUnreturnedController"/> once,
    /// before closing the native handle. On successful return the host owns the controller.
    /// A deferred close follows the same shutdown rules as <see cref="Dispose"/>. A screen is presented once,
    /// as a container or a mount: after either has started, both calls throw.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Either callback is null.</exception>
    /// <exception cref="ObjectDisposedException">The screen is closing or closed, even if the loop has also ended.</exception>
    /// <exception cref="InvalidOperationException">
    /// The loop has ended and the screen is not closing, a container or mount has already started, or the adapter
    /// returned null.
    /// </exception>
    /// <exception cref="OahuFaultException">The call broke the exporter's thread or reentrancy rules.</exception>
    public TController CreateContainer<TController>(Func<TScreen, TController> createController,
        Action<TController> releaseUnreturnedController) where TController : class
    {
        _loop.CheckExporterCall("A container must be created on its screen's UI thread.");
        ArgumentNullException.ThrowIfNull(createController);
        ArgumentNullException.ThrowIfNull(releaseUnreturnedController);
        return Present(createController, releaseUnreturnedController, releaseOnClose: false,
            static controller => controller is not null, "The platform returned a null container.", accepted: null);
    }

    /// <summary>Registers the checked native screen on the UI thread and returns its mount.</summary>
    /// <param name="register">
    /// Registers the handle and returns its ID: positive, and never issued before within the process. Roll back
    /// partial registration if this throws.
    /// </param>
    /// <param name="unregister">
    /// Removes the returned ID from the registry on the UI thread before the native screen closes. It can run inside
    /// the native call that requests the close. It is called once: remove the entry even if this then throws, or the ID
    /// keeps resolving.
    /// </param>
    /// <returns>The mount, whose <see cref="OahuMount.Id"/> the app's native view hierarchy uses to find this screen.</returns>
    /// <remarks>
    /// Call once on an owned screen, as an alternative to creating a container. Keep the mount, or this owner, until
    /// unmount and dispose it then: disposing either, or the exporter, requests the same close. After registration
    /// returns a valid ID, teardown attempts removal once, even if close or shutdown prevents handoff to the caller.
    /// A registration error requests close and reaches the caller. An ID that is not positive is refused the same
    /// way, and is not removed. Removal errors join the other teardown failures. Once registration has returned,
    /// <paramref name="unregister"/> is called when close is requested: inside a native call it runs at once, on the UI
    /// thread inside the request, and the rest of teardown waits for a later UI pass. A close requested during
    /// registration calls it when the close runs. The ID stops resolving once it has removed the registry entry. If it
    /// throws, the error does not reach the caller: it is reported first with the other teardown failures when the
    /// close runs, unless the loop has already reported it as a fault, which reaches the fault sink only, and
    /// <paramref name="unregister"/> is not called again, so an entry it left in place still resolves. Deferred close
    /// follows the rules of <see cref="Dispose"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Either callback is null.</exception>
    /// <exception cref="ObjectDisposedException">The screen is closing or closed, even if the loop has also ended.</exception>
    /// <exception cref="InvalidOperationException">
    /// The loop has ended and the screen is not closing, a container or mount has already started, or the registry
    /// returned an ID that is not positive.
    /// </exception>
    /// <exception cref="OahuFaultException">The call broke the exporter's thread or reentrancy rules.</exception>
    public OahuMount RegisterMount(Func<TScreen, long> register, Action<long> unregister)
    {
        _loop.CheckExporterCall("A mount must be registered on its screen's UI thread.");
        ArgumentNullException.ThrowIfNull(register);
        ArgumentNullException.ThrowIfNull(unregister);
        var id = Present(register, unregister, releaseOnClose: true, static id => id > 0,
            "The native registry returned a mount ID that is not positive.", Mounted);
        return new OahuMount(id, this);
    }

    private TResult Present<TResult>(Func<TScreen, TResult> create, Action<TResult> release, bool releaseOnClose,
        Func<TResult, bool> accept, string refusedMessage, Action<OahuScreen<TScreen>, TResult>? accepted)
    {
        var handle = CheckPresentationLifetime();
        if (_presentationRequested)
            throw new InvalidOperationException("Presentation has already started for this screen.");

        _presentationRequested = true;
        try
        {
            TResult result;
            var outermost = _loop.EnterNativeCall();
            try
            {
                result = create(handle);
                // A refused result is not released: the platform did not hand over a valid one.
                if (!accept(result))
                    throw new InvalidOperationException(refusedMessage);
                _releasePresentation = () => release(result);
                _releaseAtRequest = releaseOnClose;
                accepted?.Invoke(this, result);
            }
            finally
            {
                _loop.ExitNativeCall(outermost);
            }

            // Both the adapter and the outermost delivery can request close.
            CheckPresentationLifetime();
            if (!releaseOnClose)
                _releasePresentation = null;
            return result;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private TScreen CheckPresentationLifetime()
    {
        ObjectDisposedException.ThrowIf(_closeRequested || _handle is null, this);
        if (!_loop.TakesWork)
            throw new InvalidOperationException("A screen cannot be presented after its loop has ended.");
        return _handle;
    }

    OahuMountState IOahuMountedScreen.MountState => _handle is null
        ? OahuMountState.Closed
        : _closeRequested ? OahuMountState.Closing : OahuMountState.Open;

    /// <summary>Closes the native screen, disposes its exporter, then disposes the host-owned resource, once.</summary>
    /// <remarks>
    /// When teardown begins, the exporter stops sending messages to this screen. It unsubscribes streams
    /// and cancels the token after the native close callback returns.
    /// Call on the UI thread. Inside a native call the request waits for a later UI pass, except that, once
    /// registration has returned, a mount's unregister callback runs at once, as <see cref="RegisterMount"/> describes.
    /// A close already posted can finish after the loop ends. If shutdown leaves no dispatcher pass to run it, the host
    /// must call Dispose again on the UI thread after the loop ends and native calls return. Cleanup failures are
    /// reported together to the loop's failure sink after all steps have been attempted. A broken seam rule follows the
    /// loop's fault path.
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

        RequestClose();
    }

    // Both public disposal paths validate the exporter call before reaching this point.
    internal void RequestClose()
    {
        if (_handle is null)
            return;

        if (_loop.InNativeCall)
        {
            if (!_closeRequested)
            {
                // The request is recorded and its close queued before any code of the host's runs, and a mount is
                // removed before the request is traced, so the handler finds its ID no longer resolving.
                _closeRequested = true;
                RecordCloseRequested();
                _loop.DeferScreenClose(Close);
                ReleaseAtRequest();
                TraceCloseRequested();
            }
            return;
        }

        if (!_closeRequested || !_loop.TakesWork)
        {
            RecordCloseRequested();
            TraceCloseRequested();
            Close();
        }
    }

    // A mount's unregister callback runs when its close is requested, so that once it has removed the registry entry no
    // native view newly finds a screen that is closing. It runs once: if it throws, its failure waits for the close's
    // report, unless the loop reported it as a fault, and the callback is not called again, so an entry it left in
    // place still resolves. This runs inside the native call that requested the close and counts as part of it: a close
    // the removal requests waits, as any requested in that call does, and so does work the dispatcher reaches. The
    // close is marked requested and the removal taken first, so a removal that disposes the mount, requests the close
    // again or reads the state finds Closing and starts nothing. Registration still in progress has no removal yet: the
    // close calls it once the registry has issued the ID.
    private void ReleaseAtRequest()
    {
        if (!_releaseAtRequest || _releasePresentation is not { } release)
            return;

        _releasePresentation = null;
        try
        {
            release();
        }
        catch (Exception failure)
        {
            // Not the caller's: it joins the teardown failures when the close runs, in teardown order.
            _requestFailure = failure;
        }
    }

    private void Close()
    {
        if (_handle is not { } handle)
            return;

        var releasePresentation = _releasePresentation;
        var closeScreen = _closeScreen!;
        var exporter = _exporter!;
        var owned = _owned;
        var requestFailure = _requestFailure;
        TraceClosing();
        _handle = null;
        _releasePresentation = null;
        _requestFailure = null;
        _closeScreen = null;
        _exporter = null;
        _owned = null;

        List<Exception>? failures = null;
        void Collect(Exception failure)
        {
            if (!_loop.HasReported(failure))
                (failures ??= []).Add(failure);
        }

        if (requestFailure is not null)
            Collect(requestFailure);

        exporter.BeginScreenClose();
        _loop.EnterNativeCall();
        try
        {
            try
            {
                releasePresentation?.Invoke();
            }
            catch (Exception failure)
            {
                Collect(failure);
            }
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
            _loop.ReportFailure(
                new AggregateException("Closing the hosted screen failed.", failures), exporter.ContractName, null);
        TraceClosed();
    }
}

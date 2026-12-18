using AdamE.Oahu;

namespace ReferenceApp;

public enum LoadPhase { Idle, Loading, CleaningUp, Cancelled, Loaded }

[OahuContract]
public interface ILoadsViewModel
{
    IOahuState<LoadPhase> Details { get; }
    IOahuState<LoadPhase> Preview { get; }
    Task LoadDetails(CancellationToken cancellation);
    Task LoadPreview(CancellationToken cancellation);
    void FinishDetails();
    void FinishPreview();
}

public sealed class Loads : ILoadsViewModel
{
    private readonly StateSource<LoadPhase> _details = new(LoadPhase.Idle);
    private readonly StateSource<LoadPhase> _preview = new(LoadPhase.Idle);
    private TaskCompletionSource? _detailsReply;
    private TaskCompletionSource? _previewReply;

    public IOahuState<LoadPhase> Details => _details;
    public IOahuState<LoadPhase> Preview => _preview;

    public void FinishDetails() => _detailsReply?.TrySetResult();
    public void FinishPreview() => _previewReply?.TrySetResult();

    public async Task LoadDetails(CancellationToken cancellation)
    {
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _detailsReply = reply;
        _details.Set(LoadPhase.Loading);
        try
        {
            await reply.Task.WaitAsync(cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (_detailsReply == reply) _details.Set(LoadPhase.Loaded);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (_detailsReply == reply) _details.Set(LoadPhase.Cancelled);
            throw;
        }
        finally
        {
            // Leaving the entire screen releases any pending preview cleanup too.
            reply.TrySetResult();
            if (_detailsReply == reply) _detailsReply = null;
        }
    }

    public async Task LoadPreview(CancellationToken cancellation)
    {
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = _detailsReply?.Task ?? Task.CompletedTask;
        _previewReply = reply;
        _preview.Set(LoadPhase.Loading);
        try
        {
            await reply.Task.WaitAsync(cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (_previewReply == reply) _preview.Set(LoadPhase.Loaded);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (_previewReply != reply) throw;
            _preview.Set(LoadPhase.CleaningUp);
            // A controlled pause makes the wait for async cleanup visible without a timer.
            await cleanup;
            if (_previewReply == reply) _preview.Set(LoadPhase.Cancelled);
            throw;
        }
        finally
        {
            if (_previewReply == reply) _previewReply = null;
        }
    }
}

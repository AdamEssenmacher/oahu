using AdamE.Oahu;

namespace ReferenceApp;

public enum ReplyMode { Normal, Offline, Held }
public enum RefreshOutcome { Succeeded, Failed, Cancelled }

[OahuContract]
public interface IInboxViewModel
{
    IOahuState<string?> Suggestion { get; }
    IOahuState<string?> Problem { get; }
    IOahuState<bool> Busy { get; }
    IOahuState<bool> Holding { get; }
    IOahuEvents<RefreshOutcome> Finished { get; }

    Task Refresh(ReplyMode mode, CancellationToken cancellation);
    void ReleaseReply();
    void Cancel();
    void Accept();
}

public sealed class Inbox(Action<string> addTask) : IInboxViewModel
{
    private readonly SuggestionService _service = new();
    private readonly StateSource<string?> _suggestion = new(null);
    private readonly StateSource<string?> _problem = new(null);
    private readonly StateSource<bool> _busy = new(false);
    private readonly StateSource<bool> _holding = new(false);
    private readonly EventSource<RefreshOutcome> _finished = new();
    private CancellationTokenSource? _latest;
    private CancellationTokenSource? _held;

    public IOahuState<string?> Suggestion => _suggestion;
    public IOahuState<string?> Problem => _problem;
    public IOahuState<bool> Busy => _busy;
    public IOahuState<bool> Holding => _holding;
    public IOahuEvents<RefreshOutcome> Finished => _finished;

    public async Task Refresh(ReplyMode mode, CancellationToken cancellation)
    {
        if (mode == ReplyMode.Held && _held != null)
            return;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        // Keep a deliberately held reply alive to demonstrate a late completion.
        var previous = _latest;
        _latest = request;
        if (previous != _held)
            previous?.Cancel();
        if (mode == ReplyMode.Held)
        {
            _held = request;
            _holding.Set(true);
        }
        _problem.Set(null);
        _busy.Set(true);

        try
        {
            var title = await _service.Fetch(mode, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (_latest != request)
                return;

            _suggestion.Set(title);
            _finished.Publish(RefreshOutcome.Succeeded);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (_latest == request)
                _finished.Publish(RefreshOutcome.Cancelled);
        }
        catch (IOException error)
        {
            if (_latest != request)
                return;

            _problem.Set(error.Message);
            _finished.Publish(RefreshOutcome.Failed);
        }
        finally
        {
            if (_held == request)
            {
                _held = null;
                _holding.Set(false);
            }
            if (_latest == request)
            {
                _latest = null;
                _busy.Set(false);
            }
        }
    }

    public void Cancel()
    {
        _held?.Cancel();
        if (_latest != _held)
            _latest?.Cancel();
    }

    public void ReleaseReply() => _service.Release();

    public void Accept()
    {
        if (!_busy.Current && _suggestion.Current is { } title)
        {
            addTask(title);
            _suggestion.Set(null);
        }
    }
}

// The sample controls the response order without a server or timing a second tap.
internal sealed class SuggestionService
{
    private int _number;
    private TaskCompletionSource? _gate;

    public async Task<string> Fetch(ReplyMode mode, CancellationToken cancellation)
    {
        int number = ++_number;
        if (mode == ReplyMode.Held)
        {
            _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try { await _gate.Task.WaitAsync(cancellation); }
            finally { _gate = null; }
        }
        else
        {
            await Task.Delay(500, cancellation);
            if (mode == ReplyMode.Offline)
                throw new IOException("Inbox is offline.");
        }

        return $"Review delivery {number}";
    }

    public void Release() => _gate?.TrySetResult();
}

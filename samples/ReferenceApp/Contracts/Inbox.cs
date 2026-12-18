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

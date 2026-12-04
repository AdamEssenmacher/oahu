using System.Threading;
using System.Threading.Tasks;
using AdamE.Oahu;

namespace Vectors.Download;

// The download screen of the contracts page, with its three methods.
[OahuContract]
public interface IDownloadViewModel
{
    IOahuState<string> FileName { get; }
    IOahuState<DownloadStatus> Status { get; }
    IOahuEvents<string> Messages { get; }

    void Cancel();
    void SaveTo(Destination destination);
    Task Retry(CancellationToken cancellation);
}

public enum DownloadStatus
{
    Waiting,
    Running,
    Done,
    Failed,
}

public sealed record Destination(string Folder, bool Overwrite);

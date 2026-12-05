using System.Threading;
using System.Threading.Tasks;
using AdamE.Oahu;

namespace App.Screens;

// One contract with each thing the generator writes code for: a state, an editable, events, a keyed list, a method
// that returns nothing, a method that returns a Task and takes a value and the screen's token, a record, a union, an
// enum, a list, and a nullable value of a struct and of a class.
[OahuContract]
public interface IDownloadViewModel
{
    IOahuState<DownloadStatus> Status { get; }
    IOahuEditable<string> FileName { get; }
    IOahuEvents<string> Messages { get; }
    IOahuKeyedList<PartRow> Parts { get; }

    void Cancel();
    Task SaveTo(Destination destination, CancellationToken cancellation);
}

public abstract record DownloadStatus
{
    public sealed record Waiting : DownloadStatus;
    public sealed record Running(double Fraction) : DownloadStatus;
    public sealed record Failed(string Reason) : DownloadStatus;
}

public sealed record PartRow(string Key, string Name, Priority Priority, OahuList<string> Tags) : IOahuKeyed;

public enum Priority
{
    Low,
    Normal,
    High,
}

public sealed record Destination(string Folder, bool Overwrite, Priority? Priority, string? Note);

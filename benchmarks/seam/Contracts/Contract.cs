using AdamE.Oahu;

namespace SeamBench;

/// <summary>
/// The benchmark's one screen. Each method changes one stream, so that the screen can time one call and the delivery
/// of what it changed, which has reached the screen when the call returns.
/// </summary>
[OahuContract]
public interface ISeamBenchViewModel
{
    /// <summary>A small state of one number.</summary>
    IOahuState<int> Count { get; }

    /// <summary>A small state of a record with a string, as most of a screen's states are.</summary>
    IOahuState<StatusLine> Status { get; }

    /// <summary>A list of 1,000 rows.</summary>
    IOahuKeyedList<TaskRow> Rows { get; }

    /// <summary>A text of 1,048,576 characters.</summary>
    IOahuState<string> Document { get; }

    /// <summary>1,048,576 bytes that are not text, as an image or a file is.</summary>
    IOahuState<OahuBytes> Blob { get; }

    /// <summary>Changes nothing: the cost of the call alone.</summary>
    void Noop();

    /// <summary>Adds one to <see cref="Count"/>.</summary>
    void Increment();

    /// <summary>Sets <see cref="Status"/> to the other of two values.</summary>
    void NextStatus();

    /// <summary>
    /// Replaces <see cref="Rows"/> with the other of two sets of 1,000 rows, as a clear and an insert of each row,
    /// which is the batch a list replays when a screen subscribes.
    /// </summary>
    void NextRows();

    /// <summary>Sets <see cref="Document"/> to the other of two texts.</summary>
    void NextDocument();

    /// <summary>Sets <see cref="Blob"/> to the other of two values.</summary>
    void NextBlob();
}

/// <summary>What a screen shows of a download.</summary>
public sealed record StatusLine(string Title, int Count, bool Busy, double Progress);

/// <summary>A row of the list.</summary>
public sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed;

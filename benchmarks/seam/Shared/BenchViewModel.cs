using AdamE.Oahu;

namespace SeamBench;

/// <summary>The view model behind the screen: each method publishes the next value of one stream.</summary>
internal sealed class BenchViewModel : ISeamBenchViewModel
{
    private readonly StateSource<int> _count = new(0);
    private readonly StateSource<StatusLine> _status = new(BenchData.Statuses[0]);
    private readonly KeyedListSource<TaskRow> _rows = new();
    private readonly StateSource<string> _document = new("");
    private readonly StateSource<OahuBytes> _blob = new(OahuBytes.Empty);
    private BenchCursor _cursor;

    public IOahuState<int> Count => _count;

    public IOahuState<StatusLine> Status => _status;

    public IOahuKeyedList<TaskRow> Rows => _rows;

    public IOahuState<string> Document => _document;

    public IOahuState<OahuBytes> Blob => _blob;

    public void Noop()
    {
    }

    public void Increment() => _count.Set(_cursor.NextCount());

    public void NextStatus() => _status.Set(BenchData.Statuses[_cursor.NextStatus()]);

    public void NextRows() => _rows.Apply(BenchData.Replays[_cursor.NextRows()]);

    public void NextDocument() => _document.Set(BenchData.Documents[_cursor.NextDocument()]);

    public void NextBlob() => _blob.Set(BenchData.Blobs[_cursor.NextBlob()]);
}

/// <summary>
/// Which value each stream publishes next. Both transports step one of these the same way, so after the same calls
/// their native models hold the same values, which the run checks.
/// </summary>
internal struct BenchCursor
{
    private int _count, _status, _rows, _document, _blob;

    public int NextCount() => ++_count;

    public int NextStatus() => _status ^= 1;

    // The list, the document and the blob start empty, so the first call publishes the first value.
    public int NextRows() => _rows++ & 1;

    public int NextDocument() => _document++ & 1;

    public int NextBlob() => _blob++ & 1;
}

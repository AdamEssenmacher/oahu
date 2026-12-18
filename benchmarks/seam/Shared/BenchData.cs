using AdamE.Oahu;

namespace SeamBench;

/// <summary>
/// The values both transports carry, built once before anything is timed, so that a timed call allocates no value in
/// C# on either path: each call publishes the other of two values built here.
/// </summary>
internal static class BenchData
{
    /// <summary>The rows in the list.</summary>
    public const int RowCount = 1000;

    /// <summary>The characters in the document, all ASCII, so 1 MiB as UTF-8.</summary>
    public const int DocumentLength = 1 << 20;

    /// <summary>The bytes in the blob, as many as the document's.</summary>
    public const int BlobLength = 1 << 20;

    public static readonly StatusLine[] Statuses =
    [
        new("Downloading quarterly-report.pdf", 3, true, 0.25),
        new("Downloaded quarterly-report.pdf", 4, false, 1.0),
    ];

    public static readonly TaskRow[][] RowSets = [Rows('a'), Rows('b')];

    /// <summary>For each set of rows, the batch that replaces the list with it: a clear, then an insert of each row.</summary>
    public static readonly ListOp<TaskRow>[][] Replays = [Replay(RowSets[0]), Replay(RowSets[1])];

    public static readonly string[] Documents = [Document('a'), Document('b')];

    /// <summary>The two blobs as arrays, which is what the peered side has to give a binding.</summary>
    public static readonly byte[][] BlobArrays = [BlobArray(0), BlobArray(1)];

    /// <summary>The same two blobs as contract values, each a copy made here.</summary>
    public static readonly OahuBytes[] Blobs = [OahuBytes.Create(BlobArrays[0]), OahuBytes.Create(BlobArrays[1])];

    private static TaskRow[] Rows(char set)
    {
        var rows = new TaskRow[RowCount];
        for (var index = 0; index < rows.Length; index++)
            rows[index] = new TaskRow($"{set}-{index:D4}", $"Call the supplier about order {set}{index:D4}", index % 3 == 0);
        return rows;
    }

    private static ListOp<TaskRow>[] Replay(TaskRow[] rows)
    {
        var batch = new ListOp<TaskRow>[rows.Length + 1];
        batch[0] = new ListOp<TaskRow>.Clear();
        for (var index = 0; index < rows.Length; index++)
            batch[index + 1] = new ListOp<TaskRow>.Insert(index, rows[index]);
        return batch;
    }

    // Every byte value, in an order that is not text, and the two blobs differ in every byte.
    private static byte[] BlobArray(int set)
    {
        var bytes = new byte[BlobLength];
        for (var index = 0; index < bytes.Length; index++)
            bytes[index] = (byte)(index * 31 + 7 + set);
        return bytes;
    }

    // The two documents differ in their first character, and in every line's.
    private static string Document(char set) => string.Create(DocumentLength, set, static (text, set) =>
    {
        ReadOnlySpan<char> line = "The quick brown fox jumps over the lazy dog, again and again.\n";
        for (var index = 0; index < text.Length; index++)
            text[index] = index % line.Length == 0 ? set : line[index % line.Length];
    });
}

namespace AdamE.Oahu.Testing;

/// <summary>
/// The exception an <see cref="OahuKeyedListCheck{T}"/> throws when the keyed list it checks breaks a rule of a
/// batch, or when its <see cref="IOahuKeyedList{T}.Items"/> differs from the rows its batches give.
/// </summary>
/// <remarks>
/// The message names the batch, the operation's position in it and the operation, the row count of the check's copy
/// before that operation, and the rule that was broken. An operation is named by its case, its indexes and its row's
/// key, never by the row's own <see cref="object.ToString"/>. The message reads neither the thread's culture nor its
/// UI culture.
/// </remarks>
public sealed class OahuKeyedListCheckException : Exception
{
    internal OahuKeyedListCheckException(string message, int? batchNumber, int? position, int rowCount, Exception? inner = null)
        : base(message, inner)
    {
        BatchNumber = batchNumber;
        Position = position;
        RowCount = rowCount;
    }

    /// <summary>
    /// The number of the batch that broke the rule, counting the replay as 1, or <see langword="null"/> when the
    /// failure is not about one batch: the list delivered no replay during its subscribe, completed, failed, or has
    /// <see cref="IOahuKeyedList{T}.Items"/> that differ from the copy.
    /// </summary>
    public int? BatchNumber { get; }

    /// <summary>
    /// The position in the batch, from 0, of the operation that broke the rule, or <see langword="null"/> when the
    /// rule is about the batch as a whole, such as an empty batch, or about no batch.
    /// </summary>
    public int? Position { get; }

    /// <summary>
    /// The row count of the check's copy just before the operation at <see cref="Position"/>: after the operations
    /// before it in the same batch. For a failure about a whole batch, or about no batch, the copy's row count then.
    /// </summary>
    public int RowCount { get; }
}

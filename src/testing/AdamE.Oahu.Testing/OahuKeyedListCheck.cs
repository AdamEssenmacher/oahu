using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;

namespace AdamE.Oahu.Testing;

/// <summary>
/// A conformance check for an <see cref="IOahuKeyedList{T}"/>, such as one an adapter implements: it subscribes to
/// the list, applies each batch the list delivers to a copy it keeps, and fails at the first operation that breaks a
/// rule of a batch.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Attach"/> subscribes the check on the calling thread, which is the UI thread of the test, such as the
/// thread of an <see cref="OahuTestLoop"/>. The check takes the first batch as the replay: a
/// <see cref="ListOp{T}.Clear"/>, then an <see cref="ListOp{T}.Insert"/> of each row at indexes 0, 1, 2 and on.
/// It applies each batch as a native runtime does, all of it or none of it: it checks every operation against its
/// copy as the operations before it leave it, and changes <see cref="Rows"/> only when the whole batch is valid.
/// </para>
/// <para>
/// A batch fails the check when it is <see langword="null"/> or empty, when it is delivered on a thread other than
/// the one that attached the check or after <see cref="Dispose"/>, or when an operation in it is
/// <see langword="null"/>, has an index out of range, inserts a row whose key the copy has, replaces a row with one of
/// another key, or has a <see langword="null"/> row or a row whose key is <see langword="null"/> or holds U+0000 or a
/// lone surrogate. A list that completes or fails fails the check too.
/// </para>
/// <para>
/// At the first broken rule the check records an <see cref="OahuKeyedListCheckException"/>, which
/// <see cref="FirstFault"/> returns, and throws it from the observer callback that received the batch. After that the
/// check applies nothing and throws nothing more. Where the exception goes depends on the list:
/// </para>
/// <list type="bullet">
/// <item><description>
/// A list that calls the observer itself, synchronously from the code that changed it, throws it to that code: its
/// stack trace shows the changing code.
/// </description></item>
/// <item><description>
/// A list that delivers through its loop, as one that forwards the batches of a <see cref="KeyedListSource{T}"/>
/// does, has the loop raise it as a fault, which a run of an <see cref="OahuTestLoop"/> throws with the exception
/// inside. Its stack trace shows the forwarding observer and the delivery turn, not the code that made the change.
/// </description></item>
/// </list>
/// <para>
/// A list can also lose the exception: one that catches what its observer throws, or delivers on another thread,
/// where the exception reaches code the test does not watch. So a test ends by calling
/// <see cref="VerifyMatchesItems"/>, which throws the first recorded fault again before it compares the rows.
/// </para>
/// <para>
/// A batch delivered later in a turn than the change that made it is not yet in the copy, so call
/// <see cref="VerifyMatchesItems"/> once the run that delivers it has returned.
/// </para>
/// <para>
/// The check cannot tell, through the public surface, whether a list's loop has faulted. A
/// <see cref="KeyedListSource{T}"/> skips the replay when its loop has faulted, or reached a delivery limit, during
/// the running turn, and <see cref="Attach"/> then reports a list that delivered no replay; the loop's own fault is
/// still the one the test loop throws.
/// </para>
/// </remarks>
/// <typeparam name="T">The type of a row.</typeparam>
public sealed class OahuKeyedListCheck<T> : IDisposable
    where T : IOahuKeyed
{
    private readonly IOahuKeyedList<T> _list;
    private readonly int _thread = Environment.CurrentManagedThreadId;

    // The attaching thread only, except _fault, which is written once with an interlocked exchange and read on any
    // thread, and _batches, which a delivery on another thread counts too.
    private ImmutableList<T> _rows = ImmutableList<T>.Empty;
    private ImmutableHashSet<string> _keys = ImmutableHashSet.Create<string>(StringComparer.Ordinal);
    private IDisposable? _subscription;
    private int _batches;
    private volatile bool _disposed;
    private OahuKeyedListCheckException? _fault;

    private OahuKeyedListCheck(IOahuKeyedList<T> list) => _list = list;

    /// <summary>The rows the batches delivered so far give, in order. A list it returned never changes.</summary>
    /// <remarks>
    /// After a broken rule, these are the rows before the batch that broke it. Any thread.
    /// </remarks>
    public IReadOnlyList<T> Rows => Volatile.Read(ref _rows);

    /// <summary>
    /// The first broken rule the check recorded, or <see langword="null"/> while the list has broken none. Any thread.
    /// </summary>
    /// <remarks>
    /// The check records a rule a batch broke, and a list that completed or failed. A difference that
    /// <see cref="VerifyMatchesItems"/> finds is thrown to its caller and not recorded.
    /// </remarks>
    public OahuKeyedListCheckException? FirstFault => Volatile.Read(ref _fault);

    /// <summary>Subscribes a new check to <paramref name="list"/> on the calling thread, which receives its replay.</summary>
    /// <param name="list">The keyed list to check.</param>
    /// <returns>The check. Disposing it disposes the subscription.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="list"/> is null.</exception>
    /// <exception cref="OahuKeyedListCheckException">
    /// The list delivered no batch during its subscribe, or returned no subscription; or the list called the check
    /// itself with a replay that broke a rule, and let the check's exception go. Nothing stays subscribed in the first
    /// case.
    /// </exception>
    public static OahuKeyedListCheck<T> Attach(IOahuKeyedList<T> list)
    {
        // The parameter's name is kept, with a message of its own: the runtime's reads the UI culture as it is made.
        if (list is null)
            throw new ArgumentNullException(nameof(list), "Value cannot be null.");

        var check = new OahuKeyedListCheck<T>(list);
        var subscription = list.Subscribe(new Observer(check));
        if (subscription is null)
        {
            throw check.Record(new(
                "The keyed list's Subscribe returned no subscription.", batchNumber: null, position: null, rowCount: 0));
        }

        check._subscription = subscription;
        if (Volatile.Read(ref check._batches) == 0)
        {
            subscription.Dispose();
            throw check.Record(new(
                "The keyed list delivered no replay during Subscribe: a new observer receives the current rows during " +
                "Subscribe, before it returns, as one batch of a Clear and an Insert of each row. Oahu's own source skips " +
                "it only when its loop has faulted, or reached a delivery limit, during the running turn.",
                batchNumber: null, position: null, rowCount: 0));
        }

        return check;
    }

    /// <summary>
    /// Checks that the list's <see cref="IOahuKeyedList{T}.Items"/> has the rows of the copy, in order, each equal to
    /// the copy's by its type's <see cref="object.Equals(object)"/>.
    /// </summary>
    /// <remarks>
    /// Call it on the thread that attached the check, once the batches for the changes so far have been delivered,
    /// such as after the run that made the changes.
    /// </remarks>
    /// <exception cref="OahuKeyedListCheckException">
    /// The rows differ, or the check recorded a fault earlier, which is thrown again: so a fault that the list caught or
    /// delivered on another thread still fails the test.
    /// </exception>
    /// <exception cref="InvalidOperationException">Called on another thread than the one that attached the check.</exception>
    public void VerifyMatchesItems()
    {
        CheckThread(nameof(VerifyMatchesItems));
        if (FirstFault is { } fault)
            ExceptionDispatchInfo.Throw(fault);

        var copy = _rows;
        var items = _list.Items;
        if (items is null)
            throw ItemsDiffer(copy.Count, "Items is null");

        var count = items.Count;
        if (count != copy.Count)
            throw ItemsDiffer(copy.Count, Invariant($"Items has {count} rows, and the copy has {copy.Count}"));

        var equality = EqualityComparer<T>.Default;
        for (var index = 0; index < count; index++)
        {
            var item = items[index];
            if (equality.Equals(item, copy[index]))
                continue;

            var key = copy[index].Key;
            var why = item is null
                ? Invariant($"the row at index {index} of Items is null, and the copy's has the key {Printable(key)}")
                : string.Equals(item.Key, key, StringComparison.Ordinal)
                    ? Invariant($"the rows at index {index} both have the key {Printable(key)}, and are not equal")
                    : Invariant(
                        $"the row at index {index} of Items has the key {Printable(item.Key)}, and the copy's has {Printable(key)}");
            throw ItemsDiffer(copy.Count, why);
        }
    }

    /// <summary>Disposes the check's subscription, on the thread that attached the check. A second call does nothing.</summary>
    /// <remarks>A batch delivered after this fails the check: disposing a subscription stops all delivery to it at once.</remarks>
    /// <exception cref="InvalidOperationException">Called on another thread than the one that attached the check.</exception>
    public void Dispose()
    {
        CheckThread(nameof(Dispose));
        _disposed = true;
        var subscription = _subscription;
        _subscription = null;
        subscription?.Dispose();
    }

    private void CheckThread(string what)
    {
        if (Environment.CurrentManagedThreadId != _thread)
            throw new InvalidOperationException(what + " must be called on the thread that attached the check.");
    }

    private OahuKeyedListCheckException ItemsDiffer(int rowCount, string why) =>
        new(
            Invariant($"The keyed list's Items differs from the check's copy after batch {_batches}: {why}."),
            batchNumber: null, position: null, rowCount);

    // Records the first fault, and returns it to be thrown.
    private OahuKeyedListCheckException Record(OahuKeyedListCheckException fault)
    {
        Interlocked.CompareExchange(ref _fault, fault, null);
        return fault;
    }

    private void Receive(IReadOnlyList<ListOp<T>>? batch)
    {
        var number = Interlocked.Increment(ref _batches);
        if (FirstFault is not null)
            return;

        if (Environment.CurrentManagedThreadId != _thread)
        {
            throw BatchNotValid(
                number, "it was delivered on a thread other than the one that attached the check: a keyed list " +
                "delivers its batches on the UI thread");
        }

        if (_disposed)
        {
            throw BatchNotValid(
                number, "it was delivered after the check disposed its subscription, which stops all delivery to it at once");
        }

        if (batch is null)
            throw BatchNotValid(number, "it is null");

        var length = batch.Count;
        if (length == 0)
            throw BatchNotValid(number, "it is empty, and a delivered batch is never empty");

        var rows = _rows.ToBuilder();
        var keys = _keys.ToBuilder();
        for (var position = 0; position < length; position++)
        {
            var operation = batch[position];
            var why = number == 1 ? ReplayFault(operation, position) : null;
            why ??= Apply(operation, rows, keys);
            if (why is not null)
            {
                throw Record(new(
                    Invariant(
                        $"Batch {number} of the keyed list is not valid at the operation at position {position}, ") +
                    Describe(operation) + Invariant($", where the copy has {rows.Count} rows: {why}."),
                    number, position, rows.Count));
            }
        }

        Volatile.Write(ref _rows, rows.ToImmutable());
        _keys = keys.ToImmutable();
    }

    private OahuKeyedListCheckException BatchNotValid(int number, string why) =>
        Record(new(
            Invariant($"Batch {number} of the keyed list is not valid, where the copy has {_rows.Count} rows: {why}."),
            number, position: null, _rows.Count));

    private void Complete(Exception? error)
    {
        if (FirstFault is not null)
            return;

        var why = error is null
            ? "The keyed list completed. A keyed list never completes."
            : "The keyed list failed with the inner exception. A keyed list never fails.";
        throw Record(new(why, batchNumber: null, position: null, _rows.Count, error));
    }

    // The shape of the replay, before its operations are checked as any other: a Clear, then an Insert at each next
    // index. What is wrong, or null.
    private static string? ReplayFault(ListOp<T>? operation, int position) =>
        position == 0
            ? operation is ListOp<T>.Clear ? null : "the replay begins with a Clear"
            : operation is ListOp<T>.Insert insert && insert.Index == position - 1
                ? null
                : Invariant($"an operation of the replay after its Clear is an Insert at the next index, {position - 1}");

    // Applies the operation to the rows and keys, checking it as KeyedListSource<T> does: what is wrong, or null.
    private static string? Apply(ListOp<T>? operation, ImmutableList<T>.Builder rows, ImmutableHashSet<string>.Builder keys)
    {
        string? key;
        switch (operation)
        {
            case ListOp<T>.Insert(var index, var row):
                if (IndexFault("Index", index, rows.Count + 1) is { } badIndex)
                    return badIndex;
                if (RowFault(row, out key) is { } badRow)
                    return badRow;
                if (!keys.Add(key!))
                    return Invariant($"the row at index {IndexOfKey(rows, key!)} already has the key of the row it inserts");
                rows.Insert(index, row);
                return null;

            case ListOp<T>.Remove(var index):
                if (IndexFault("Index", index, rows.Count) is { } badRemove)
                    return badRemove;
                keys.Remove(rows[index].Key);
                rows.RemoveAt(index);
                return null;

            case ListOp<T>.Move(var from, var to):
                if ((IndexFault("From", from, rows.Count) ?? IndexFault("To", to, rows.Count)) is { } badMove)
                    return badMove;
                var moved = rows[from];
                rows.RemoveAt(from);
                rows.Insert(to, moved);
                return null;

            case ListOp<T>.Replace(var index, var row):
                if (IndexFault("Index", index, rows.Count) is { } badReplace)
                    return badReplace;
                if (RowFault(row, out key) is { } badReplaceRow)
                    return badReplaceRow;
                if (!string.Equals(key, rows[index].Key, StringComparison.Ordinal))
                    return "a replace keeps the key of the row it replaces, " + Printable(rows[index].Key);
                rows[index] = row;
                return null;

            case ListOp<T>.Clear:
                rows.Clear();
                keys.Clear();
                return null;

            default:
                return "the operation is null";
        }
    }

    private static int IndexOfKey(ImmutableList<T>.Builder rows, string key) =>
        rows.FindIndex(row => string.Equals(row.Key, key, StringComparison.Ordinal));

    private static string? IndexFault(string name, int index, int count) =>
        (uint)index < (uint)count
            ? null
            : count == 0
                ? Invariant($"{name} is {index}, and the list has no rows")
                : Invariant($"{name} is {index}, which is not from 0 to {count - 1}");

    // A row is not null, and its key is not null and holds no U+0000 and no lone surrogate, as IOahuKeyed says.
    private static string? RowFault(T row, out string? key)
    {
        key = null;
        if (row is null)
            return "its row is null";

        key = row.Key;
        if (key is null)
            return "the row's key is null";

        var at = ForbiddenKeyChar(key);
        if (at < 0)
            return null;

        var what = key[at] == '\0' ? "U+0000" : Invariant($"a lone surrogate, U+{(int)key[at]:X4},");
        return Invariant($"the row's key {Printable(key, at)} has {what} at index {at}");
    }

    // The index of the first U+0000 or lone surrogate in the key, or -1, as the writer finds it: a high surrogate that
    // U+0000 follows is lone.
    private static int ForbiddenKeyChar(string key)
    {
        for (var i = 0; i < key.Length; i++)
        {
            var c = key[i];
            if (c == '\0' || char.IsLowSurrogate(c))
                return i;
            if (!char.IsHighSurrogate(c))
                continue;
            if (i + 1 == key.Length || !char.IsLowSurrogate(key[i + 1]))
                return i;
            i++;
        }

        return -1;
    }

    // The operation by its case, its indexes and its row's key. A row's own ToString is not run: it is the app's code,
    // which can throw, and reads the culture.
    private static string Describe(ListOp<T>? operation) =>
        operation switch
        {
            ListOp<T>.Insert(var index, var row) => Invariant($"Insert({index}, ") + DescribeRow(row) + ")",
            ListOp<T>.Remove(var index) => Invariant($"Remove({index})"),
            ListOp<T>.Move(var from, var to) => Invariant($"Move({from}, {to})"),
            ListOp<T>.Replace(var index, var row) => Invariant($"Replace({index}, ") + DescribeRow(row) + ")",
            ListOp<T>.Clear => "Clear()",
            _ => "null",
        };

    private static string DescribeRow(T row)
    {
        if (row is null)
            return "null";

        var key = row.Key;
        return key is null ? "a row with a null key" : "the row with the key " + Printable(key, Math.Max(0, ForbiddenKeyChar(key)));
    }

    // The key in quotes, up to 32 chars on either side of the index, each char outside printable ASCII escaped, as the
    // writer shows a key it refuses. A surrogate pair at an edge is kept together.
    private static string Printable(string key, int index = 0)
    {
        const int context = 32;
        var start = Math.Max(0, index - context);
        if (start > 0 && char.IsLowSurrogate(key[start]) && char.IsHighSurrogate(key[start - 1]))
            start++;

        var end = (int)Math.Min(key.Length, (long)index + 1 + context);
        if (end < key.Length && end > 0 && char.IsHighSurrogate(key[end - 1]) && char.IsLowSurrogate(key[end]))
            end--;

        var builder = new StringBuilder(end - start + 18);
        builder.Append('"');
        if (start > 0)
            builder.Append('…');

        foreach (var c in key.AsSpan(start, end - start))
        {
            if (c == '\\')
                builder.Append(@"\\");
            else if (c == '"')
                builder.Append("\\\"");
            else if (c is < ' ' or > '~')
                builder.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
            else
                builder.Append(c);
        }

        if (end < key.Length)
            builder.Append('…');

        return builder.Append('"').ToString();
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    // The check's observer, kept out of its public surface.
    private sealed class Observer(OahuKeyedListCheck<T> check) : IObserver<IReadOnlyList<ListOp<T>>>
    {
        public void OnNext(IReadOnlyList<ListOp<T>> value) => check.Receive(value);

        public void OnCompleted() => check.Complete(null);

        public void OnError(Exception error) => check.Complete(error);
    }
}

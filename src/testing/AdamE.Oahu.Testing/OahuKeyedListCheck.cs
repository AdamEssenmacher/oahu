using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.ExceptionServices;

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
/// A batch fails the check when it is <see langword="null"/> or empty or has a negative count, when it is delivered
/// on a thread other than the one that attached the check, after <see cref="Dispose"/>, or while the check is still
/// applying another batch, as from that batch's <see cref="IReadOnlyCollection{T}.Count"/> or indexer, or when an
/// operation in it is <see langword="null"/>, has an index out of range, inserts a row whose key the copy has,
/// replaces a row with one of another key, or has a <see langword="null"/> row or a row whose key is
/// <see langword="null"/> or holds U+0000 or a lone surrogate. A list that completes or fails fails the check too.
/// Each operation is checked by the same rules, in the same order and with the same words, as a batch given to
/// <see cref="KeyedListSource{T}.Apply"/>. A batch delivered while another is applied fails by its own number, and
/// neither is applied.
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

    // The attaching thread only, except _fault, which is written once under _gate and read on any thread, _rows, which
    // is written under _gate and read on any thread, and _batches, which a delivery on another thread counts too.
    // _gate makes recording the first fault and publishing a batch's rows exclusive: a batch whose rows are published
    // was applied before the first fault, and none is published after it.
    private readonly Lock _gate = new();
    private ImmutableList<T> _rows = ImmutableList<T>.Empty;
    private ImmutableHashSet<string> _keys = ImmutableHashSet.Create<string>(StringComparer.Ordinal);
    private IDisposable? _subscription;
    private int _batches;

    // The number of the batch the check is applying, on the attaching thread, or 0.
    private int _applying;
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
    /// case. When the check recorded a fault during the subscribe, as a list that swallowed it, that fault is the one
    /// thrown.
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
            check.Fail(new(
                "The keyed list's Subscribe returned no subscription.", batchNumber: null, position: null,
                check.Rows.Count));
            ExceptionDispatchInfo.Throw(check.FirstFault!);
        }

        check._subscription = subscription;
        if (Volatile.Read(ref check._batches) == 0)
        {
            subscription.Dispose();
            check.Fail(new(
                "The keyed list delivered no replay during Subscribe: a new observer receives the current rows during " +
                "Subscribe, before it returns, as one batch of a Clear and an Insert of each row. Oahu's own source skips " +
                "it only when its loop has faulted, or reached a delivery limit, during the running turn.",
                batchNumber: null, position: null, check.Rows.Count));
            ExceptionDispatchInfo.Throw(check.FirstFault!);
        }

        return check;
    }

    /// <summary>
    /// Checks that the list's <see cref="IOahuKeyedList{T}.Items"/> has the rows of the copy, in order, each equal to
    /// the copy's by its type's <see cref="object.Equals(object)"/>.
    /// </summary>
    /// <remarks>
    /// Call it on the thread that attached the check, once the batches for the changes so far have been delivered,
    /// such as after the run that made the changes. A batch the list delivers while it is read, from the
    /// <see cref="IOahuKeyedList{T}.Items"/> getter or the list's count or indexer, is in the copy it compares, and a
    /// fault recorded during the call, as of a batch the list delivered and swallowed then, is the one it throws.
    /// </remarks>
    /// <exception cref="OahuKeyedListCheckException">
    /// The rows differ; or the check recorded a fault, earlier or during the call, which is thrown again, so a fault
    /// that the list caught or delivered on another thread still fails the test; or a row's own Key or Equals delivered
    /// a batch while the rows were compared.
    /// </exception>
    /// <exception cref="InvalidOperationException">Called on another thread than the one that attached the check.</exception>
    public void VerifyMatchesItems()
    {
        CheckThread(nameof(VerifyMatchesItems));
        if (FirstFault is { } fault)
            ExceptionDispatchInfo.Throw(fault);

        // The list's own code runs at every read: the Items getter, its Count and indexer, and a row's Key and Equals.
        // It may deliver a batch, or a faulty one it swallows. So the list is read into a snapshot first, and the copy
        // is taken after the last read of the list. The verdict is then worked out, and the fault and the copy are
        // checked once more after the last read of a row, before anything is thrown, so no read comes after them.
        var items = _list.Items;
        var count = 0;
        T[]? snapshot = null;
        if (items is not null)
        {
            count = items.Count;
            if (count == Rows.Count)
            {
                snapshot = new T[count];
                for (var index = 0; index < count; index++)
                    snapshot[index] = items[index];
            }
        }

        var copy = _rows;
        var why = items is null
            ? "Items is null"
            : count != copy.Count
                ? Invariant($"Items has {count} rows, and the copy has {copy.Count}")
                : Differ(snapshot!, copy);

        if (FirstFault is { } later)
            ExceptionDispatchInfo.Throw(later);

        if (!ReferenceEquals(copy, _rows))
        {
            throw new OahuKeyedListCheckException(
                Invariant($"The keyed list delivered batch {_batches} while VerifyMatchesItems compared its rows, from ") +
                "a row's own Key or Equals: call it again once the list has delivered its batches.",
                batchNumber: null, position: null, Rows.Count);
        }

        if (why is not null)
            throw ItemsDiffer(copy.Count, why);
    }

    // What differs between the snapshot of Items and the copy, which have one count, or null.
    private static string? Differ(T[] items, ImmutableList<T> copy)
    {
        var equality = EqualityComparer<T>.Default;
        for (var index = 0; index < items.Length; index++)
        {
            var item = items[index];
            if (equality.Equals(item, copy[index]))
                continue;

            // Items comes from the list under test, so a key read from it may be null.
            var key = copy[index].Key;
            var itemKey = item?.Key;
            return item is null
                ? Invariant($"the row at index {index} of Items is null, and the copy's has ") + KeyWords(key)
                : string.Equals(itemKey, key, StringComparison.Ordinal)
                    ? Invariant($"the rows at index {index} both have ") + KeyWords(key) + ", and are not equal"
                    : Invariant($"the row at index {index} of Items has ") + KeyWords(itemKey) + ", and the copy's has " +
                        (key is null ? "a null key" : Printable(key));
        }

        return null;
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

    // Records the fault and throws it when it is the first. A fault that loses the race to another, as when two
    // deliveries on two threads both find a broken rule, is neither recorded nor thrown: after the first fault the
    // check throws nothing more.
    private void Fail(OahuKeyedListCheckException fault)
    {
        lock (_gate)
        {
            if (_fault is not null)
                return;

            Volatile.Write(ref _fault, fault);
        }

        throw fault;
    }

    private void Receive(IReadOnlyList<ListOp<T>>? batch)
    {
        var number = Interlocked.Increment(ref _batches);
        if (FirstFault is not null)
            return;

        if (Environment.CurrentManagedThreadId != _thread)
        {
            Fail(BatchNotValid(
                number, "it was delivered on a thread other than the one that attached the check: a keyed list " +
                "delivers its batches on the UI thread"));
            return;
        }

        if (_disposed)
        {
            Fail(BatchNotValid(
                number, "it was delivered after the check disposed its subscription, which stops all delivery to it at once"));
            return;
        }

        if (_applying != 0)
        {
            // The outer batch is not applied either: this fault comes first, and the check applies nothing after it.
            Fail(BatchNotValid(
                number, Invariant($"it was delivered while the check was still applying batch {_applying}: a keyed list ") +
                "delivers a batch only once its observer has returned from the one before"));
            return;
        }

        if (batch is null)
        {
            Fail(BatchNotValid(number, "it is null"));
            return;
        }

        _applying = number;
        try
        {
            Apply(batch, number);
        }
        finally
        {
            _applying = 0;
        }
    }

    // Checks the batch's operations against the copy and publishes the rows they give, unless a fault comes first.
    private void Apply(IReadOnlyList<ListOp<T>> batch, int number)
    {
        var length = batch.Count;
        if (length <= 0)
        {
            Fail(BatchNotValid(
                number, length == 0 ? "it is empty, and a delivered batch is never empty" : Invariant($"its Count is {length}")));
            return;
        }

        var rows = _rows.ToBuilder();
        var keys = _keys.ToBuilder();
        for (var position = 0; position < length; position++)
        {
            var operation = batch[position];
            var why = number == 1 ? ReplayFault(operation, position) : null;
            why ??= KeyedListBatchRules.Apply(operation, rows, keys);
            if (why is not null)
            {
                Fail(new(
                    Invariant(
                        $"Batch {number} of the keyed list is not valid at the operation at position {position}, ") +
                    Describe(operation) + Invariant($", where the copy has {rows.Count} rows: {why}."),
                    number, position, rows.Count));
                return;
            }
        }

        // A fault recorded while the batch was checked, as one the list delivered from inside its indexer and then
        // swallowed, or one a delivery on another thread found, comes first: the batch is not applied after it.
        var newRows = rows.ToImmutable();
        var newKeys = keys.ToImmutable();
        lock (_gate)
        {
            if (_fault is not null)
                return;

            Volatile.Write(ref _rows, newRows);
            _keys = newKeys;
        }
    }

    private OahuKeyedListCheckException BatchNotValid(int number, string why) =>
        new(
            Invariant($"Batch {number} of the keyed list is not valid, where the copy has {Rows.Count} rows: {why}."),
            number, position: null, Rows.Count);

    private void Complete(bool failed, Exception? error)
    {
        if (FirstFault is not null)
            return;

        var why = !failed
            ? "The keyed list completed. A keyed list never completes."
            : error is null
                ? "The keyed list failed with no exception. A keyed list never fails."
                : "The keyed list failed with the inner exception. A keyed list never fails.";
        Fail(new(why, batchNumber: null, position: null, Rows.Count, error));
    }

    // The shape of the replay, before its operations are checked as any other: a Clear, then an Insert at each next
    // index. What is wrong, or null.
    private static string? ReplayFault(ListOp<T>? operation, int position) =>
        position == 0
            ? operation is ListOp<T>.Clear ? null : "the replay begins with a Clear"
            : operation is ListOp<T>.Insert insert && insert.Index == position - 1
                ? null
                : Invariant($"an operation of the replay after its Clear is an Insert at the next index, {position - 1}");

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
        return key is null
            ? "a row with a null key"
            : "the row with the key " + Printable(key, Math.Max(0, KeyedListBatchRules.FindForbiddenKeyChar(key)));
    }

    // The key in quotes, as the writer shows a key it refuses: up to 32 chars on either side of the index, each char
    // outside printable ASCII escaped.
    private static string Printable(string key, int index = 0) =>
        "\"" + KeyedListBatchRules.PrintableKey(key, index) + "\"";

    private static string KeyWords(string? key) => key is null ? "a null key" : "the key " + Printable(key);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    // The check's observer, kept out of its public surface.
    private sealed class Observer(OahuKeyedListCheck<T> check) : IObserver<IReadOnlyList<ListOp<T>>>
    {
        public void OnNext(IReadOnlyList<ListOp<T>> value) => check.Receive(value);

        public void OnCompleted() => check.Complete(failed: false, null);

        public void OnError(Exception error) => check.Complete(failed: true, error);
    }
}

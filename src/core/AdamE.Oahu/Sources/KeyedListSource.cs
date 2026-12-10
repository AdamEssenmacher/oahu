using System.Collections.Immutable;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Wire;

namespace AdamE.Oahu;

/// <summary>
/// A list of keyed rows a view model owns and changes by batches of operations: the source behind an
/// <see cref="IOahuKeyedList{T}"/> of a contract, such as the rows of a table.
/// </summary>
/// <remarks>
/// <para>
/// <b>Rows.</b> <see cref="Items"/> is the rows now. <see cref="Apply"/> changes it at once, by its whole batch or not
/// at all, and observers hear of the operations later, in a delivery turn of the source's loop.
/// <see cref="Reconcile"/> works out the batch that leads to the rows it is given, and applies it the same way.
/// A valid batch that would exceed the loop's keyed-list operation limit still changes <see cref="Items"/> in full.
/// The source skips queuing the batch. The loop drops the remaining deliveries and reports a limit fault if it
/// still takes work. A list that <see cref="Items"/> returned never changes.
/// </para>
/// <para>
/// <b>Delivery.</b> <see cref="Subscribe"/> replays the rows immediately unless the loop has faulted during the running turn, or the turn has used all its
/// observer deliveries or exceeded its keyed-list operation limit. The replay is one batch with a
/// <see cref="ListOp{T}.Clear"/> followed by a <see cref="ListOp{T}.Insert"/> for each row.
/// After that, an observer receives every operation applied since its
/// last delivery, or since its subscription, in order, as one batch up to its own callback in the delivery turn.
/// Operations applied after that, as when an observer applies a batch during its
/// callback, arrive as another batch later in the same turn. While the source has no observers, a batch queues
/// nothing. A keyed list never completes and never fails. When its loop drops a delivery, the source releases the
/// pending operations.
/// </para>
/// <para>
/// <b>The loop and threads.</b> On a thread with a loop, the first subscription or the first valid batch
/// containing an operation binds the source. Clearing an empty list is such an operation. Before binding, a batch on a thread
/// with no loop leaves the source unbound, and a subscribe there throws; once bound, <see cref="Apply"/>, <see cref="Reconcile"/>, <see cref="Subscribe"/> or
/// disposing a subscription on another thread is a fault, whatever the batch holds or the rows are; and once its
/// loop has stopped, faulted or been disposed, a
/// batch still changes the rows, and the loop runs no further delivery turn. Reading <see cref="Items"/> or calling
/// <see cref="IndexOf"/> is not checked; off the loop's thread the answer can be stale.
/// </para>
/// <para>
/// <b>Observer exceptions.</b> As <see cref="StateSource{T}"/>: an exception an observer throws is a fault of the
/// loop. Where the fault does not end the process, as in a test, the turn skips the remaining observers.
/// </para>
/// </remarks>
/// <typeparam name="T">The type of a row: a record, or a union of records, with a key.</typeparam>
public sealed class KeyedListSource<T> : IOahuKeyedList<T>, IOahuLoopEntry, IOahuExporterSource<IReadOnlyList<ListOp<T>>>
    where T : IOahuKeyed
{
    private const string NoLoopMessage =
        "A keyed-list source was subscribed to on a thread that has no Oahu loop. Subscribe on the UI " +
        "thread, where the first subscription or valid nonempty batch binds the source to its loop.";

    private const string AppliedOffThreadMessage =
        "A batch was applied to a keyed-list source off its loop's thread. A source is changed only on the thread of " +
        "the loop it is bound to: the UI thread.";

    private const string SubscribedOffThreadMessage =
        "A keyed-list source was subscribed to off its loop's thread. A source is subscribed to only on the thread " +
        "of the loop it is bound to: the UI thread.";

    private const string DisposedOffThreadMessage =
        "A subscription to a keyed-list source was disposed off its loop's thread. A subscription is disposed only " +
        "on the thread of the loop its source is bound to: the UI thread.";

    // In the order subscribed. A subscription disposed during a delivery stays here, marked, until the delivery ends.
    // The loop's thread only. Its monitor is also the binding lock, taken only while the source is unbound, as in
    // StateSource: binding happens under it, and so does a batch applied while the source is unbound.
    private readonly List<Subscription> _subscriptions = [];

    // The operations some observer has yet to receive, applied while the source had observers. The loop's thread only.
    private readonly PendingListOperations<ListOp<T>> _pending = new();

    // Written once, under the binding lock; read on any thread, with Volatile.Read.
    private OahuLoop? _loop;

    // The rows, and their keys. Both are replaced together by a batch, and neither is changed in place.
    private ImmutableList<T> _items = ImmutableList<T>.Empty;
    private ImmutableHashSet<string> _keys = ImmutableHashSet.Create<string>(StringComparer.Ordinal);

    // The loop's thread only. Every operation added to _pending has a number, counted from the first ever added:
    // _pending holds those from _pendingStart up to _pendingEnd. A subscription's Seen is _pendingEnd as it was when
    // the subscription last received a batch, so the operations it has yet to receive are those from Seen on.
    private long _pendingStart;
    private long _pendingEnd;
    private int _live;
    private bool _queued;
    private bool _delivering;
    private bool _disposedWhileDelivering;

    // The thread that is working out or checking a batch, or 0. That work runs the rows' own code, their Key and their
    // Equals, and while it does, this source refuses to be changed or subscribed to on that thread: a change then would
    // be lost when the batch is applied, while observers still received it. A thread only ever compares it with its own
    // id, and only that thread writes its id here: under the binding lock while the source is unbound, and on the
    // loop's thread once it is bound.
    private int _busyThread;

    /// <summary>Creates a keyed list with no rows.</summary>
    /// <remarks>On a thread with a loop, the first subscription or valid nonempty batch binds the source.</remarks>
    public KeyedListSource()
    {
    }

    // For tests: how many subscriptions are not disposed, how many the list holds, and how many operations are kept
    // for observers.
    internal int ObserverCount => _live;

    internal int SubscriptionCount => _subscriptions.Count;

    internal int PendingCount => _pending.Count;

    /// <summary>The rows now. A list it returned never changes: a batch gives a new list.</summary>
    public IReadOnlyList<T> Items => _items;

    /// <summary>The index in <see cref="Items"/> of the row with <paramref name="key"/>, or -1 if no row has it.</summary>
    /// <remarks>Keys compare ordinally. The search reads the rows in order.</remarks>
    /// <param name="key">The key to look for.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    public int IndexOf(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        // One read of each field: a batch replaces both.
        var items = _items;
        if (!_keys.Contains(key))
            return -1;

        var index = 0;
        foreach (var row in items)
        {
            if (string.Equals(row.Key, key, StringComparison.Ordinal))
                return index;
            index++;
        }

        return -1;
    }

    /// <summary>
    /// Applies the operations of <paramref name="batch"/> in order. <see cref="Items"/> changes at once, by the whole
    /// batch; observers receive the operations in a later delivery turn.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each operation is checked against the rows as the operations before it leave them. If one is not valid, the
    /// batch throws an <see cref="ArgumentException"/> and nothing changes, is queued or is bound. A batch with no
    /// operations changes nothing, queues nothing and binds nothing.
    /// </para>
    /// <para>
    /// The operations are copied, so changing <paramref name="batch"/> afterwards changes nothing here.
    /// </para>
    /// </remarks>
    /// <param name="batch">The operations.</param>
    /// <exception cref="ArgumentNullException"><paramref name="batch"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// An operation is null or not valid where it applies: an index out of range, an inserted row whose key the list
    /// has already, a replace that changes the row's key, a null row, or an inserted row whose key is null or holds
    /// U+0000 or a lone surrogate.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// It was called by a row's own code, its Key or Equals, while this source was working out or checking a batch.
    /// Nothing changes.
    /// </exception>
    /// <exception cref="OverflowException">
    /// Queuing the batch would exceed <see cref="int.MaxValue"/> pending operations. Nothing changes.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// The source is bound and the caller is not on its loop's thread, whatever the batch holds. The fault is reported
    /// too, and nothing changes.
    /// </exception>
    public void Apply(IReadOnlyList<ListOp<T>> batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        Volatile.Read(ref _loop)?.CheckThread(AppliedOffThreadMessage);
        ThrowIfBusy();

        // Copied first: reading the batch runs the caller's code, and the source may be bound by the time it returns.
        Change(ImmutableArray.CreateRange(batch), rows: null);
    }

    /// <summary>
    /// Changes the rows to <paramref name="rows"/>, in that order, by one batch that it works out and applies as
    /// <see cref="Apply"/> does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A row whose key the list has already is never removed and inserted again: the batch may move it to give the
    /// rows their order, and replaces it if its value differs from the row it had, as
    /// <see cref="EqualityComparer{T}.Default"/> compares them. So a native list keeps that row's identity. The other
    /// rows of the list are removed, and the new ones inserted. With no key in common, the batch clears the list, if
    /// it has rows, and inserts the new ones. Rows that are the list's rows already change nothing. How many
    /// operations the batch has is not promised.
    /// </para>
    /// <para>
    /// If a row is not valid, it throws an <see cref="ArgumentException"/> and nothing changes, is queued or is bound.
    /// </para>
    /// </remarks>
    /// <param name="rows">The rows the list should have.</param>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// A row is null, a row's key is null or holds U+0000 or a lone surrogate, or two rows have one key.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// It was called by a row's own code, its Key or Equals, while this source was working out or checking a batch.
    /// Nothing changes.
    /// </exception>
    /// <exception cref="OverflowException">
    /// Queuing the batch would exceed <see cref="int.MaxValue"/> pending operations. Nothing changes.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// The source is bound and the caller is not on its loop's thread, whatever the rows are. The fault is reported
    /// too, and nothing changes.
    /// </exception>
    public void Reconcile(IEnumerable<T> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        Volatile.Read(ref _loop)?.CheckThread(AppliedOffThreadMessage);
        ThrowIfBusy();

        // Read first: reading the rows runs the caller's code, and the source may be bound by the time it returns.
        Change(default, [.. rows]);
    }

    // Changes the rows by the operations, or, when rows is given, by the batch that leads to those rows. The path is
    // chosen once. While the source is unbound, the batch is worked out, checked and applied under the binding lock,
    // which a bind and every change to an unbound source take, so the source stays unbound, and its rows as they are,
    // until the batch is applied. Once it is bound, all of that happens on the loop's thread.
    private void Change(ImmutableArray<ListOp<T>> operations, List<T>? rows)
    {
        var loop = Volatile.Read(ref _loop);
        if (loop is null)
        {
            lock (_subscriptions)
            {
                loop = _loop;
                if (loop is null)
                {
                    // No one has subscribed to an unbound source, so there is nothing to queue. A valid nonempty
                    // batch on a thread that has a loop binds the source to it.
                    if (Commit(operations, rows, loop: null) && OahuLoop.ForCurrentThread is { } here)
                        Volatile.Write(ref _loop, here);
                    return;
                }
            }
        }

        loop.CheckThread(AppliedOffThreadMessage);
        Commit(operations, rows, loop);
    }

    // Works out the batch if rows is given, validates it, and commits a nonempty batch. While validating, the rows'
    // own code cannot change or subscribe to this source. Change excludes changes from other threads.
    private bool Commit(ImmutableArray<ListOp<T>> operations, List<T>? rows, OahuLoop? loop)
    {
        ImmutableList<T> items;
        ImmutableHashSet<string> keys;
        _busyThread = Environment.CurrentManagedThreadId;
        try
        {
            if (rows is not null)
                operations = [.. KeyedListDiff.Between(_items, rows, KeysOf(rows))];
            if (operations.IsEmpty)
                return false;

            (items, keys) = Check(operations, _items, _keys);
        }
        finally
        {
            _busyThread = 0;
        }

        // An ended loop drops its pending work, and a source with no observers needs no delivery.
        var deliveryLoop = loop is not null && !loop.DropWorkIfEnded() && _live > 0 ? loop : null;
        if (deliveryLoop is not null)
        {
            if (!deliveryLoop.CanQueueKeyedListOperations(operations.Length))
            {
                // The turn limit stops delivery after the edit. The fault sink can read the committed rows.
                (_items, _keys) = (items, keys);
                deliveryLoop.ReportKeyedListOperationLimit();
                return true;
            }

            // AddRange rejects storage overflow before changing the queue, rows or turn allowance.
            _pending.AddRange(operations);
            _pendingEnd += operations.Length;
            deliveryLoop.CountQueuedKeyedListOperations(operations.Length);
        }

        (_items, _keys) = (items, keys);
        if (deliveryLoop is not null && !_queued)
        {
            _queued = true;
            deliveryLoop.Enqueue(this);
        }

        return true;
    }

    // The keys of the rows Reconcile was given; throws if a row is not valid.
    private static HashSet<string> KeysOf(List<T> rows)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var position = 0; position < rows.Count; position++)
        {
            var row = rows[position];
            if (row is null)
                throw RowNotValid(position, "it is null");
            if (KeyFault(row.Key) is { } why)
                throw RowNotValid(position, why);
            if (!keys.Add(row.Key))
                throw RowNotValid(position, "a row before it has the same key");
        }

        return keys;
    }

    private void ThrowIfBusy()
    {
        if (_busyThread == Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException(
                "A keyed-list source was changed or subscribed to by a row's own code, its Key or Equals, while the " +
                "source was working out or checking a batch. A row's own code must not use the source.");
        }
    }

    /// <summary>
    /// Subscribes <paramref name="observer"/> to the current rows and later batches.
    /// </summary>
    /// <remarks>
    /// The first subscribe on a thread that has a loop binds the source to that loop, unless a batch has bound it
    /// already. The call replays one clear followed by an insert for each current row before it returns. If the loop has faulted during this turn, or has
    /// used all 1,000,000 observer deliveries or exceeded its keyed-list operation limit in this turn, the call
    /// returns the subscription without invoking the observer or scheduling a later replay. A new subscription
    /// after the turn replays the current rows.
    /// The observer never receives <see cref="IObserver{T}.OnCompleted"/> or
    /// <see cref="IObserver{T}.OnError"/>. An exception it throws as it receives the rows is a fault of the loop and is
    /// not thrown here: the observer stays subscribed.
    /// </remarks>
    /// <param name="observer">The observer.</param>
    /// <returns>The subscription. Disposing it stops delivery to the observer at once.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="observer"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The source is not bound and the calling thread has no loop; or it was called by a row's own code, its Key or
    /// Equals, while this source was working out or checking a batch. Nothing is subscribed.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// The source is bound and the caller is not on its loop's thread. The fault is reported too, and nothing is
    /// subscribed.
    /// </exception>
    public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<T>>> observer) => SubscribeCore(observer, null);

    IDisposable IOahuExporterSource<IReadOnlyList<ListOp<T>>>.SubscribeToExporter(IObserver<IReadOnlyList<ListOp<T>>> observer, ExporterStream stream) =>
        SubscribeCore(observer, stream);

    private IDisposable SubscribeCore(IObserver<IReadOnlyList<ListOp<T>>> observer, ExporterStream? stream)
    {
        ArgumentNullException.ThrowIfNull(observer);
        ThrowIfBusy();

        var loop = Volatile.Read(ref _loop)
            ?? SourceLoop.Bind(_subscriptions, ref _loop, affectsDerivedReads: false)
            ?? throw new InvalidOperationException(NoLoopMessage);
        // Ownership first: a source bound on another thread must fault the screen's loop, not its own.
        stream?.CheckLoop(loop);
        loop.CheckThread(SubscribedOffThreadMessage);

        // Added before the replay, so that a batch applied from inside it is delivered to this observer later. The
        // operations pending for the others are in the rows it receives now.
        var subscription = new Subscription(this, observer, _pendingEnd);
        _subscriptions.Add(subscription);
        _live++;
        try
        {
            if (loop.TryBeginObserverDelivery())
            {
                var items = _items;
                var replay = ImmutableArray.CreateBuilder<ListOp<T>>(items.Count + 1);
                replay.Add(new ListOp<T>.Clear());
                foreach (var row in items)
                    replay.Add(new ListOp<T>.Insert(replay.Count - 1, row));

                loop.NotifyObserver<IReadOnlyList<ListOp<T>>>(observer, replay.MoveToImmutable());
            }
        }
        catch
        {
            // Building the replay can throw, for want of memory, and so can the fault for the turn's delivery limit,
            // before it is raised. What the observer throws is a fault, and is not thrown. The caller gets no
            // subscription to dispose then, so none may stay.
            subscription.Detach();
            throw;
        }

        return subscription;
    }

    void IOahuLoopEntry.Drop()
    {
        _queued = false;
        // A later entry can be dropped from inside the current callback. Run owns the active batch until it finishes or observes a fault.
        if (!_delivering)
            ClearPending();
    }

    private void ClearPending()
    {
        _pending.Clear();
        _pendingStart = _pendingEnd;
    }

    /// <summary>Delivers to each observer the operations applied since it last received a batch.</summary>
    void IOahuLoopEntry.Run()
    {
        _queued = false;
        var loop = _loop!;

        // The batch last built, which the observers owed the same operations share.
        IReadOnlyList<ListOp<T>>? batch = null;
        long batchFrom = 0;
        long batchTo = 0;

        var count = _subscriptions.Count;
        _delivering = true;
        try
        {
            for (var i = 0; i < count; i++)
            {
                var subscription = _subscriptions[i];
                if (subscription.Observer is not { } observer)
                    continue;

                // Everything applied up to now, so that an observer receives in one batch also what an observer before
                // it applied during this delivery. That observer is behind then, and its batch queued the source again.
                var from = Math.Max(subscription.Seen, _pendingStart);
                var to = _pendingEnd;
                if (from >= to)
                    continue;
                if (!loop.TryBeginObserverDelivery())
                    return;

                if (batch is null || from != batchFrom || to != batchTo)
                {
                    batch = _pending.GetBatch((int)(from - _pendingStart), (int)(to - from));
                    batchFrom = from;
                    batchTo = to;
                }

                subscription.Seen = to;
                loop.NotifyObserver(observer, batch);
                if (loop.ObserverDeliveryStopped)
                    return;
            }
        }
        finally
        {
            _delivering = false;
            if (_disposedWhileDelivering)
            {
                _disposedWhileDelivering = false;
                _subscriptions.RemoveAll(static subscription => subscription.Observer is null);
            }

            if (_queued)
                ForgetSeen();
            else
                ClearPending();
        }
    }

    // Forgets the operations every observer has received. An observer that applied a batch during the delivery is
    // behind, and the operations it is owed stay for the delivery that batch queued.
    private void ForgetSeen()
    {
        var seen = _pendingEnd;
        foreach (var subscription in _subscriptions)
        {
            if (subscription.Observer is not null)
                seen = Math.Min(seen, subscription.Seen);
        }

        if (seen <= _pendingStart)
            return;

        _pending.RemoveFirst((int)(seen - _pendingStart));
        _pendingStart = seen;
    }

    // Applies the operations to the rows and their keys, and returns the result; throws, and changes nothing, when one
    // is not valid where it applies.
    private static (ImmutableList<T> Items, ImmutableHashSet<string> Keys) Check(
        ImmutableArray<ListOp<T>> operations, ImmutableList<T> items, ImmutableHashSet<string> keys)
    {
        var rows = items.ToBuilder();
        var rowKeys = keys.ToBuilder();
        for (var position = 0; position < operations.Length; position++)
        {
            switch (operations[position])
            {
                case ListOp<T>.Insert(var index, var row):
                    CheckIndex(index, rows.Count + 1, position);
                    var key = CheckRow(row, position).Key;
                    CheckKey(key, position);
                    if (!rowKeys.Add(key))
                    {
                        throw NotValid(
                            position, $"the row at index {IndexOfKey(rows, key)} already has the key of the row it inserts");
                    }

                    rows.Insert(index, row);
                    break;

                case ListOp<T>.Remove(var index):
                    CheckIndex(index, rows.Count, position);
                    rowKeys.Remove(rows[index].Key);
                    rows.RemoveAt(index);
                    break;

                case ListOp<T>.Move(var from, var to):
                    CheckIndex(from, rows.Count, position);
                    CheckIndex(to, rows.Count, position);
                    var moved = rows[from];
                    rows.RemoveAt(from);
                    rows.Insert(to, moved);
                    break;

                case ListOp<T>.Replace(var index, var row):
                    CheckIndex(index, rows.Count, position);
                    if (!string.Equals(CheckRow(row, position).Key, rows[index].Key, StringComparison.Ordinal))
                        throw NotValid(position, "a replace keeps the key of the row it replaces");
                    rows[index] = row;
                    break;

                case ListOp<T>.Clear:
                    rows.Clear();
                    rowKeys.Clear();
                    break;

                case null:
                    throw NotValid(position, "it is null");
            }
        }

        return (rows.ToImmutable(), rowKeys.ToImmutable());
    }

    // A method of its own, so that the search's closure is made only for a batch that is not valid.
    private static int IndexOfKey(ImmutableList<T>.Builder rows, string key) =>
        rows.FindIndex(row => string.Equals(row.Key, key, StringComparison.Ordinal));

    private static void CheckIndex(int index, int count, int position)
    {
        if ((uint)index >= (uint)count)
        {
            // With the invariant culture, as every message of Oahu's is: a negative index is otherwise written with
            // the sign of the thread's culture, which is the app's.
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            throw NotValid(
                position,
                count == 0
                    ? string.Create(culture, $"the index is {index}, and the list has no rows")
                    : string.Create(culture, $"the index {index} is not from 0 to {count - 1}"));
        }
    }

    private static T CheckRow(T row, int position) =>
        row is null ? throw NotValid(position, "its row is null") : row;

    private static void CheckKey(string? key, int position)
    {
        if (KeyFault(key) is { } why)
            throw NotValid(position, why);
    }

    // The rule the writer keeps for a row key, checked here so that the mistake is reported where it is made: what is
    // wrong with the key, or null.
    private static string? KeyFault(string? key)
    {
        if (key is null)
            return "the row's key is null";

        var index = OahuWriter.FindForbiddenKeyChar(key);
        return index < 0
            ? null
            : $"the row's key \"{OahuWriter.PrintableKey(key, index)}\" has U+0000 or a lone surrogate at index {index}";
    }

    private static ArgumentException RowNotValid(int position, string why) =>
        new($"The row at position {position} is not valid: {why}. Nothing was changed.", "rows");

    private static ArgumentException NotValid(int position, string why) =>
        new($"The operation at position {position} of the batch is not valid: {why}. Nothing was changed.", "batch");

    private void Remove(Subscription subscription)
    {
        // What only this observer was owed is owed to no one now, also when the loop dropped the delivery.
        _live--;
        ForgetSeen();

        if (_delivering)
            _disposedWhileDelivering = true;
        else
            _subscriptions.Remove(subscription);
    }

    private sealed class Subscription(KeyedListSource<T> source, IObserver<IReadOnlyList<ListOp<T>>> observer, long seen)
        : IDisposable
    {
        // Null once disposed, so that the source holds the observer no longer.
        public IObserver<IReadOnlyList<ListOp<T>>>? Observer { get; private set; } = observer;

        // The source's _pendingEnd when this observer last received a batch, or subscribed.
        public long Seen { get; set; } = seen;

        public void Dispose()
        {
            Volatile.Read(ref source._loop)!.CheckThread(DisposedOffThreadMessage);
            Detach();
        }

        // The loop's thread only.
        public void Detach()
        {
            if (Observer is null)
                return;

            Observer = null;
            source.Remove(this);
        }
    }
}

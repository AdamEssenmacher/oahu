using System.Collections.Immutable;
using System.Runtime.InteropServices;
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
/// at all, and observers hear of the operations later, in a delivery turn of the source's loop. A list that
/// <see cref="Items"/> returned never changes.
/// </para>
/// <para>
/// <b>Delivery.</b> A new observer receives the rows at once, during <see cref="Subscribe"/>, as one batch: a
/// <see cref="ListOp{T}.Clear"/>, then a <see cref="ListOp{T}.Insert"/> of each row. After that, in a delivery turn,
/// it receives every operation applied since its last delivery, or since its subscribe, in order, as one batch: all
/// of them up to its own callback. Operations applied after that, as when an observer applies a batch during its
/// callback, arrive as another batch later in the same turn. While the source has no
/// observers, a batch queues nothing: a later observer receives the rows during <see cref="Subscribe"/>. A keyed list
/// never completes and never fails.
/// </para>
/// <para>
/// <b>The loop and threads.</b> As <see cref="StateSource{T}"/>, with a batch that changes the rows in place of a set
/// that changes the value: the source binds to a loop at its first subscribe, or its first such batch, on a thread that
/// has a loop; before that, a batch on a thread with no loop changes the rows and leaves the source unbound, and a
/// subscribe there throws; once bound, <see cref="Apply"/>, <see cref="Subscribe"/> or disposing a subscription on
/// another thread is a fault, whatever the batch holds; and once its loop has stopped, faulted or been disposed, a
/// batch still changes the rows, and nothing more is delivered. Reading <see cref="Items"/> or calling
/// <see cref="IndexOf"/> is not checked; off the loop's thread the answer can be stale.
/// </para>
/// <para>
/// <b>Observer exceptions.</b> As <see cref="StateSource{T}"/>: an exception an observer throws is a fault of the
/// loop, and the other observers still receive their batch.
/// </para>
/// </remarks>
/// <typeparam name="T">The type of a row: a record, or a union of records, with a key.</typeparam>
public sealed class KeyedListSource<T> : IOahuKeyedList<T>, IOahuLoopEntry
    where T : IOahuKeyed
{
    private const string NoLoopMessage =
        "A keyed-list source was subscribed to on a thread that has no Oahu loop. A source binds to the loop of the " +
        "thread it is first subscribed to or changed on: subscribe on the UI thread.";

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
    private readonly List<ListOp<T>> _pending = [];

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

    /// <summary>Creates a keyed list with no rows.</summary>
    /// <remarks>The source is not bound to a loop yet: it binds at its first subscribe or change.</remarks>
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
    /// The source's rows were changed while the batch was checked, as by a row's own Key. The batch is not applied.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// The source is bound and the caller is not on its loop's thread, whatever the batch holds. The fault is reported
    /// too, and nothing changes.
    /// </exception>
    public void Apply(IReadOnlyList<ListOp<T>> batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ApplyTo(expected: null, batch);
    }

    // Applies the batch. When expected is given, the batch was worked out for those rows, and is applied only if they
    // are the rows still.
    private void ApplyTo(ImmutableList<T>? expected, IReadOnlyList<ListOp<T>> batch)
    {
        var loop = Volatile.Read(ref _loop);
        loop?.CheckThread(AppliedOffThreadMessage);

        var operations = ImmutableArray.CreateRange(batch);
        if (loop is null)
        {
            loop = ApplyUnbound(operations, expected);
            if (loop is null)
                return;

            loop.CheckThread(AppliedOffThreadMessage);
        }

        if (!Commit(operations, expected))
            return;

        // With no observers there is no one to deliver to. A loop that has stopped, faulted or been disposed runs no
        // further delivery, so what was added for it would only pile up.
        if (_live == 0 || !loop.TakesWork)
            return;

        _pending.AddRange(operations);
        _pendingEnd += operations.Length;
        if (_queued)
            return;

        _queued = true;
        loop.Enqueue(this);
    }

    /// <summary>
    /// Changes the rows to <paramref name="rows"/>, in that order, by one batch that it works out and applies as
    /// <see cref="Apply"/> does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A row whose key the list has already is never removed and inserted again: the batch may move it to give the
    /// rows their order, and replaces it if its value differs from the row it had, as
    /// <see cref="EqualityComparer{T}.Default"/> compares them. So a native list keeps that row's identity. The other rows of the list are removed, and the new ones inserted.
    /// With no key in common, the batch is a clear and the inserts. Rows that are the list's rows already change
    /// nothing. How many operations the batch has is not promised.
    /// </para>
    /// <para>
    /// If a row is not valid, it throws an <see cref="ArgumentException"/> and nothing changes, is queued or is bound.
    /// </para>
    /// </remarks>
    /// <param name="rows">The rows the list should have.</param>
    /// <exception cref="InvalidOperationException">
    /// The source's rows were changed while the batch was worked out or checked, as by a row's own Equals or Key. The
    /// batch is not applied.
    /// </exception>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// A row is null, a row's key is null or holds U+0000 or a lone surrogate, or two rows have one key.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// The source is bound and the caller is not on its loop's thread, whatever the rows are. The fault is reported
    /// too, and nothing changes.
    /// </exception>
    public void Reconcile(IEnumerable<T> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        Volatile.Read(ref _loop)?.CheckThread(AppliedOffThreadMessage);

        // The rows are read first: reading them runs the caller's code, and the source may be bound by the time it
        // returns. Then the path is chosen once. While the source is unbound, the rows are checked and compared and the
        // batch applied under the binding lock, which a bind and every change to an unbound source take, so the source
        // stays unbound, and its rows as they are, until the batch is applied. Once it is bound, all of that happens
        // on the loop's thread.
        List<T> next = [.. rows];
        if (Volatile.Read(ref _loop) is null)
        {
            lock (_subscriptions)
            {
                if (_loop is null)
                {
                    CheckDiffAndApply(next);
                    return;
                }
            }
        }

        Volatile.Read(ref _loop)!.CheckThread(AppliedOffThreadMessage);
        CheckDiffAndApply(next);
    }

    // The batch is applied only to the rows it was worked out for: comparing rows runs their own Equals, which could
    // change this source.
    private void CheckDiffAndApply(List<T> next)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var position = 0; position < next.Count; position++)
        {
            var row = next[position];
            if (row is null)
                throw RowNotValid(position, "it is null");
            if (KeyFault(row.Key) is { } why)
                throw RowNotValid(position, why);
            if (!keys.Add(row.Key))
                throw RowNotValid(position, "a row before it has the same key");
        }

        var items = _items;
        ApplyTo(items, KeyedListDiff.Between(items, next, keys));
    }

    /// <summary>
    /// Subscribes <paramref name="observer"/>, which receives the rows at once, before this call returns, as a clear
    /// and an insert of each row, and later operations in delivery turns.
    /// </summary>
    /// <remarks>
    /// The first subscribe on a thread that has a loop binds the source to that loop, unless a batch has bound it
    /// already. The observer never receives <see cref="IObserver{T}.OnCompleted"/> or
    /// <see cref="IObserver{T}.OnError"/>. An exception it throws as it receives the rows is a fault of the loop and is
    /// not thrown here, except the loop's end of the app, run in a nested run loop: that goes on out of this call, and
    /// then nothing is subscribed.
    /// </remarks>
    /// <param name="observer">The observer.</param>
    /// <returns>The subscription. Disposing it stops delivery to the observer at once.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="observer"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The source is not bound and the calling thread has no loop. Nothing is subscribed.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// The source is bound and the caller is not on its loop's thread; or the observer ran the loop's end of the app
    /// as it received the rows. Nothing is subscribed.
    /// </exception>
    public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<T>>> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);

        var loop = Volatile.Read(ref _loop)
            ?? SourceLoop.Bind(_subscriptions, ref _loop)
            ?? throw new InvalidOperationException(NoLoopMessage);
        loop.CheckThread(SubscribedOffThreadMessage);

        var items = _items;
        var replay = ImmutableArray.CreateBuilder<ListOp<T>>(items.Count + 1);
        replay.Add(new ListOp<T>.Clear());
        foreach (var row in items)
            replay.Add(new ListOp<T>.Insert(replay.Count - 1, row));

        // Added before the replay, so that a batch applied from inside it is delivered to this observer later. The
        // operations pending for the others are in the rows it receives now.
        var subscription = new Subscription(this, observer, _pendingEnd);
        _subscriptions.Add(subscription);
        _live++;
        try
        {
            SourceLoop.Deliver<IReadOnlyList<ListOp<T>>>(loop, observer, replay.MoveToImmutable());
        }
        catch
        {
            // Only the end of the app gets here. The caller gets no subscription to dispose, so none may stay.
            subscription.Detach();
            throw;
        }

        return subscription;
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

                if (batch is null || from != batchFrom || to != batchTo)
                {
                    var pending = CollectionsMarshal.AsSpan(_pending);
                    batch = ImmutableArray.Create(pending[(int)(from - _pendingStart)..(int)(to - _pendingStart)]);
                    batchFrom = from;
                    batchTo = to;
                }

                subscription.Seen = to;
                SourceLoop.Deliver(loop, observer, batch);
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

            ForgetSeen();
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

        _pending.RemoveRange(0, (int)(seen - _pendingStart));
        _pendingStart = seen;
    }

    // A batch that found the source unbound. Under the binding lock: returns the loop the source turns out to be bound
    // to, for the caller to go on with, or null when the batch is done. No one has subscribed to an unbound source, so
    // there is nothing to queue; the batch is applied here so that it either completes before a subscribe binds the
    // source, and that observer receives its rows, or finds the source bound.
    private OahuLoop? ApplyUnbound(ImmutableArray<ListOp<T>> operations, ImmutableList<T>? expected)
    {
        lock (_subscriptions)
        {
            var loop = _loop;
            if (loop is not null)
                return loop;

            if (!Commit(operations, expected))
                return null;

            if (OahuLoop.ForCurrentThread is { } here)
                Volatile.Write(ref _loop, here);
            return null;
        }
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
            throw NotValid(
                position,
                count == 0 ? $"the index is {index}, and the list has no rows" : $"the index {index} is not from 0 to {count - 1}");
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

    // Changes the rows by the operations, and says whether there were any. The rows change only if they are still the
    // rows the batch is for: those it was worked out for, when expected is given, and those it was checked against.
    // Working a batch out and checking it run the rows' own code, their Equals and their Key, which could change this
    // source; applying the batch then would put back the rows from before that change.
    private bool Commit(ImmutableArray<ListOp<T>> operations, ImmutableList<T>? expected)
    {
        var before = _items;
        if (expected is not null && !ReferenceEquals(expected, before))
            throw RowsChanged();
        if (operations.IsEmpty)
            return false;

        var (items, keys) = Check(operations, before, _keys);
        if (!ReferenceEquals(_items, before))
            throw RowsChanged();

        (_items, _keys) = (items, keys);
        return true;
    }

    private static InvalidOperationException RowsChanged() =>
        new("The rows of the keyed-list source were changed while a batch for them was worked out or checked, as by a " +
            "row's own Equals or Key. The batch was not applied.");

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

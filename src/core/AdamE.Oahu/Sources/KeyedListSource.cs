using System.Collections.Immutable;
using AdamE.Oahu.Hosting;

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
/// <see cref="Update"/> replaces the row with a key by what a function returns for it, the same way.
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
/// containing an operation binds the source, and so does the first fault reported through it. Clearing an empty list
/// is such an operation. Before binding, a batch on a thread
/// with no loop leaves the source unbound, and a subscribe there throws; once bound, <see cref="Apply"/>, <see cref="Reconcile"/>, <see cref="Update"/>, <see cref="Subscribe"/> or
/// disposing a subscription on another thread is a fault, whatever the batch holds or the rows are; and once its
/// loop has stopped, faulted or been disposed, a
/// batch still changes the rows, and the loop runs no further delivery turn. Reading <see cref="Items"/> or calling
/// <see cref="IndexOf"/> is not checked; off the loop's thread the answer can be stale. <see cref="ReportFault"/>, for
/// when what changes the list has failed for good, may be called on any thread.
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

    private const string ReportedNoLoopMessage =
        "A fault was reported through a keyed-list source that is not bound to a loop, on a thread that has no Oahu " +
        "loop. There is no host to report it to: subscribe to the source on the UI thread first, or report there.";

    private const string SubscribedWhileConnectingMessage =
        "A keyed-list source made with KeyedListSource<T>.FromConnection was subscribed to by its own read or connect " +
        "function, or by the disposal of what connect returned. They must not subscribe to the source.";

    private const string ChangedDirectlyMessage =
        "A keyed-list source made with KeyedListSource<T>.FromConnection was changed through Apply, Reconcile or " +
        "Update of the source itself. Its rows are the other system's: change them through the " +
        "KeyedListSource<T>.Connection that its connect function is given.";

    private const string UpdateNullMessage =
        "The change function given to KeyedListSource<T>.Update returned null. It must return the row, changed or " +
        "not. The update was not applied.";

    private const string UpdateKeyMessage =
        "The change function given to KeyedListSource<T>.Update returned a row with another key. It must keep the " +
        "row's key: to give a row another key, remove the row and insert a new one. The update was not applied.";

    private const string UpdateRowsChangedMessage =
        "The rows of a keyed-list source changed while KeyedListSource<T>.Update ran: the change function or a row's " +
        "own code changed the source, or, before the source was bound to a loop, another thread did. The update was " +
        "not applied, and the other change stands. A change function only returns the new row; call Update again to " +
        "update the row as it is now.";

    private const string ReadReenteredMessage =
        "A keyed-list source made with KeyedListSource<T>.FromConnection was read by its own read function. That " +
        "function gives the source's rows, and must not read the source.";

    private const string NullReadMessage =
        "The read function of a keyed-list source made with KeyedListSource<T>.FromConnection returned null. It must " +
        "return the rows, or an empty sequence when there are none.";

    private const string NullConnectionMessage =
        "The connect function of a keyed-list source made with KeyedListSource<T>.FromConnection returned null. It " +
        "must return the disposable that ends the connection.";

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

    // The thread that is working out or checking a batch or an update, or 0. That work runs the rows' own code, their
    // Key and their Equals, and while it does, this source refuses to be changed or subscribed to on that thread: a
    // change then would be lost when the batch is applied, while observers still received it. A thread only ever
    // compares it with its own id, and only that thread writes its id here: under the binding lock while the source is
    // unbound, and on the loop's thread once it is bound.
    private int _busyThread;

    // Set for a source made with FromConnection. While the source has observers, _connection is the connection connect
    // was given and _stop what connect returned; _connecting is set while read, connect or _stop's Dispose runs. The
    // loop's thread only.
    private readonly Func<IEnumerable<T>>? _read;
    private readonly Func<Connection, IDisposable>? _connect;
    private Connection? _connection;
    private IDisposable? _stop;
    private bool _connecting;

    // The sources made with FromConnection whose read function this thread is running for Items or IndexOf, which
    // may be read on any thread: while it runs, the source refuses to be subscribed to, or read, on that thread.
    [ThreadStatic]
    private static List<KeyedListSource<T>>? t_reading;

    /// <summary>Creates a keyed list with no rows.</summary>
    /// <remarks>
    /// On a thread with a loop, the first subscription, valid nonempty batch or reported fault binds the source.
    /// </remarks>
    public KeyedListSource()
    {
    }

    private KeyedListSource(Func<IEnumerable<T>> read, Func<Connection, IDisposable> connect)
    {
        _read = read;
        _connect = connect;
    }

    /// <summary>
    /// A keyed-list source over rows another system holds, which it connects to only while it has an observer:
    /// <paramref name="read"/> gives the rows now, and <paramref name="connect"/> starts applying each change of the
    /// other system to the source, as batches, through the <see cref="Connection"/> it is given, and returns what stops
    /// it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Connecting.</b> At its first subscription, and at the first after the last one was disposed, the source
    /// reconciles its rows to what <paramref name="read"/> returns, as <see cref="Reconcile"/> does, and then calls
    /// <paramref name="connect"/> with a new <see cref="Connection"/>, before it replays the rows to the new observer.
    /// A batch that <paramref name="connect"/> applies is in that replay, so a system that replays its rows as it
    /// connects can clear the source and apply them. When the last subscription is disposed, the connection goes dead,
    /// and then the source disposes what <paramref name="connect"/> returned; a later subscription reads and connects
    /// again, with another connection, and replays the rows as they are then. While it has no subscription, <see cref="Items"/> and <see cref="IndexOf"/> call
    /// <paramref name="read"/> each time, on the thread that reads, and check its rows as <see cref="Reconcile"/>
    /// does.
    /// </para>
    /// <para>
    /// <b>Between read and connect.</b> On the loop's thread nothing runs between the call to
    /// <paramref name="read"/> and the call to <paramref name="connect"/>. A system changed on another thread can
    /// change in that gap, and the change is told to no one: such a <paramref name="connect"/> closes the gap itself,
    /// by starting to listen and then reconciling the source to the rows as they are then, with
    /// <see cref="Connection.Reconcile"/>. If the system's changes reach the source by a post to the loop, a change
    /// posted before that snapshot was taken arrives after it, and applied as a delta it would be applied twice: such
    /// a system either reconciles to a fresh snapshot at each notice, in place of applying deltas, or drops a delta
    /// sent before its snapshot was taken.
    /// </para>
    /// <para>
    /// <b>Rules.</b> Every rule of a keyed-list source holds for it: it binds at its first subscription, every batch is
    /// checked, and a batch applied off its loop's thread once it is bound is a fault, thrown to the code that applied
    /// it. A screen checks its loop, as it does for any keyed-list source.
    /// </para>
    /// <para>
    /// <b>Changed only through its connection.</b> Its rows are the other system's, so <see cref="Apply"/>,
    /// <see cref="Reconcile"/> and <see cref="Update"/> of the source itself always refuse with an <see cref="InvalidOperationException"/>, before
    /// they check or bind anything. A change goes through the <see cref="Connection"/>, which applies it while it is
    /// connected and ignores it once it is dead: a change on its way as the source disconnected, such as work posted to
    /// the loop before then, does not reach a later connection, whose rows were read afresh and may hold it already.
    /// </para>
    /// <para>
    /// <b>Failures.</b> What <paramref name="read"/> or <paramref name="connect"/> throws, a row of
    /// <paramref name="read"/> that is not valid, and a <paramref name="read"/> or <paramref name="connect"/> that
    /// returns null, which is refused with an <see cref="InvalidOperationException"/>, go to the code that subscribed,
    /// and nothing is subscribed or stays connected. While the source has no subscription, the same failures of
    /// <paramref name="read"/> go to the code that reads <see cref="Items"/> or calls <see cref="IndexOf"/>. A
    /// disposable that throws when it is disposed is a fault of the loop, never thrown to the code that disposed the
    /// last subscription. <paramref name="read"/>, <paramref name="connect"/> and the disposable must
    /// not subscribe to the source: such a subscribe throws an <see cref="InvalidOperationException"/>, as does a read
    /// of <see cref="Items"/> or <see cref="IndexOf"/> by <paramref name="read"/> while those call it, and nothing is
    /// subscribed or connected.
    /// </para>
    /// </remarks>
    /// <param name="read">Gives the rows now.</param>
    /// <param name="connect">
    /// Starts applying the other system's changes through the connection it is given, and returns what stops it when it
    /// is disposed.
    /// </param>
    /// <returns>The source.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static KeyedListSource<T> FromConnection(
        Func<IEnumerable<T>> read, Func<Connection, IDisposable> connect)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(connect);
        return new KeyedListSource<T>(read, connect);
    }

    // For tests: how many subscriptions are not disposed, how many the list holds, and how many operations are kept
    // for observers.
    internal int ObserverCount => _live;

    internal int SubscriptionCount => _subscriptions.Count;

    internal int PendingCount => _pending.Count;

    // The loop the source is bound to, or null. Any thread.
    internal OahuLoop? Loop => Volatile.Read(ref _loop);

    // For an adapter's own notification: on another thread than the bound loop's, a fault with the message, reported
    // and thrown. Nothing is checked while the source is unbound.
    internal void CheckThread(string message) => Volatile.Read(ref _loop)?.CheckThread(message);

    /// <summary>The rows now. A list it returned never changes: a batch gives a new list.</summary>
    /// <remarks>
    /// <para>
    /// For a source made with <see cref="FromConnection"/> that has no subscription, the rows its read function gives
    /// now.
    /// </para>
    /// <para>
    /// For a source made with <see cref="OahuKeyedList.FromCollection{TItem, TRow}(IReadOnlyList{TItem}, Func{TItem, IOahuState{TRow}})"/>, whose items give their rows as states, a read on the loop's thread while it has a
    /// subscription first brings in the rows whose states changed, as that overload says: it can run the states'
    /// functions, and throws what they throw, with the rows as they were.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// A source made with <see cref="FromConnection"/> has no subscription, and a row its read function gives is not
    /// valid, as for <see cref="Reconcile"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A source made with <see cref="FromConnection"/> was read by its own read function as this read called it.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// A source whose items give their rows as states, read on the loop's thread with a subscription, brought in a row
    /// that is not valid, as one with the key of another row.
    /// </exception>
    public IReadOnlyList<T> Items
    {
        get
        {
            if (IsUnconnected)
                return ReadRows();

            Settle();
            return _items;
        }
    }

    // Has the connection bring in the changes it has heard of and not yet applied, if it defers any, before the rows
    // are read, replayed or delivered. Only on the loop's thread: a read on another thread gives the rows as they are,
    // which can be stale. The hook is asked for first, so a source whose connection defers nothing never asks the
    // dispatcher which thread this is.
    private void Settle()
    {
        if (_connection is { Settle: { } settle } && Volatile.Read(ref _loop) is { IsOnThread: true })
            settle();
    }

    // For a connection that hears of a change it applies later, inside the change, where it runs no user code: claims
    // this source's place in the loop's queue, as a batch applied then would, and returns the source to queue, or null
    // if it has no observer or is queued already. The delivery brings the change in before it delivers.
    internal IOahuLoopEntry? ClaimDelivery()
    {
        if (_queued || _live == 0)
            return null;

        _queued = true;
        return this;
    }

    // A source made with FromConnection that is not connected, and so is not told of changes: its rows are read
    // afresh. While it connects or disconnects, its own rows stand.
    private bool IsUnconnected => _read is not null && _stop is null && !_connecting;

    // Reads the rows, on whichever thread reads the source. The read function, the enumeration of what it returns, and
    // the rows' keys run the app's code, which must not subscribe to the source, or read it, on this thread: a
    // subscribe would connect it, out of sight of the read, and a read would call read again without end.
    private ImmutableList<T> ReadRows()
    {
        var reading = t_reading ??= [];
        if (reading.Contains(this))
            throw new InvalidOperationException(ReadReenteredMessage);

        reading.Add(this);
        try
        {
            List<T> rows = [.. Read()];
            KeysOf(rows);
            return [.. rows];
        }
        finally
        {
            reading.Remove(this);
        }
    }

    // What read gives, never null: the one place a null from it is refused, for a read and for a connect alike.
    private IEnumerable<T> Read() => _read!() ?? throw new InvalidOperationException(NullReadMessage);

    private bool IsBeingReadHere => t_reading is { Count: > 0 } reading && reading.Contains(this);

    /// <summary>The index in <see cref="Items"/> of the row with <paramref name="key"/>, or -1 if no row has it.</summary>
    /// <remarks>
    /// Keys compare ordinally. The search reads the rows in order, after bringing in the rows whose states changed as
    /// <see cref="Items"/> does.
    /// </remarks>
    /// <param name="key">The key to look for.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// A source made with <see cref="FromConnection"/> has no subscription, and a row its read function gives is not
    /// valid, as for <see cref="Reconcile"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A source made with <see cref="FromConnection"/> was read by its own read function as this search called it.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// A source whose items give their rows as states brought in a row that is not valid, as <see cref="Items"/> says.
    /// </exception>
    public int IndexOf(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (IsUnconnected)
            return IndexIn(ReadRows(), key);

        Settle();

        // One read of each field: a batch replaces both.
        var items = _items;
        return _keys.Contains(key) ? IndexIn(items, key) : -1;
    }

    private static int IndexIn(ImmutableList<T> items, string key)
    {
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
    /// It was called by a row's own code, its Key or Equals, while this source was working out or checking a batch or
    /// an update; or the source was made with <see cref="FromConnection"/>, whose rows change only through its
    /// <see cref="Connection"/>. Nothing changes.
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
        CheckCanChange();
        ApplyCore(batch);
    }

    private void ApplyCore(IReadOnlyList<ListOp<T>> batch)
    {
        ThrowIfBusy();

        // Copied first: reading the batch runs the caller's code, and the source may be bound by the time it returns.
        Change(ImmutableArray.CreateRange(batch), rows: null);
    }

    // For a connection, which copies the batch itself, and then checks that it is still live.
    private void ApplyCopied(ImmutableArray<ListOp<T>> operations)
    {
        ThrowIfBusy();
        Change(operations, rows: null);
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
    /// It was called by a row's own code, its Key or Equals, while this source was working out or checking a batch or
    /// an update; or the source was made with <see cref="FromConnection"/>, whose rows change only through its
    /// <see cref="Connection"/>. Nothing changes.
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
        CheckCanChange();
        ReconcileCore(rows);
    }

    private void ReconcileCore(IEnumerable<T> rows)
    {
        ThrowIfBusy();

        // Read first: reading the rows runs the caller's code, and the source may be bound by the time it returns.
        Change(default, [.. rows]);
    }

    // For a connection, which reads the rows itself, and then checks that it is still live.
    private void ReconcileRead(List<T> rows)
    {
        ThrowIfBusy();
        Change(default, rows);
    }

    /// <summary>
    /// Replaces the row with <paramref name="key"/> by what <paramref name="change"/> returns for it, by one
    /// <see cref="ListOp{T}.Replace"/> that it applies as <see cref="Apply"/> does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// If no row has <paramref name="key"/>, it returns false, does not call <paramref name="change"/>, and changes,
    /// queues and binds nothing. If <paramref name="change"/> returns a row equal to the one it was given, as
    /// <see cref="EqualityComparer{T}.Default"/> compares them, it returns true and changes, queues and binds nothing.
    /// Otherwise it applies the replace and returns true: <see cref="Items"/> changes at once, and observers receive the
    /// replace in a later delivery turn.
    /// </para>
    /// <para>
    /// <paramref name="change"/> is called once, with no lock held. It must only return the new row, and must not
    /// change this source. If the rows changed while the update ran, it throws an
    /// <see cref="InvalidOperationException"/> and applies nothing, and the other change stands: whether
    /// <paramref name="change"/> or a row's own code changed the source, or, before the source is bound to a loop,
    /// another thread did. Once the source is bound, only its loop's thread changes it. The thread check and this one
    /// come before the checks of the row <paramref name="change"/> returned. An unknown key runs no row's code.
    /// </para>
    /// </remarks>
    /// <param name="key">The key of the row to replace. Keys compare ordinally.</param>
    /// <param name="change">Gives the new row for the row as it is now. It keeps the row's key.</param>
    /// <returns>Whether the list has a row with <paramref name="key"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="change"/> returned null, or a row with another key, and the rows did not change while the
    /// update ran. The update applies nothing.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The rows changed while the update ran; it was called by a row's own code, its Key or Equals, while this source
    /// was working out or checking a batch or an update, its own included; or the source was made with
    /// <see cref="FromConnection"/>, whose rows change only through its <see cref="Connection"/>. The update applies
    /// nothing.
    /// </exception>
    /// <exception cref="OverflowException">
    /// Queuing the replace would exceed <see cref="int.MaxValue"/> pending operations. The update applies nothing.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// The source is bound and the caller is not on its loop's thread, whatever the key: if it is bound when the update
    /// is called, <paramref name="change"/> is not called; if it is bound to another thread's loop while
    /// <paramref name="change"/> runs, the same fault is thrown after it. The fault is reported too, and the update
    /// applies nothing.
    /// </exception>
    public bool Update(string key, Func<T, T> change)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(change);
        CheckCanChange();
        ThrowIfBusy();

        // The row's own code runs in the exclusion, in two steps around change, which runs outside it: the rows change
        // reads are kept, and the second step applies nothing if they are no longer the source's.
        var (items, index) = InExclusion(key, static (source, key, _) => source.Find(key));
        if (index < 0)
            return false;

        var row = items[index];
        var updated = change(row);
        InExclusion(
            (Key: key, Items: items, Index: index, Row: row, Updated: updated),
            static (source, update, loop) =>
            {
                source.FinishUpdate(update.Key, update.Items, update.Index, update.Row, update.Updated, loop);
                return true;
            });
        return true;
    }

    // In the exclusion: the rows now, and the index of the row with the key, or -1. The keys answer first, so an
    // unknown key runs no row's code.
    private (ImmutableList<T> Items, int Index) Find(string key)
    {
        var items = _items;
        if (!_keys.Contains(key))
            return (items, -1);

        _busyThread = Environment.CurrentManagedThreadId;
        try
        {
            return (items, IndexIn(items, key));
        }
        finally
        {
            _busyThread = 0;
        }
    }

    // In the exclusion, after its thread check: checks what change returned against the rows it was given, and applies
    // the replace unless the row is equal.
    private void FinishUpdate(string key, ImmutableList<T> expected, int index, T row, T? updated, OahuLoop? loop)
    {
        // A list _items held is never changed, so the same list means the same rows.
        if (!ReferenceEquals(_items, expected))
            throw new InvalidOperationException(UpdateRowsChangedMessage);
        if (updated is null)
            throw new ArgumentException(UpdateNullMessage, "change");

        bool equal;
        _busyThread = Environment.CurrentManagedThreadId;
        try
        {
            if (!string.Equals(updated.Key, key, StringComparison.Ordinal))
                throw new ArgumentException(UpdateKeyMessage, "change");
            equal = EqualityComparer<T>.Default.Equals(updated, row);
        }
        finally
        {
            _busyThread = 0;
        }

        if (!equal)
            CommitAndBind([new ListOp<T>.Replace(index, updated)], rows: null, loop);
    }

    // A bound source is changed on its loop's thread only, so the thread check comes first. A source made with
    /// <summary>
    /// Reports <paramref name="cause"/> as a fault of the source's loop: what changes the list has failed for good. In
    /// an app it does not return. Any thread. As <see cref="StateSource{T}.ReportFault"/>.
    /// </summary>
    /// <remarks>
    /// The rows stay as they are, and no observer is told. It holds for a source made with <see cref="FromConnection"/>
    /// too, whether or not the source is connected.
    /// </remarks>
    /// <param name="cause">What failed. It is passed on as it is.</param>
    /// <exception cref="ArgumentNullException"><paramref name="cause"/> is null. Nothing is reported.</exception>
    /// <exception cref="InvalidOperationException">
    /// The source is not bound and the calling thread has no loop, so there is no host to report to. Nothing is
    /// reported or bound.
    /// </exception>
    public void ReportFault(Exception cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        Bind(ReportedNoLoopMessage).RaiseFault(cause);
    }

    // Returns the loop the source is bound to, binding it to this thread's if it is not bound.
    private OahuLoop Bind(string noLoopMessage) =>
        Volatile.Read(ref _loop)
        ?? SourceLoop.Bind(_subscriptions, ref _loop, affectsDerivedReads: false)
        ?? throw new InvalidOperationException(noLoopMessage);

    // FromConnection is changed only through its connection.
    private void CheckCanChange()
    {
        Volatile.Read(ref _loop)?.CheckThread(AppliedOffThreadMessage);
        if (_read is not null)
            throw new InvalidOperationException(ChangedDirectlyMessage);
    }

    // Changes the rows by the operations, or, when rows is given, by the batch that leads to those rows. The path is
    // chosen once. While the source is unbound, the batch is worked out, checked and applied under the binding lock,
    // which a bind and every change to an unbound source take, so the source stays unbound, and its rows as they are,
    // until the batch is applied. Once it is bound, all of that happens on the loop's thread.
    private void Change(ImmutableArray<ListOp<T>> operations, List<T>? rows) =>
        InExclusion(
            (Operations: operations, Rows: rows),
            static (source, change, loop) =>
            {
                source.CommitAndBind(change.Operations, change.Rows, loop);
                return true;
            });

    // Runs work in the exclusion every change takes: under the binding lock while the source is unbound, so that it
    // stays unbound and its rows stay as they are until work returns, and once it is bound on the loop's thread, after
    // the thread check. work is given the loop, or null while the source is unbound.
    private TResult InExclusion<TState, TResult>(
        TState state, Func<KeyedListSource<T>, TState, OahuLoop?, TResult> work)
    {
        var loop = Volatile.Read(ref _loop);
        if (loop is null)
        {
            lock (_subscriptions)
            {
                loop = _loop;
                if (loop is null)
                    return work(this, state, null);
            }
        }

        loop.CheckThread(AppliedOffThreadMessage);
        return work(this, state, loop);
    }

    // In the exclusion: commits the batch. No one has subscribed to an unbound source, so there is nothing to queue. A
    // valid nonempty batch on a thread that has a loop binds an unbound source to it.
    private void CommitAndBind(ImmutableArray<ListOp<T>> operations, List<T>? rows, OahuLoop? loop)
    {
        if (Commit(operations, rows, loop) && loop is null && OahuLoop.ForCurrentThread is { } here)
            Volatile.Write(ref _loop, here);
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
            if (KeyedListBatchRules.KeyFault(row.Key) is { } why)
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
                "source was working out or checking a batch or an update. A row's own code must not use the source.");
        }
    }

    /// <summary>
    /// Subscribes <paramref name="observer"/> to the current rows and later batches.
    /// </summary>
    /// <remarks>
    /// The first subscribe on a thread that has a loop binds the source to that loop, unless a batch or a reported
    /// fault has bound it already. The call replays one clear followed by an insert for each current row before it
    /// returns. If the loop has faulted during this turn, or has used all 1,000,000 observer deliveries or exceeded its
    /// keyed-list operation limit in this turn, the call returns the subscription without invoking the observer or
    /// scheduling a later replay. A new subscription after the turn replays the current rows. The observer never
    /// receives <see cref="IObserver{T}.OnCompleted"/> or <see cref="IObserver{T}.OnError"/>. An exception it throws as
    /// it receives the rows is a fault of the loop and is not thrown here: the observer stays subscribed.
    /// </remarks>
    /// <param name="observer">The observer.</param>
    /// <returns>The subscription. Disposing it stops delivery to the observer at once.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="observer"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The source is not bound and the calling thread has no loop; or it was called by a row's own code, its Key or
    /// Equals, while this source was working out or checking a batch or an update. Nothing is subscribed.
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
        if (IsBeingReadHere)
            throw new InvalidOperationException(SubscribedWhileConnectingMessage);

        var loop = Bind(NoLoopMessage);
        // Ownership first: a source bound on another thread must fault the screen's loop, not its own.
        stream?.CheckLoop(loop);
        loop.CheckThread(SubscribedOffThreadMessage);
        if (_connecting)
            throw new InvalidOperationException(SubscribedWhileConnectingMessage);
        if (_connect is not null && _live == 0)
            Connect();

        // What the connection deferred is in the replay. What that throws goes to the subscriber, with nothing
        // subscribed, and a connection made for this subscribe is let go.
        try
        {
            Settle();
        }
        catch
        {
            if (_live == 0)
                Disconnect();
            throw;
        }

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

    // Reconciles the rows to what read gives, then connects. Nothing is subscribed yet, so neither queues anything.
    private void Connect()
    {
        _connecting = true;
        var connection = new Connection(this);
        try
        {
            ReconcileCore(Read());
            _stop = _connect!(connection) ?? throw new InvalidOperationException(NullConnectionMessage);
            _connection = connection;
        }
        catch
        {
            // Nothing stays connected: what connect started can no longer change the source.
            connection.Die();
            throw;
        }
        finally
        {
            _connecting = false;
        }
    }

    private void Disconnect()
    {
        if (_stop is not { } stop)
            return;

        // Cleared first: what its disposal does is the connection's own, and it is not disposed twice. The connection
        // dies before the disposal, so a change made then, which no observer is left to receive, is ignored.
        _stop = null;
        _connection!.Die();
        _connection = null;
        _connecting = true;
        try
        {
            stop.Dispose();
        }
        catch (Exception fault)
        {
            // As a state made from notifications whose listener throws when it is disposed: a fault, never thrown.
            _loop!.RaiseFault(fault);
        }
        finally
        {
            _connecting = false;
        }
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
        // What the connection deferred is brought in first, while the source is still queued, so that it rides in this
        // delivery and queues no second one. What that throws is a fault, as any entry that throws is.
        try
        {
            Settle();
        }
        catch
        {
            _queued = false;
            throw;
        }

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
            if (KeyedListBatchRules.Apply(operations[position], rows, rowKeys) is { } why)
                throw NotValid(position, why);
        }

        return (rows.ToImmutable(), rowKeys.ToImmutable());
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

        if (_live == 0)
            Disconnect();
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

    /// <summary>
    /// The way a <see cref="FromConnection"/> source's <c>connect</c> function changes the source: one for each time the
    /// source connects, live until the source disconnects.
    /// </summary>
    /// <remarks>
    /// While it is connected, <see cref="Apply"/> and <see cref="Reconcile"/> change the source as
    /// <see cref="KeyedListSource{T}.Apply"/> and <see cref="KeyedListSource{T}.Reconcile"/> change any keyed-list
    /// source, with every rule of those. Once the source has disconnected, or <c>connect</c> threw, it is dead: a call
    /// on another thread than the loop's is still a fault, and otherwise the call changes nothing and throws nothing,
    /// as a change on its way then, such as work posted to the loop before the disconnect, is for rows that are no
    /// longer this connection's. A dead connection does not read the batch or the rows at all, as what they read may
    /// be gone by then. A live one reads them first and then checks again that it is live, so a change whose reading
    /// ends the connection, by disposing the source's last subscription, is ignored too. A null argument throws, live
    /// or dead.
    /// </remarks>
    public sealed class Connection
    {
        private readonly KeyedListSource<T> _source;

        // The loop's thread only.
        private bool _dead;

        internal Connection(KeyedListSource<T> source) => _source = source;

        // For Oahu's own adapters, which check the thread and raise faults on the source's loop.
        internal KeyedListSource<T> Source => _source;

        /// <summary>
        /// Whether it is live: from the call to <c>connect</c>, during which it is, until the source disconnects or
        /// <c>connect</c> throws.
        /// </summary>
        public bool IsConnected => !_dead;

        /// <summary>
        /// The source's rows, as <see cref="KeyedListSource{T}.Items"/> gives them: while it is live, the rows its
        /// changes have left; once it is dead, the rows any reader of the source sees.
        /// </summary>
        public IReadOnlyList<T> Items => _source.Items;

        /// <summary>
        /// While it is live, applies <paramref name="batch"/> to the source as <see cref="KeyedListSource{T}.Apply"/>
        /// does; once it is dead, does nothing.
        /// </summary>
        /// <param name="batch">The operations.</param>
        /// <exception cref="ArgumentNullException"><paramref name="batch"/> is null.</exception>
        /// <exception cref="ArgumentException">
        /// While it is live, an operation is null or not valid where it applies, as for
        /// <see cref="KeyedListSource{T}.Apply"/>.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// While it is live, it was called by a row's own code while the source was working out or checking a batch or
        /// an update.
        /// </exception>
        /// <exception cref="OverflowException">
        /// While it is live, queuing the batch would exceed <see cref="int.MaxValue"/> pending operations.
        /// </exception>
        /// <exception cref="OahuFaultException">
        /// The caller is not on the loop's thread, live or dead. The fault is reported too, and nothing changes.
        /// </exception>
        public void Apply(IReadOnlyList<ListOp<T>> batch)
        {
            ArgumentNullException.ThrowIfNull(batch);
            CheckThread();

            // Dead already: the batch is not read, as it may read what the system let go as the source disconnected.
            if (_dead)
                return;
            _source.ThrowIfBusy();

            // Copied before the second check that it is live: reading the batch runs the caller's code, which can end
            // this connection, and a later one, whose rows were read afresh, must not receive the change.
            var operations = ImmutableArray.CreateRange(batch);
            if (!_dead)
                _source.ApplyCopied(operations);
        }

        /// <summary>
        /// While it is live, changes the source's rows to <paramref name="rows"/> as
        /// <see cref="KeyedListSource{T}.Reconcile"/> does; once it is dead, does nothing.
        /// </summary>
        /// <param name="rows">The rows the list should have.</param>
        /// <exception cref="ArgumentNullException"><paramref name="rows"/> is null.</exception>
        /// <exception cref="ArgumentException">
        /// While it is live, a row is not valid, as for <see cref="KeyedListSource{T}.Reconcile"/>.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// While it is live, it was called by a row's own code while the source was working out or checking a batch or
        /// an update.
        /// </exception>
        /// <exception cref="OverflowException">
        /// While it is live, queuing the batch would exceed <see cref="int.MaxValue"/> pending operations.
        /// </exception>
        /// <exception cref="OahuFaultException">
        /// The caller is not on the loop's thread, live or dead. The fault is reported too, and nothing changes.
        /// </exception>
        public void Reconcile(IEnumerable<T> rows)
        {
            ArgumentNullException.ThrowIfNull(rows);
            CheckThread();

            // Dead already: the rows are not read, as Apply does not read its batch.
            if (_dead)
                return;
            _source.ThrowIfBusy();

            // Read before the second check that it is live, as Apply copies its batch.
            List<T> read = [.. rows];
            if (!_dead)
                _source.ReconcileRead(read);
        }

        // For an adapter of Oahu's own that hears of a change inside it and applies it later: brings in what it has
        // heard, as the source asks before its rows are read, replayed or delivered. Null for one that applies each
        // change at once.
        internal Action? Settle { get; set; }

        internal void Die() => _dead = true;

        // A connection exists only once the source is bound: the thread is checked first, live or dead.
        private void CheckThread() => _source._loop!.CheckThread(AppliedOffThreadMessage);
    }
}

using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.ExceptionServices;

namespace AdamE.Oahu;

/// <summary>Keyed lists over collections another system holds.</summary>
public static class OahuKeyedList
{
    private const string NotNotifyingMessage =
        "The collection must also implement INotifyCollectionChanged, as ObservableCollection<T> and " +
        "ReadOnlyObservableCollection<T> do.";

    /// <summary>
    /// A keyed-list source over a collection that raises <see cref="INotifyCollectionChanged.CollectionChanged"/>,
    /// such as an <see cref="System.Collections.ObjectModel.ObservableCollection{T}"/>: each item is a row, as
    /// <paramref name="row"/> maps it, in the collection's order.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The source is one made with <see cref="KeyedListSource{T}.FromConnection"/>, and every rule of that source
    /// holds for it: it listens to the collection only while it has an observer, and while it has none,
    /// <see cref="KeyedListSource{T}.Items"/> maps the collection again at each read.
    /// </para>
    /// <para>
    /// <b>Changes.</b> Each <see cref="INotifyCollectionChanged.CollectionChanged"/> is applied at once, as one batch:
    /// an Add as an insert of each new item, at its index; a Remove as a remove of each old item; a Replace as a
    /// replace of each row whose key is unchanged, and a remove and an insert of one whose key changed; a Move as a
    /// move of each item. A Reset, an event with an index of -1, and an event whose batch does not apply to the rows
    /// or leaves another count of rows than the collection has, map the whole collection again and reconcile the
    /// rows to it, as <see cref="KeyedListSource{T}.Reconcile"/> does, which keeps the rows whose keys stay.
    /// </para>
    /// <para>
    /// <b>Items.</b> While the source has an observer, it follows each item that implements
    /// <see cref="INotifyPropertyChanged"/>: a <see cref="INotifyPropertyChanged.PropertyChanged"/> of any property
    /// maps the item again, and a row that is not equal to the one it had replaces it, by a remove and an insert if its
    /// key changed. An event whose sender is no item of the collection, as from an item that forwards its event to the
    /// object it wraps, maps the whole collection again. It adds its handler to an item as the item enters the collection or the source connects, and
    /// removes it as the last place of that item leaves the collection or the source disconnects. An event that
    /// disconnects the source still calls the handlers the source had when the event was raised; such a call changes
    /// nothing.
    /// </para>
    /// <para>
    /// <b>Threads and faults.</b> A <see cref="INotifyCollectionChanged.CollectionChanged"/> or an item's
    /// <see cref="INotifyPropertyChanged.PropertyChanged"/> raised on another thread than the loop's is a fault,
    /// thrown to the code that raised it, as a batch applied there is. So is a change after which a row is not valid:
    /// null, with a key that is null or holds U+0000 or a lone surrogate, or with the key of another row. The rows then
    /// stay as they were before that change, and each later change maps the whole collection again, so the rows follow
    /// the collection again once it is valid. What <paramref name="row"/> throws goes to the code that raised the
    /// event, as itself, also as the whole collection is mapped again, and the rows stay as they were too, until a
    /// later change maps the collection again.
    /// </para>
    /// <para>
    /// <b>After each change.</b> On the loop's thread, either the rows and the followed items both match the
    /// collection, or the rows are exactly as they were before the change, the failure went to the code that raised
    /// it, and the followed items still match the collection: a batch that would leave another count of rows than the
    /// collection has is never applied, and mapping the collection again follows its items as it holds them first.
    /// An item whose handler cannot be added, as the source connects or follows the collection again, throws to the
    /// code that subscribed or raised the event, and leaves no item followed by that connection.
    /// </para>
    /// </remarks>
    /// <typeparam name="TItem">The type of an item of the collection.</typeparam>
    /// <typeparam name="TRow">The type of a row: a record, or a union of records, with a key.</typeparam>
    /// <param name="collection">The collection. It must also implement <see cref="INotifyCollectionChanged"/>.</param>
    /// <param name="row">Maps an item to its row. It must only read.</param>
    /// <returns>The source.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="collection"/> does not implement <see cref="INotifyCollectionChanged"/>.
    /// </exception>
    public static KeyedListSource<TRow> FromCollection<TItem, TRow>(IReadOnlyList<TItem> collection, Func<TItem, TRow> row)
        where TRow : IOahuKeyed
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(row);
        if (collection is not INotifyCollectionChanged notifying)
            throw new ArgumentException(NotNotifyingMessage, nameof(collection));

        return KeyedListSource<TRow>.FromConnection(
            () => CollectionConnection<TItem, TRow>.Map(collection, row),
            connection => new CollectionConnection<TItem, TRow>(collection, notifying, row, connection));
    }

    /// <summary>
    /// A keyed-list source over a collection a property of <paramref name="owner"/> holds, which the owner may replace
    /// whole, as a view model does with <c>Items = new(loaded)</c>: each item is a row, as <paramref name="row"/> maps
    /// it, in the collection's order.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The collection.</b> <paramref name="read"/> gives the collection the property holds now; null is an empty
    /// list. While the source has an observer, it follows that collection as
    /// <see cref="FromCollection{TItem, TRow}(IReadOnlyList{TItem}, Func{TItem, TRow})"/> does, its items included,
    /// and every rule of that source holds. A collection that does not implement
    /// <see cref="INotifyCollectionChanged"/>, such as a <see cref="List{T}"/>, is followed as a snapshot: a copy of
    /// its items, their membership and order, taken when the property is read. The rows, the items followed and an
    /// item's row all come from the copy, so a change made to the collection in place is seen only when the property
    /// is raised again, with the same collection or another, which takes a new copy.
    /// </para>
    /// <para>
    /// <b>Replacing it.</b> A <see cref="INotifyPropertyChanged.PropertyChanged"/> for the property, compared
    /// ordinally, or with a null or empty name, reads the property again. The source then stops listening to the old
    /// collection and its items, starts listening to the new ones, and reconciles its rows to the new collection, as
    /// <see cref="KeyedListSource{T}.Reconcile"/> does, so the rows whose keys stay keep their identity. The same
    /// collection read again is reconciled too, and stays listened to. The old collection's later changes change
    /// nothing. An event that reads the property again, raised on another thread than the loop's, is a fault, thrown to
    /// the code that raised it, and a new collection with a row that is not valid is a fault as a change to the
    /// collection is. An event for another property is not looked at, on any thread. An event that disconnects the
    /// source still calls the handler the source had when the event was raised; that call changes nothing. What
    /// <paramref name="row"/> throws as a new collection is mapped goes to the code that raised the event, as itself,
    /// with the new collection's items followed and the rows as they were. A new collection whose item refuses its
    /// handler throws to that code too, leaves nothing followed, and is connected again at the next event for the
    /// property.
    /// </para>
    /// </remarks>
    /// <typeparam name="TItem">The type of an item of the collection.</typeparam>
    /// <typeparam name="TRow">The type of a row: a record, or a union of records, with a key.</typeparam>
    /// <param name="owner">The object that raises the event for the property.</param>
    /// <param name="propertyName">The name of the property, as the event gives it.</param>
    /// <param name="read">Gives the collection the property holds now, or null for none.</param>
    /// <param name="row">Maps an item to its row. It must only read.</param>
    /// <returns>The source.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is empty.</exception>
    public static KeyedListSource<TRow> FromCollection<TItem, TRow>(
        INotifyPropertyChanged owner, string propertyName, Func<IReadOnlyList<TItem>?> read, Func<TItem, TRow> row)
        where TRow : IOahuKeyed
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(row);

        return KeyedListSource<TRow>.FromConnection(
            () => CollectionConnection<TItem, TRow>.Map(read() ?? [], row),
            link => new PropertyConnection<TItem, TRow>(owner, propertyName, read, row, link));
    }

    // The handler on the owner's PropertyChanged, and the connection to the collection the property holds now, while a
    // source made with FromCollection over a property has an observer. A replacement keeps the collection connection's
    // rule: after it, either the rows and the followed items match the new collection, or the rows are as they were
    // and the failure went to the raiser. A new collection is followed by a new connection, which follows its items as
    // it is made, all or none, and then resyncs. If that connection cannot be made, none is kept: the old one is let go
    // already, and the next event for the property connects to the collection it holds then, even the same one. A
    // collection that does not notify is followed through a copy taken when the property was read, until the property
    // is raised again, with the same collection or another: that takes a new copy, and resyncs.
    private sealed class PropertyConnection<TItem, TRow> : IDisposable
        where TRow : IOahuKeyed
    {
        private const string OwnerOffThreadMessage =
            "The owner of a keyed list made with OahuKeyedList.FromCollection raised PropertyChanged off its loop's " +
            "thread. A collection a screen shows is replaced only on the UI thread.";

        private readonly INotifyPropertyChanged _owner;
        private readonly string _propertyName;
        private readonly Func<IReadOnlyList<TItem>?> _read;
        private readonly Func<TItem, TRow> _row;

        // The source's connection, which each collection connection changes the rows through.
        private readonly KeyedListSource<TRow>.Connection _link;
        private readonly KeyedListSource<TRow> _source;
        private IReadOnlyList<TItem> _collection;
        private CollectionConnection<TItem, TRow> _connection;

        // Set when the source disconnects: as for a collection's events, an owner's event raised as it does can still
        // call the handler removed then, and such a call does nothing.
        private bool _disposed;

        public PropertyConnection(
            INotifyPropertyChanged owner, string propertyName, Func<IReadOnlyList<TItem>?> read, Func<TItem, TRow> row,
            KeyedListSource<TRow>.Connection link)
        {
            _owner = owner;
            _propertyName = propertyName;
            _read = read;
            _row = row;
            _link = link;
            _source = link.Source;
            _collection = read() ?? [];
            _connection = Connect(_collection);
            try
            {
                owner.PropertyChanged += OnOwnerChanged;
            }
            catch
            {
                // The owner's handler cannot be added: the collection and its items are let go again.
                _connection.Dispose();
                throw;
            }

            try
            {
                // The source read the property as it connected; a read that gave another collection now is followed.
                _connection.MapAgain();
            }
            catch
            {
                // Nothing stays connected when connecting throws.
                Dispose();
                throw;
            }
        }

        // Each release runs whatever another throws: a remove accessor that throws strands nothing else.
        public void Dispose()
        {
            _disposed = true;
            List<Exception>? failures = null;
            Release(ref failures, () => _owner.PropertyChanged -= OnOwnerChanged);
            Release(ref failures, _connection.Dispose);
            ThrowIfAny(failures);
        }

        private void OnOwnerChanged(object? sender, PropertyChangedEventArgs change)
        {
            if (_disposed)
                return;
            if (!string.IsNullOrEmpty(change.PropertyName) &&
                !string.Equals(change.PropertyName, _propertyName, StringComparison.Ordinal))
                return;

            _source.CheckThread(OwnerOffThreadMessage);
            var collection = _read() ?? [];
            // A connection that could not be made left the disposed one: the collection is connected again, even the same.
            // A collection that does not notify is copied again, even the same one, as the event is how it tells of a
            // change.
            if (!ReferenceEquals(collection, _collection) || _connection.IsDisposed ||
                collection is not INotifyCollectionChanged)
            {
                // The old collection and its items are let go first, so nothing they raise from now on changes the rows.
                _connection.Dispose();
                _collection = collection;
                _connection = Connect(collection);
            }

            _connection.MapAgain();
        }

        // A collection that does not notify is followed through a copy of its items as they are now, their membership
        // and order: the rows, the followed items and an item's row all come from the copy, so a change made to the
        // collection in place is seen only when the property is raised again, and an item's change never reads it.
        private CollectionConnection<TItem, TRow> Connect(IReadOnlyList<TItem> collection) =>
            collection is INotifyCollectionChanged notifying
                ? new(collection, notifying, _row, _link)
                : new([.. collection], null, _row, _link);
    }

    // The handlers on a collection and its items while a source made with FromCollection has an observer.
    //
    // After each event it handles on the loop's thread, one of two holds. Either the rows and the followed items both
    // match the collection; or the rows are exactly as they were before the event, the connection is diverged, the
    // event's code was thrown what failed (a fault, or what the row function threw), and the followed items still
    // match the collection. Two cases leave the followed items behind too, until the next change resyncs them: an event
    // raised off the loop's thread, which changes nothing here, and an item whose handler cannot be added, after which
    // no item is followed. Every change that cannot be translated, or that follows a divergence, is one resync.
    private sealed class CollectionConnection<TItem, TRow> : IDisposable
        where TRow : IOahuKeyed
    {
        private const string CollectionOffThreadMessage =
            "The collection of a keyed list made with OahuKeyedList.FromCollection raised CollectionChanged off its " +
            "loop's thread. A collection a screen shows is changed only on the UI thread.";

        private const string ItemOffThreadMessage =
            "An item of a keyed list made with OahuKeyedList.FromCollection raised PropertyChanged off its loop's " +
            "thread. An item a screen shows is changed only on the UI thread.";

        private const string RowNotValidMessage =
            "A change of the collection of a keyed list made with OahuKeyedList.FromCollection left a row that is not " +
            "valid. The rows stay as they were before that change.";

        private readonly IReadOnlyList<TItem> _collection;
        private readonly INotifyCollectionChanged? _notifying;
        private readonly Func<TItem, TRow> _row;
        // The source's connection, which changes the rows, and ignores a change once the source has disconnected.
        private readonly KeyedListSource<TRow>.Connection _connection;
        private readonly KeyedListSource<TRow> _source;

        // Each followed item, by reference, and how many places of the collection hold it.
        private readonly Dictionary<INotifyPropertyChanged, int> _followed = new(ReferenceEqualityComparer.Instance);

        // Set while the rows may not be those of the collection: after a change that failed, they are mapped again.
        private bool _diverged;

        // Set when the source disconnects. An event that was being raised as it did can still call a handler removed
        // then, as an event calls the handlers it had when it was raised: such a call does nothing. Its connection is
        // dead and would ignore a change, but the call would still follow the event's new items, adding handlers that
        // nothing removes; the source may since have connected again by another connection, which follows them itself.
        private bool _disposed;

        public CollectionConnection(
            IReadOnlyList<TItem> collection, INotifyCollectionChanged? notifying, Func<TItem, TRow> row,
            KeyedListSource<TRow>.Connection connection)
        {
            _collection = collection;
            _notifying = notifying;
            _row = row;
            _connection = connection;
            _source = connection.Source;

            // A collection that does not tell of its changes is a snapshot: only its items are followed.
            if (notifying is not null)
                notifying.CollectionChanged += OnCollectionChanged;
            try
            {
                foreach (var item in collection)
                    Follow(item);
            }
            catch
            {
                // An item whose handler cannot be added: nothing stays connected, so a later subscribe connects once.
                Dispose();
                throw;
            }
        }

        public bool IsDisposed => _disposed;

        // Follows the collection's items again, maps the whole collection again and reconciles the rows to it.
        public void MapAgain() => Resync();

        public static List<TRow> Map(IReadOnlyList<TItem> collection, Func<TItem, TRow> row)
        {
            var rows = new List<TRow>(collection.Count);
            foreach (var item in collection)
                rows.Add(row(item));
            return rows;
        }

        // Each handler is removed whatever another's remove throws, and the first failure is thrown after all of them.
        public void Dispose()
        {
            _disposed = true;
            List<Exception>? failures = null;
            if (_notifying is { } notifying)
                Release(ref failures, () => notifying.CollectionChanged -= OnCollectionChanged);
            foreach (var item in _followed.Keys)
                Release(ref failures, () => item.PropertyChanged -= OnItemChanged);
            _followed.Clear();
            ThrowIfAny(failures);
        }

        private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs change)
        {
            if (_disposed)
                return;

            // Set until the change is applied: after an event refused off the thread, or one that failed, the next
            // change resyncs.
            var diverged = _diverged;
            _diverged = true;
            _source.CheckThread(CollectionOffThreadMessage);
            if (diverged || change.Action == NotifyCollectionChangedAction.Reset)
            {
                Resync();
                return;
            }

            List<ListOp<TRow>>? batch;
            try
            {
                // What the row function throws goes to the raiser; the rows stay, and the items are followed as the
                // collection holds them.
                batch = Translate(change);
                Unfollow(change.OldItems);
                Follow(change.NewItems);
            }
            catch
            {
                Refollow();
                throw;
            }

            // Decided before anything is applied: a batch that would leave another count of rows than the collection
            // has cannot be its change, and a resync that then fails leaves the rows as they were.
            if (batch is null || !LeavesCount(batch) || !TryApply(batch))
            {
                Resync();
                return;
            }

            _diverged = false;
        }

        private void OnItemChanged(object? sender, PropertyChangedEventArgs change)
        {
            if (_disposed)
                return;

            var diverged = _diverged;
            _diverged = true;
            _source.CheckThread(ItemOffThreadMessage);
            if (diverged || sender is null)
            {
                Resync();
                return;
            }

            // Each place of the item, in the collection, whose rows are those of the source. A replace, or a remove
            // and an insert, leaves the count as it is.
            var rows = _connection.Items;
            var batch = new List<ListOp<TRow>>();
            var placed = false;
            for (var index = 0; index < _collection.Count && index < rows.Count; index++)
            {
                var item = _collection[index];
                if (!ReferenceEquals(item, sender))
                    continue;

                placed = true;
                var row = _row(item);
                if (EqualityComparer<TRow>.Default.Equals(row, rows[index]))
                    continue;
                AddReplace(batch, index, rows[index], row);
            }

            // A sender that is in no place, as an item that forwards its event to an inner object raises it with that
            // object as the sender, does not say which item changed: all of them are mapped again.
            if (!placed || !TryApply(batch))
            {
                Resync();
                return;
            }

            _diverged = false;
        }

        // The batch for a change, or null where the whole collection is mapped again.
        private List<ListOp<TRow>>? Translate(NotifyCollectionChangedEventArgs change)
        {
            var batch = new List<ListOp<TRow>>();
            switch (change.Action)
            {
                case NotifyCollectionChangedAction.Add:
                    if (change.NewItems is not { } added || change.NewStartingIndex < 0)
                        return null;
                    for (var i = 0; i < added.Count; i++)
                        batch.Add(new ListOp<TRow>.Insert(change.NewStartingIndex + i, _row((TItem)added[i]!)));
                    return batch;

                case NotifyCollectionChangedAction.Remove:
                    if (change.OldItems is not { } removed || change.OldStartingIndex < 0)
                        return null;
                    for (var i = 0; i < removed.Count; i++)
                        batch.Add(new ListOp<TRow>.Remove(change.OldStartingIndex));
                    return batch;

                case NotifyCollectionChangedAction.Replace:
                    if (change.NewItems is not { } replacing || change.OldItems is not { } replaced ||
                        replacing.Count != replaced.Count || change.NewStartingIndex < 0 ||
                        change.OldStartingIndex != change.NewStartingIndex)
                        return null;
                    var rows = _connection.Items;
                    for (var i = 0; i < replacing.Count; i++)
                    {
                        var index = change.NewStartingIndex + i;
                        if (index >= rows.Count)
                            return null;
                        AddReplace(batch, index, rows[index], _row((TItem)replacing[i]!));
                    }

                    return batch;

                case NotifyCollectionChangedAction.Move:
                    if (change.NewItems is not { } moved || change.OldStartingIndex < 0 || change.NewStartingIndex < 0)
                        return null;

                    // The items move as a block, to NewStartingIndex in the list they leave. Moving the first of them
                    // each time to the block's last place keeps their order when they move down the list.
                    for (var i = 0; i < moved.Count; i++)
                    {
                        batch.Add(change.OldStartingIndex < change.NewStartingIndex
                            ? new ListOp<TRow>.Move(change.OldStartingIndex, change.NewStartingIndex + moved.Count - 1)
                            : new ListOp<TRow>.Move(change.OldStartingIndex + i, change.NewStartingIndex + i));
                    }

                    return batch;

                default:
                    return null;
            }
        }

        private static void AddReplace(List<ListOp<TRow>> batch, int index, TRow old, TRow row)
        {
            if (row is not null && string.Equals(row.Key, old.Key, StringComparison.Ordinal))
            {
                batch.Add(new ListOp<TRow>.Replace(index, row));
                return;
            }

            // A null row is refused by the batch's check, and the collection is then mapped again.
            batch.Add(new ListOp<TRow>.Remove(index));
            batch.Add(new ListOp<TRow>.Insert(index, row!));
        }

        // Whether the batch leaves as many rows as the collection has. Translate gives inserts, removes, replaces and
        // moves only.
        private bool LeavesCount(List<ListOp<TRow>> batch)
        {
            var count = _connection.Items.Count;
            foreach (var operation in batch)
            {
                if (operation is ListOp<TRow>.Insert)
                    count++;
                else if (operation is ListOp<TRow>.Remove)
                    count--;
            }

            return count == _collection.Count;
        }

        // Applies the batch, or says it does not apply to the rows, when nothing changed.
        private bool TryApply(List<ListOp<TRow>> batch)
        {
            if (batch.Count == 0)
                return true;

            try
            {
                _connection.Apply(batch);
                return true;
            }
            catch (ArgumentException)
            {
                // Nothing changed: the batch is not valid against the rows. The whole collection says what they are.
                return false;
            }
        }

        // The one way back to the collection, for a change that cannot be translated or trusted, one after a
        // divergence, and recovery from a failure. The items are followed as the collection holds them first, whatever
        // becomes of the rows. The collection is then mapped outside the catch below, so what the row function throws
        // reaches the raiser as itself; only the reconcile's own refusal of a row is the fault. Either throw leaves the
        // rows as they were and the connection diverged.
        private void Resync()
        {
            _diverged = true;
            Refollow();
            var rows = Map(_collection, _row);
            try
            {
                _connection.Reconcile(rows);
            }
            catch (ArgumentException notValid)
            {
                _source.Loop!.ThrowFault(RowNotValidMessage, notValid);
            }

            _diverged = false;
        }

        // Follows the items the collection holds now, and no others. All or nothing: if an item's handler cannot be
        // added, those added are removed again, and no item is followed until the next resync.
        private void Refollow()
        {
            Unfollow();
            try
            {
                foreach (var item in _collection)
                    Follow(item);
            }
            catch
            {
                Unfollow();
                throw;
            }
        }

        private void Follow(IList? items)
        {
            if (items is null)
                return;
            foreach (var item in items)
                Follow(item);
        }

        private void Follow(object? item)
        {
            if (item is not INotifyPropertyChanged notifying)
                return;

            _followed.TryGetValue(notifying, out var places);
            _followed[notifying] = places + 1;
            if (places == 0)
                notifying.PropertyChanged += OnItemChanged;
        }

        private void Unfollow(IList? items)
        {
            if (items is null)
                return;
            foreach (var item in items)
            {
                if (item is not INotifyPropertyChanged notifying || !_followed.TryGetValue(notifying, out var places))
                    continue;

                if (places > 1)
                {
                    _followed[notifying] = places - 1;
                    continue;
                }

                _followed.Remove(notifying);
                notifying.PropertyChanged -= OnItemChanged;
            }
        }

        private void Unfollow()
        {
            foreach (var item in _followed.Keys)
                item.PropertyChanged -= OnItemChanged;
            _followed.Clear();
        }
    }

    // Runs one release of a connection, keeping what it throws for after the others.
    private static void Release(ref List<Exception>? failures, Action release)
    {
        try
        {
            release();
        }
        catch (Exception failure)
        {
            (failures ??= []).Add(failure);
        }
    }

    private static void ThrowIfAny(List<Exception>? failures)
    {
        if (failures is { Count: > 0 })
            ExceptionDispatchInfo.Throw(failures[0]);
    }
}

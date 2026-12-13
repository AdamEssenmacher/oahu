using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;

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
    /// key changed. It adds its handler to an item as the item enters the collection or the source connects, and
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
    /// event, and the rows stay as they were too, until a later change maps the collection again.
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
            source => new CollectionConnection<TItem, TRow>(collection, notifying, row, source));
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
    /// <see cref="INotifyCollectionChanged"/>, such as a <see cref="List{T}"/>, is followed as a snapshot: its items
    /// are followed, but a change to the collection itself is seen only when the property is set again.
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
    /// source still calls the handler the source had when the event was raised; that call changes nothing.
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
            source => new PropertyConnection<TItem, TRow>(owner, propertyName, read, row, source));
    }

    // The handler on the owner's PropertyChanged, and the connection to the collection the property holds now, while a
    // source made with FromCollection over a property has an observer.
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
        private readonly KeyedListSource<TRow> _source;
        private IReadOnlyList<TItem> _collection;
        private CollectionConnection<TItem, TRow> _connection;

        // Set when the source disconnects: as for a collection's events, an owner's event raised as it does can still
        // call the handler removed then, and such a call does nothing.
        private bool _disposed;

        public PropertyConnection(
            INotifyPropertyChanged owner, string propertyName, Func<IReadOnlyList<TItem>?> read, Func<TItem, TRow> row,
            KeyedListSource<TRow> source)
        {
            _owner = owner;
            _propertyName = propertyName;
            _read = read;
            _row = row;
            _source = source;
            _collection = read() ?? [];
            _connection = new(_collection, _collection as INotifyCollectionChanged, row, source);
            owner.PropertyChanged += OnOwnerChanged;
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

        public void Dispose()
        {
            _disposed = true;
            _owner.PropertyChanged -= OnOwnerChanged;
            _connection.Dispose();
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
            if (!ReferenceEquals(collection, _collection))
            {
                // The old collection and its items are let go first, so nothing they raise from now on changes the rows.
                _connection.Dispose();
                _collection = collection;
                _connection = new(collection, collection as INotifyCollectionChanged, _row, _source);
            }

            _connection.MapAgain();
        }
    }

    // The handlers on a collection and its items while a source made with FromCollection has an observer.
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
        private readonly KeyedListSource<TRow> _source;

        // Each followed item, by reference, and how many places of the collection hold it.
        private readonly Dictionary<INotifyPropertyChanged, int> _followed = new(ReferenceEqualityComparer.Instance);

        // Set while the rows may not be those of the collection: after a change that failed, they are mapped again.
        private bool _diverged;

        // Set when the source disconnects. An event that was being raised as it did can still call a handler removed
        // then, as an event calls the handlers it had when it was raised: such a call does nothing, since the source
        // refuses changes while it is not connected, and the source may since have connected again by another
        // connection, which follows the change itself.
        private bool _disposed;

        public CollectionConnection(
            IReadOnlyList<TItem> collection, INotifyCollectionChanged? notifying, Func<TItem, TRow> row,
            KeyedListSource<TRow> source)
        {
            _collection = collection;
            _notifying = notifying;
            _row = row;
            _source = source;

            // A collection that does not tell of its changes is a snapshot: only its items are followed.
            if (notifying is not null)
                notifying.CollectionChanged += OnCollectionChanged;
            foreach (var item in collection)
                Follow(item);
        }

        // Maps the whole collection again and reconciles the rows to it. A row that is not valid is a fault.
        public void MapAgain() => Change(null);

        public static List<TRow> Map(IReadOnlyList<TItem> collection, Func<TItem, TRow> row)
        {
            var rows = new List<TRow>(collection.Count);
            foreach (var item in collection)
                rows.Add(row(item));
            return rows;
        }

        public void Dispose()
        {
            _disposed = true;
            if (_notifying is not null)
                _notifying.CollectionChanged -= OnCollectionChanged;
            foreach (var item in _followed.Keys)
                item.PropertyChanged -= OnItemChanged;
            _followed.Clear();
        }

        private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs change)
        {
            if (_disposed)
                return;

            // Set until the change is applied: after an event refused off the thread, or a row function that throws,
            // the rows may not be the collection's, and the next change maps it all again.
            var diverged = _diverged;
            _diverged = true;
            _source.CheckThread(CollectionOffThreadMessage);

            // The handlers follow the collection's items first, whatever becomes of the rows.
            if (change.Action == NotifyCollectionChangedAction.Reset)
            {
                Unfollow();
                foreach (var item in _collection)
                    Follow(item);
            }
            else
            {
                Unfollow(change.OldItems);
                Follow(change.NewItems);
            }

            Change(diverged ? null : Translate(change));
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
                Change(null);
                return;
            }

            // Each place of the item, in the collection, whose rows are those of the source.
            var rows = _source.Items;
            var batch = new List<ListOp<TRow>>();
            for (var index = 0; index < _collection.Count && index < rows.Count; index++)
            {
                var item = _collection[index];
                if (!ReferenceEquals(item, sender))
                    continue;

                var row = _row(item);
                if (EqualityComparer<TRow>.Default.Equals(row, rows[index]))
                    continue;
                AddReplace(batch, index, rows[index], row);
            }

            Change(batch);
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
                    var rows = _source.Items;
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

        // Applies the batch; maps the whole collection again when there is none, when it does not apply, or when it
        // leaves another count of rows than the collection has. A row that is not valid then is a fault.
        private void Change(List<ListOp<TRow>>? batch)
        {
            _diverged = true;
            if (batch is not null && TryApply(batch) && _source.Items.Count == _collection.Count)
            {
                _diverged = false;
                return;
            }

            try
            {
                _source.Reconcile(Map(_collection, _row));
            }
            catch (ArgumentException notValid)
            {
                _source.Loop!.ThrowFault(RowNotValidMessage, notValid);
            }

            _diverged = false;
        }

        private bool TryApply(List<ListOp<TRow>> batch)
        {
            if (batch.Count == 0)
                return true;

            try
            {
                _source.Apply(batch);
                return true;
            }
            catch (ArgumentException)
            {
                // Nothing changed: the batch is not valid against the rows. The whole collection says what they are.
                return false;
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
}

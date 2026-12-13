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
    /// move of each item. An event is applied so only when it agrees with the items the rows came from and with the
    /// collection: the old items it reports are, by reference, where it says among the items the rows came from, the
    /// new ones are where it says in the collection, and it leaves as many items as the collection has. A Reset, an
    /// event with an index of -1, and an event that does not agree or whose batch does not apply to the rows, as one
    /// reported late after another change, map the whole collection again and reconcile the rows to it, as
    /// <see cref="KeyedListSource{T}.Reconcile"/> does, which keeps the rows whose keys stay.
    /// </para>
    /// <para>
    /// <b>Items.</b> While the source has an observer, it follows each item that implements
    /// <see cref="INotifyPropertyChanged"/>: a <see cref="INotifyPropertyChanged.PropertyChanged"/> of any property
    /// maps the item again, and a row that is not equal to the one it had replaces it, by a remove and an insert if its
    /// key changed. An item's event changes the rows of the places the item had among the items the rows came from. An
    /// event whose sender is no item of the collection, as from an item that forwards its event to the object it
    /// wraps, maps the whole collection again. It adds its handler to an item as the item enters the collection or the
    /// source connects, and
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
    /// <b>After each change.</b> On the loop's thread, either the rows, the items they came from and the followed
    /// items all describe the collection, the same items in the same order, or the rows are exactly as they were
    /// before the change, the failure went to the code that raised it, and the followed items still match the
    /// collection: an event that does not agree is never applied, and mapping the collection again follows its items
    /// as it holds them first. An item whose handler cannot be added or removed, as the source connects or follows
    /// the collection again, throws to the code that subscribed or raised the event, and leaves no item followed by
    /// that connection until the next change maps the collection again. A handler whose remove threw is removed again
    /// as the collection is next mapped and as the source disconnects, and an item it is still on, followed again,
    /// keeps it and gets no second one.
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

    // The handlers on a collection and its items while a source made with FromCollection has an observer.
    //
    // The invariant: while the connection is not diverged, the mirror, the rows and the followed items describe the
    // same items in the same order. The mirror is the items the committed rows came from, the row at each index being
    // the row of the mirror's item there, and the followed items are the mirror's, each counted once for each of its
    // places. An event is translated only when it agrees with the mirror and with the collection: the old items it
    // reports are in the mirror at the positions it gives, by reference, the new ones are in the collection at theirs,
    // and it leaves as many items as the collection has. The mirror then takes the event's change once the rows have
    // taken it. An item's event finds the item's places in the mirror. Any other event, and every event after a
    // divergence, is one resync, which takes the items the collection holds then, follows them, maps them and
    // reconciles the rows to them, and makes them the mirror: the followed items are rebuilt then, never counted on.
    //
    // A resync that fails leaves the rows as they were and the connection diverged, the failure thrown to the event's
    // code (a fault, or what the row function threw), and the followed items those of the collection, so the next event
    // resyncs again. Two cases leave the followed items behind too, until that next event: an event raised off the
    // loop's thread, which changes nothing here, and an item whose handler cannot be added or removed, after which no
    // item is followed. A row function that raises an event that resyncs leaves that resync, which read the collection
    // later, as the last word: the change whose rows it was mapping gives way to it.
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
        private readonly INotifyCollectionChanged _notifying;
        private readonly Func<TItem, TRow> _row;
        // The source's connection, which changes the rows, and ignores a change once the source has disconnected.
        private readonly KeyedListSource<TRow>.Connection _connection;
        private readonly KeyedListSource<TRow> _source;

        // Each followed item, by reference, and how many places of the mirror hold it.
        private readonly Dictionary<INotifyPropertyChanged, int> _followed = new(ReferenceEqualityComparer.Instance);

        // Each item whose handler's remove threw, so the handler may still be on it. Its remove is tried again before
        // the items are followed again and at disposal; an item followed again while it is here keeps that handler
        // rather than getting a second one.
        private readonly HashSet<INotifyPropertyChanged> _stuck = new(ReferenceEqualityComparer.Instance);

        // The items the committed rows came from, in their order.
        private List<TItem> _mirror;

        // Counts the commits, so a change whose row function raised an event that committed gives way to it.
        private int _commits;

        // Set while the rows may not be those of the collection: after a change that failed, they are mapped again.
        private bool _diverged;

        // Set when the source disconnects. An event that was being raised as it did can still call a handler removed
        // then, as an event calls the handlers it had when it was raised: such a call does nothing. Its connection is
        // dead and would ignore a change, but the call would still follow the event's new items, adding handlers that
        // nothing removes; the source may since have connected again by another connection, which follows them itself.
        private bool _disposed;

        // The source reconciled its rows to the collection, as it holds them now, just before it connects.
        public CollectionConnection(
            IReadOnlyList<TItem> collection, INotifyCollectionChanged notifying, Func<TItem, TRow> row,
            KeyedListSource<TRow>.Connection connection)
        {
            _collection = collection;
            _notifying = notifying;
            _row = row;
            _connection = connection;
            _source = connection.Source;
            _mirror = [.. collection];
            notifying.CollectionChanged += OnCollectionChanged;
            try
            {
                foreach (var item in _mirror)
                    Follow(item);
            }
            catch
            {
                // An item whose handler cannot be added: nothing stays connected, so a later subscribe connects once.
                Dispose();
                throw;
            }
        }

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
            Release(ref failures, () => _notifying.CollectionChanged -= OnCollectionChanged);
            Retry(ref failures);
            Unfollow(ref failures);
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
            if (diverged || !Agrees(change))
            {
                Resync();
                return;
            }

            var commits = _commits;
            List<TRow> rows;
            try
            {
                // What the row function throws goes to the raiser; the rows stay, and the items are followed as the
                // collection holds them.
                rows = MapNewItems(change);
                if (_commits != commits)
                    return;
                if (change.Action != NotifyCollectionChangedAction.Move)
                {
                    Unfollow(change.OldItems);
                    Follow(change.NewItems);
                }
            }
            catch
            {
                Refollow(_collection);
                throw;
            }

            if (!TryApply(Translate(change, rows)))
            {
                Resync();
                return;
            }

            Mirror(change);
            _commits++;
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

            // Each place of the item in the mirror, whose rows are the source's. A replace, or a remove and an insert,
            // leaves the count as it is.
            var commits = _commits;
            var rows = _connection.Items;
            var batch = new List<ListOp<TRow>>();
            var placed = false;
            for (var index = 0; index < _mirror.Count; index++)
            {
                var item = _mirror[index];
                if (!ReferenceEquals(item, sender))
                    continue;

                placed = true;
                var row = _row(item);
                if (_commits != commits)
                    return;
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

            _commits++;
            _diverged = false;
        }

        // Whether the event agrees with the mirror, as the rows' items before it, and with the collection after it.
        private bool Agrees(NotifyCollectionChangedEventArgs change)
        {
            var count = _mirror.Count;
            switch (change.Action)
            {
                case NotifyCollectionChangedAction.Add:
                    return change.NewItems is { } added && change.NewStartingIndex >= 0 &&
                        change.NewStartingIndex <= count && count + added.Count == _collection.Count &&
                        Holds(_collection, change.NewStartingIndex, added);

                case NotifyCollectionChangedAction.Remove:
                    return change.OldItems is { } removed && change.OldStartingIndex >= 0 &&
                        count - removed.Count == _collection.Count && Holds(_mirror, change.OldStartingIndex, removed);

                case NotifyCollectionChangedAction.Replace:
                    return change.NewItems is { } replacing && change.OldItems is { } replaced &&
                        replacing.Count == replaced.Count && change.NewStartingIndex >= 0 &&
                        change.OldStartingIndex == change.NewStartingIndex && count == _collection.Count &&
                        Holds(_mirror, change.OldStartingIndex, replaced) &&
                        Holds(_collection, change.NewStartingIndex, replacing);

                case NotifyCollectionChangedAction.Move:
                    return change.NewItems is { } moved && change.OldStartingIndex >= 0 &&
                        change.NewStartingIndex >= 0 && count == _collection.Count &&
                        Holds(_mirror, change.OldStartingIndex, moved) &&
                        Holds(_collection, change.NewStartingIndex, moved);

                default:
                    return false;
            }
        }

        // Whether the list holds the items, in their order, from the index on: the same objects, or equal values.
        private static bool Holds(IReadOnlyList<TItem> list, int index, IList items)
        {
            if (index > list.Count || items.Count > list.Count - index)
                return false;
            for (var i = 0; i < items.Count; i++)
            {
                object? item = list[index + i];
                if (typeof(TItem).IsValueType ? !Equals(item, items[i]) : !ReferenceEquals(item, items[i]))
                    return false;
            }

            return true;
        }

        // The rows of the items an Add or a Replace brings in.
        private List<TRow> MapNewItems(NotifyCollectionChangedEventArgs change)
        {
            var rows = new List<TRow>();
            if (change.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Replace)
            {
                foreach (var item in change.NewItems!)
                    rows.Add(_row((TItem)item!));
            }

            return rows;
        }

        // The batch for an event that agrees, given the rows of the items it brings in.
        private List<ListOp<TRow>> Translate(NotifyCollectionChangedEventArgs change, List<TRow> rows)
        {
            var batch = new List<ListOp<TRow>>();
            switch (change.Action)
            {
                case NotifyCollectionChangedAction.Add:
                    for (var i = 0; i < rows.Count; i++)
                        batch.Add(new ListOp<TRow>.Insert(change.NewStartingIndex + i, rows[i]));
                    break;

                case NotifyCollectionChangedAction.Remove:
                    for (var i = 0; i < change.OldItems!.Count; i++)
                        batch.Add(new ListOp<TRow>.Remove(change.OldStartingIndex));
                    break;

                case NotifyCollectionChangedAction.Replace:
                    var current = _connection.Items;
                    for (var i = 0; i < rows.Count; i++)
                        AddReplace(batch, change.NewStartingIndex + i, current[change.NewStartingIndex + i], rows[i]);
                    break;

                default:
                    // The items move as a block, to NewStartingIndex in the list they leave. Moving the first of them
                    // each time to the block's last place keeps their order when they move down the list.
                    var moved = change.NewItems!.Count;
                    for (var i = 0; i < moved; i++)
                    {
                        batch.Add(change.OldStartingIndex < change.NewStartingIndex
                            ? new ListOp<TRow>.Move(change.OldStartingIndex, change.NewStartingIndex + moved - 1)
                            : new ListOp<TRow>.Move(change.OldStartingIndex + i, change.NewStartingIndex + i));
                    }

                    break;
            }

            return batch;
        }

        // Gives the mirror the change of an event that agreed, once the rows have taken it.
        private void Mirror(NotifyCollectionChangedEventArgs change)
        {
            switch (change.Action)
            {
                case NotifyCollectionChangedAction.Add:
                    _mirror.InsertRange(change.NewStartingIndex, Items(change.NewItems!));
                    break;

                case NotifyCollectionChangedAction.Remove:
                    _mirror.RemoveRange(change.OldStartingIndex, change.OldItems!.Count);
                    break;

                case NotifyCollectionChangedAction.Replace:
                    for (var i = 0; i < change.NewItems!.Count; i++)
                        _mirror[change.NewStartingIndex + i] = (TItem)change.NewItems[i]!;
                    break;

                default:
                    _mirror.RemoveRange(change.OldStartingIndex, change.NewItems!.Count);
                    _mirror.InsertRange(change.NewStartingIndex, Items(change.NewItems));
                    break;
            }
        }

        private static TItem[] Items(IList items)
        {
            var typed = new TItem[items.Count];
            for (var i = 0; i < typed.Length; i++)
                typed[i] = (TItem)items[i]!;
            return typed;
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

        // The one way back to the collection, for an event that does not agree, one after a divergence, and recovery
        // from a failure. It takes the items the collection holds now and follows them first, whatever becomes of the
        // rows. It then maps them outside the catch below, so what the row function throws reaches the raiser as
        // itself; only the reconcile's own refusal of a row is the fault. Either throw leaves the rows as they were and
        // the connection diverged. Once the rows have taken them, the items are the mirror.
        private void Resync()
        {
            _diverged = true;
            var commits = _commits;
            List<TItem> items = [.. _collection];
            Refollow(items);
            var rows = Map(items, _row);
            if (_commits != commits)
                return;

            try
            {
                _connection.Reconcile(rows);
            }
            catch (ArgumentException notValid)
            {
                _source.Loop!.ThrowFault(RowNotValidMessage, notValid);
            }

            _mirror = items;
            _commits++;
            _diverged = false;
        }

        // Follows the items, and no others. All or nothing: if an item's handler cannot be added or removed, no item
        // is followed until the next resync.
        private void Refollow(IEnumerable<TItem> items)
        {
            // A remove that threw before was thrown then: one that throws again is not thrown again here.
            List<Exception>? again = null;
            Retry(ref again);
            Unfollow();
            try
            {
                foreach (var item in items)
                    Follow(item);
            }
            catch
            {
                // What the add threw is thrown; a remove that throws as well is let go with it.
                List<Exception>? ignored = null;
                Unfollow(ref ignored);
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
            if (places == 0 && !_stuck.Remove(notifying))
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
                Detach(notifying);
            }
        }

        // Lets every followed item go: each handler is removed whatever another's remove throws, and the set is cleared;
        // an item whose remove throws is kept to try again. The first failure is thrown after all of them.
        private void Unfollow()
        {
            List<Exception>? failures = null;
            Unfollow(ref failures);
            ThrowIfAny(failures);
        }

        private void Unfollow(ref List<Exception>? failures)
        {
            foreach (var item in _followed.Keys)
                Release(ref failures, () => Detach(item));
            _followed.Clear();
        }

        private void Detach(INotifyPropertyChanged item)
        {
            try
            {
                item.PropertyChanged -= OnItemChanged;
            }
            catch
            {
                _stuck.Add(item);
                throw;
            }
        }

        // Tries each remove that threw again; one that throws again stays to be tried later.
        private void Retry(ref List<Exception>? failures)
        {
            foreach (var item in (INotifyPropertyChanged[])[.. _stuck])
            {
                Release(ref failures, () =>
                {
                    item.PropertyChanged -= OnItemChanged;
                    _stuck.Remove(item);
                });
            }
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

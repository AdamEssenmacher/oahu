using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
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
    /// <see cref="INotifyPropertyChanged"/> and is not a value: a <see cref="INotifyPropertyChanged.PropertyChanged"/> of any property
    /// maps the item again, and a row that is not equal to the one it had replaces it, by a remove and an insert if its
    /// key changed. An item's event changes the rows of the places the item had among the items the rows came from.
    /// Each item gets a handler of its own, which knows the item, so the event's sender is not looked at: an item that
    /// forwards its event to the object it wraps, which is then the sender, still maps its own row. It adds that
    /// handler to an item as the item enters the collection or the source connects, and removes it as the last place of that item leaves the collection or the source disconnects. An event that
    /// disconnects the source still calls the handlers the source had when the event was raised; such a call changes
    /// nothing. An item that is a value, such as a struct that implements <see cref="INotifyPropertyChanged"/>, is
    /// mapped but not followed, also when <typeparamref name="TItem"/> is an interface or <see cref="object"/>: each
    /// event gives a new box of it, by which no handler could be found again. Its row changes only as the collection
    /// changes or is mapped again.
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
    /// keeps it and gets no second one. A handler counts as added from before its add is called, so one an add kept
    /// before it threw is removed again, and as removed only once its remove has returned, so none is removed twice,
    /// but for a remove whose own code ends the last subscription, which may be called a second time.
    /// Once the source has let a handler go, a call to it changes nothing, removed or not.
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
            connection => new CollectionConnection<TItem, TRow>(
                collection, notifying, row, connection, new Sections(), ready: true));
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
    /// <see cref="INotifyCollectionChanged"/>, such as a <see cref="List{T}"/>, is followed through the items its rows
    /// came from, which the source keeps for any collection: a copy of its items, their membership and order, taken as
    /// the collection is mapped. The rows, the items followed and an item's row all come from the copy, so a change
    /// made to the collection in place is seen only when the collection is mapped again: when the property is raised
    /// again, with the same collection or another, or when an item's event follows a change that failed.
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
    /// property. An old collection whose handler's remove throws as it is replaced throws to that code as well; its
    /// remove is tried again at the next event for the property, which lets go what it throws then and connects the
    /// new collection, and as the source disconnects.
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
    // collection that does not notify is followed as any other, through the connection's mirror, with no handler on
    // the collection: the event for the property resyncs, which takes the mirror again from the collection.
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
        private IReadOnlyList<TItem> _collection = [];
        private CollectionConnection<TItem, TRow> _connection = null!;

        // The sections that add or remove a handler, this connection's and its collection connections' as one, and
        // whether the owner's event came during one, by the rule at CollectionConnection.
        private readonly Sections _sections;

        // Set when the source disconnects: as for a collection's events, an owner's event raised as it does can still
        // call the handler removed then, and such a call does nothing.
        private bool _disposed;

        // Whether the owner's handler counts as attached, by the rule at CollectionConnection.
        private bool _ownerAttached;

        // Connections let go whose removes still throw, tried again as the source disconnects.
        private readonly List<CollectionConnection<TItem, TRow>> _left = [];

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
            _sections = new Sections { AnswerOwner = () => Answer(owner: true) };
            try
            {
                // Connecting adds handlers: an event it raises is owed until the handlers are on, and answered then.
                // The owner's handler goes on first, so that an owner's event raised as the collection is followed,
                // as by an item's add that sets the property, is owed and not missed.
                _sections.Depth++;
                try
                {
                    _ownerAttached = true;
                    owner.PropertyChanged += OnOwnerChanged;
                    _collection = read() ?? [];
                    _connection = Connect(_collection);
                }
                finally
                {
                    _sections.Depth--;
                }

                // The source read the property as it connected; a read that gave another collection now is followed.
                if (!_disposed)
                    Answer(owner: _sections.OwnerOwed);
            }
            catch
            {
                // Nothing stays connected when connecting throws, an owner's handler the add kept before it threw
                // included. What connecting threw is thrown; what a remove throws then is let go.
                List<Exception>? ignored = null;
                Release(ref ignored, Dispose);
                throw;
            }
        }

        // Each release runs whatever another throws: a remove accessor that throws strands nothing else.
        public void Dispose()
        {
            _disposed = true;
            List<Exception>? failures = null;
            if (_ownerAttached)
            {
                Release(ref failures, () =>
                {
                    _owner.PropertyChanged -= OnOwnerChanged;
                    _ownerAttached = false;
                });
            }

            if (_connection is not null)
                Release(ref failures, _connection.Dispose);
            foreach (var left in _left)
            {
                if (left != _connection)
                    Release(ref failures, left.Dispose);
            }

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
            if (_sections.Depth > 0)
            {
                _sections.OwnerOwed = true;
                return;
            }

            Answer(owner: true);
        }

        // Answers the owner's event, or what was owed, from the property as it is now: a collection it holds now that
        // is not the one followed is switched to, again while the switch itself owed the owner's event, and the
        // collection followed is then mapped again, which answers an owed resync too.
        private void Answer(bool owner)
        {
            while (owner)
            {
                _sections.OwnerOwed = false;
                var collection = _read() ?? [];

                // A connection that could not be made, or let go, left the disposed one: the collection is connected
                // again, even the same.
                if (ReferenceEquals(collection, _collection) && !_connection.IsDisposed)
                    break;

                _sections.Depth++;
                try
                {
                    Switch(collection);
                }
                finally
                {
                    _sections.Depth--;
                }

                // An add's code that ended the last subscription abandoned the switch: nothing is mapped.
                if (_disposed)
                    return;
                owner = _sections.OwnerOwed;
            }

            _sections.OwnerOwed = false;
            _connection.MapAgain();
        }

        // The old collection and its items are let go first, so nothing they raise from now on changes the rows. What
        // the first remove throws goes to the raiser, and the disposed connection stays. At a later event, its removes
        // that threw are tried again, and what they throw is let go, as at a resync: the new collection is connected,
        // and a connection that still holds a handler is kept to try at disconnect.
        private void Switch(IReadOnlyList<TItem> collection)
        {
            if (_connection.IsDisposed)
            {
                List<Exception>? again = null;
                Release(ref again, _connection.Dispose);
                if (_connection.HoldsHandlers && !_left.Contains(_connection))
                    _left.Add(_connection);
            }
            else
            {
                _connection.Dispose();
            }

            // The incoming connection is kept here until the switch is known not to be abandoned: an add's code that
            // ended the last subscription as it connected disposed this property connection, which could not see it.
            var incoming = Connect(collection);
            if (_disposed)
            {
                List<Exception>? ignored = null;
                Release(ref ignored, incoming.Dispose);
                return;
            }

            _collection = collection;
            _connection = incoming;
        }

        // A collection that does not notify gets no handler: only its mirror, and its items' events, follow it. The
        // rows are another collection's until MapAgain, which every Connect is followed by.
        private CollectionConnection<TItem, TRow> Connect(IReadOnlyList<TItem> collection) =>
            new(collection, collection as INotifyCollectionChanged, _row, _link, _sections, ready: false);
    }

    // The handlers on a collection and its items while a source made with FromCollection has an observer.
    //
    // The handlers' rule, for every handler a keyed list over a collection adds, the owner's PropertyChanged, the
    // collection's CollectionChanged and each item's PropertyChanged: a handler counts as attached from before its add
    // is called, so an add that keeps the handler and then throws leaves it attached, and it is removed, and tried
    // again, as any other. It counts as detached only once its remove has returned. A remove that throws leaves it
    // attached, and it is tried again at the next change that maps the collection again (the next event for the
    // property, for the collection's handler) and as the source disconnects; one that has returned is never made
    // again. Whether a call to a handler does anything is a separate matter: once the connection is disposed, a call
    // does nothing, attached or not. An item that is a value, even one that implements INotifyPropertyChanged, gets no
    // handler: each event gives a new box of it, which no handler could be found by again. Each followed item gets a
    // handler of its own, which knows the item it was added to, and that very handler is removed: the event's sender
    // is never used to find the item, so an item that forwards another's event, with that other as the sender, maps
    // its own row. It costs one delegate for each followed item.
    //
    // An add or a remove runs the owner's, the collection's or the item's own code, which can change it and raise any
    // of the three events at once, even call the handler it is given. So while any section that adds or removes a
    // handler is open (a connection's follow as it is made, an event's follow of its new items and unfollow of its old
    // ones, a resync's follow of the collection again with its retries, a property connection's switch from one
    // collection to another, and its connect, which adds the owner's handler), none of the three events is acted on:
    // it is only owed. A property connection's sections and those of the collection connections it makes share one
    // depth (Sections), so they nest as one. A collection connection made for a property also owes its events until
    // its first MapAgain, as its rows are another collection's until then. When the outermost section ends, what is
    // owed is answered once, from the state then, and a change that was mapping rows gives way to it: an owed owner's
    // event reads the property again, switches to the collection it gives if that is another, letting the one it
    // supersedes go with its handlers, and does so again while a switch owed the owner's event again; then, or if
    // only an item's or the collection's event was owed, the collection followed is mapped again once. A resync
    // follows the collection again by difference: a handler already on an item stays on it, and is never removed and
    // added again, so an item that calls each new handler is called once. It follows the collection again if an event
    // was owed while it followed it. The property connection adds the owner's handler first as it connects, so an
    // owner's event raised as the collection is followed is owed, not missed. An add's or a remove's code that ends the
    // last subscription disposes the connections at once: a switch lets the incoming connection go with its handlers,
    // and nothing owed is answered or mapped. What holds then is the end state, that no handler is left once the calls
    // under way have returned, and not how many adds and removes are called: a switch may still follow the incoming
    // collection and unfollow it straight after, and the remove whose code ended the subscription may be called again
    // by the disposal it caused, as the entry is dropped only after the remove returns. An add that ends the
    // subscription before it stores the handler is the one case that leaves a handler: the disposal's remove finds
    // nothing, the add stores it after, and it changes nothing, as its connection is disposed.
    //
    // The invariant: while the connection is not diverged, the mirror, the rows and the followed items describe the
    // same items in the same order. The mirror is the items the committed rows came from, the row at each index being
    // the row of the mirror's item there, and the followed items are the mirror's, each counted once for each of its
    // places. An event is translated only when it agrees with the mirror and with the collection: the old items it
    // reports are in the mirror at the positions it gives, by reference, the new ones are in the collection at theirs,
    // and it leaves as many items as the collection has. The mirror then takes the event's change once the rows have
    // taken it. An item's event finds the item's places in the mirror. Any other event, and every event after a
    // divergence, is one resync, which takes the items the collection holds then, follows them, maps them and
    // reconciles the rows to them, and makes them the mirror: the followed items are taken again from them then, by
    // difference, never counted on.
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
        private readonly INotifyCollectionChanged? _notifying;
        private readonly Func<TItem, TRow> _row;
        // The source's connection, which changes the rows, and ignores a change once the source has disconnected.
        private readonly KeyedListSource<TRow>.Connection _connection;
        private readonly KeyedListSource<TRow> _source;

        // Each followed item, by reference, with the handler added to it and how many places of the mirror hold it.
        private readonly Dictionary<INotifyPropertyChanged, Follower> _followed = new(ReferenceEqualityComparer.Instance);

        // Each item whose handler's remove threw, so the handler may still be on it, with that handler. Its remove is
        // tried again before the items are followed again and at disposal; an item followed again while it is here
        // keeps that handler rather than getting a second one.
        private readonly Dictionary<INotifyPropertyChanged, PropertyChangedEventHandler> _stuck =
            new(ReferenceEqualityComparer.Instance);

        // The items the committed rows came from, in their order.
        private List<TItem> _mirror;

        // Counts the commits, so a change whose row function raised an event that committed gives way to it. A change
        // whose row function disposed this connection, as by raising the owner's event with another collection, stops
        // too: the source's connection is the new one's now.
        private int _commits;

        // Set while the rows may not be those of the collection: after a change that failed, they are mapped again.
        private bool _diverged;

        // Set when the source disconnects. An event that was being raised as it did can still call a handler removed
        // then, as an event calls the handlers it had when it was raised: such a call does nothing. Its connection is
        // dead and would ignore a change, but the call would still follow the event's new items, adding handlers that
        // nothing removes; the source may since have connected again by another connection, which follows them itself.
        private bool _disposed;

        // Whether the collection's handler counts as attached, by the rule above.
        private bool _attached;

        // The sections that add or remove handlers, shared with the property connection that made this one, if any, so
        // its sections and this one's nest as one; and whether an item's or the collection's event came during one, or
        // before the rows were this collection's, and was not acted on, by the rule above.
        private readonly Sections _sections;
        private bool _owed;

        // Set once the rows are those of this connection's collection: at once for a source over the collection, which
        // reconciled its rows to it just before it connects, and at the first MapAgain for one made for a property.
        private bool _ready;

        public CollectionConnection(
            IReadOnlyList<TItem> collection, INotifyCollectionChanged? notifying, Func<TItem, TRow> row,
            KeyedListSource<TRow>.Connection connection, Sections sections, bool ready)
        {
            _sections = sections;
            _collection = collection;
            _notifying = notifying;
            _row = row;
            _connection = connection;
            _source = connection.Source;
            _mirror = [.. collection];
            _ready = ready;

            try
            {
                _sections.Depth++;
                try
                {
                    // A collection that does not tell of its changes is followed through its mirror, which only a
                    // resync takes again: only its items' events are heard.
                    if (notifying is not null)
                    {
                        _attached = true;
                        notifying.CollectionChanged += OnCollectionChanged;
                    }

                    foreach (var item in _mirror)
                        Follow(item);
                }
                finally
                {
                    _sections.Depth--;
                }

                // A connection made for a property is mapped by it once its own section ends.
                if (_sections.Depth == 0 && _ready)
                    GiveWayToOwed();
            }
            catch
            {
                // A handler that cannot be added: nothing stays connected, so a later subscribe connects once, and the
                // handler the add kept, if it did, does nothing. What the add threw is thrown; a remove's is let go.
                List<Exception>? ignored = null;
                Release(ref ignored, Dispose);
                throw;
            }
        }

        public bool IsDisposed => _disposed;

        // Whether a handler may still be on the collection or an item, as after a remove that threw.
        public bool HoldsHandlers => _attached || _stuck.Count > 0 || _followed.Count > 0;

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
        // A later dispose, as a property connection makes at its next event, removes again only the handlers whose
        // remove threw: one that returned is never removed twice.
        public void Dispose()
        {
            _disposed = true;
            List<Exception>? failures = null;
            if (_attached && _notifying is { } notifying)
            {
                Release(ref failures, () =>
                {
                    notifying.CollectionChanged -= OnCollectionChanged;
                    _attached = false;
                });
            }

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
            if (Defer(diverged))
                return;
            if (diverged || _owed || !Agrees(change))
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
                if (_commits != commits || _disposed)
                    return;
                if (change.Action != NotifyCollectionChangedAction.Move)
                {
                    _sections.Depth++;
                    try
                    {
                        Unfollow(change.OldItems);
                        Follow(change.NewItems);
                    }
                    finally
                    {
                        _sections.Depth--;
                    }

                    // An add's code can end the last subscription, which disposes the connection.
                    if (_disposed)
                        return;
                }
            }
            catch
            {
                if (!_disposed)
                    Refollow([.. _collection]);
                throw;
            }

            // An event during the adds and removes was owed: these rows were mapped before it, and give way.
            if (GiveWayToOwed())
                return;

            if (!TryApply(Translate(change, rows)))
            {
                Resync();
                return;
            }

            Mirror(change);
            _commits++;
            _diverged = false;
        }

        // The item is the one the handler was added to; the event's sender is not looked at.
        private void OnItemChanged(INotifyPropertyChanged changed)
        {
            if (_disposed)
                return;

            var diverged = _diverged;
            _diverged = true;
            _source.CheckThread(ItemOffThreadMessage);
            if (Defer(diverged))
                return;
            if (diverged || _owed)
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
                if (!ReferenceEquals(item, changed))
                    continue;

                placed = true;
                var row = _row(item);
                if (_commits != commits || _disposed)
                    return;
                if (EqualityComparer<TRow>.Default.Equals(row, rows[index]))
                    continue;
                AddReplace(batch, index, rows[index], row);
            }

            // An item in no place is one the collection let go as the event was raised, which still called the
            // handler it had: nothing changes. A batch that does not apply maps the collection again.
            if (!placed)
            {
                _diverged = false;
                return;
            }

            if (!TryApply(batch))
            {
                Resync();
                return;
            }

            _commits++;
            _diverged = false;
        }

        // An event while handlers are added or removed, or before the rows are this collection's, is owed, as the rule
        // above says, and leaves the connection as it was.
        private bool Defer(bool diverged)
        {
            if (_sections.Depth == 0 && _ready)
                return false;
            _owed = true;
            _diverged = diverged;
            return true;
        }

        // Once the outermost section has ended, answers what was owed during it, once and from the state now: the
        // owner's event by the property connection, which reads the property again and maps the collection it then
        // follows, or else a resync. Says whether anything was owed, so that a change in progress gives way.
        private bool GiveWayToOwed()
        {
            if (_sections.OwnerOwed)
            {
                _sections.AnswerOwner!();
                return true;
            }

            if (!_owed)
                return false;
            Resync();
            return true;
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
            _ready = true;
            var commits = _commits;

            // An event owed while following is read by the map below, except a change of the collection, whose items
            // are then taken and followed again; a second pass adds and removes nothing for items that did not change.
            List<TItem> items;
            do
            {
                _owed = false;
                items = [.. _collection];
                Refollow(items);
                if (_disposed)
                    return;

                // The owner's event owed while following may have given another collection: it is answered instead.
                if (_sections.OwnerOwed)
                {
                    _sections.AnswerOwner!();
                    return;
                }
            }
            while (_owed);

            var rows = Map(items, _row);
            if (_commits != commits || _disposed)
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

        // Follows the items, and no others, by difference: an item followed already keeps its handler, and only
        // the items the list no longer holds are let go and the new ones followed. All or nothing: if an item's
        // handler cannot be added or removed, no item is followed until the next resync.
        private void Refollow(List<TItem> items)
        {
            _sections.Depth++;
            try
            {
                // A remove that threw before was thrown then: one that throws again is not thrown again here.
                List<Exception>? again = null;
                Retry(ref again);

                var places = new Dictionary<INotifyPropertyChanged, int>(ReferenceEqualityComparer.Instance);
                foreach (var item in items)
                {
                    if (Followable(item, out var notifying))
                        places[notifying] = places.GetValueOrDefault(notifying) + 1;
                }

                List<Exception>? failures = null;
                foreach (var (item, follower) in (KeyValuePair<INotifyPropertyChanged, Follower>[])[.. _followed])
                {
                    if (!follower.Refused && places.TryGetValue(item, out var count))
                    {
                        follower.Places = count;
                        continue;
                    }

                    _followed.Remove(item);
                    Release(ref failures, () => Detach(item, follower.Handler));
                }

                if (failures is not null)
                {
                    Unfollow(ref again);
                    ThrowIfAny(failures);
                }

                foreach (var (item, count) in places)
                {
                    // An add's code, as the owner's event, can dispose the connection: it adds nothing more then.
                    if (_disposed)
                        return;
                    if (_followed.ContainsKey(item))
                        continue;
                    Follow(item);
                    if (_followed.TryGetValue(item, out var follower))
                        follower.Places = count;
                }
            }
            catch
            {
                // What the add or remove threw is thrown; a remove that throws as well is let go with it.
                List<Exception>? ignored = null;
                Unfollow(ref ignored);
                throw;
            }
            finally
            {
                _sections.Depth--;
            }
        }

        private void Follow(IList? items)
        {
            if (items is null)
                return;
            foreach (var item in items)
            {
                if (_disposed)
                    return;
                Follow(item);
            }
        }

        // An item that is a value is mapped but not followed, as the rule above says. Whether it is one is known from
        // TItem, unless TItem is an interface or object, when the item says.
        private static bool Followable(object? item, [NotNullWhen(true)] out INotifyPropertyChanged? notifying)
        {
            notifying = item as INotifyPropertyChanged;
            return !typeof(TItem).IsValueType && notifying is not null && !notifying.GetType().IsValueType;
        }

        private void Follow(object? item)
        {
            // A connection disposed by an add's code, as by the owner's event, adds nothing more.
            if (_disposed || !Followable(item, out var notifying))
                return;

            if (_followed.TryGetValue(notifying, out var follower))
            {
                follower.Places++;
                return;
            }

            // Counted as added before its add, by the rule above. An item whose handler's remove threw keeps it.
            var adopted = _stuck.Remove(notifying, out var handler);
            handler ??= (_, _) => OnItemChanged(notifying);
            var added = new Follower(handler);
            _followed[notifying] = added;
            if (adopted)
                return;
            try
            {
                notifying.PropertyChanged += handler;
            }
            catch
            {
                added.Refused = true;
                throw;
            }
        }

        private void Unfollow(IList? items)
        {
            if (items is null)
                return;
            foreach (var item in items)
            {
                if (item is not INotifyPropertyChanged notifying || !_followed.TryGetValue(notifying, out var follower))
                    continue;

                if (follower.Places > 1)
                {
                    follower.Places--;
                    continue;
                }

                _followed.Remove(notifying);
                Detach(notifying, follower.Handler);
            }
        }

        // Lets every followed item go: each handler is removed whatever another's remove throws, and the set is cleared;
        // an item whose remove throws is kept to try again.
        private void Unfollow(ref List<Exception>? failures)
        {
            foreach (var (item, follower) in _followed)
                Release(ref failures, () => Detach(item, follower.Handler));
            _followed.Clear();
        }

        // Removes the very handler that was added to the item.
        private void Detach(INotifyPropertyChanged item, PropertyChangedEventHandler handler)
        {
            try
            {
                item.PropertyChanged -= handler;
            }
            catch
            {
                _stuck[item] = handler;
                throw;
            }
        }

        // Tries each remove that threw again; one that throws again stays to be tried later.
        private void Retry(ref List<Exception>? failures)
        {
            foreach (var (item, handler) in (KeyValuePair<INotifyPropertyChanged, PropertyChangedEventHandler>[])[.. _stuck])
            {
                Release(ref failures, () =>
                {
                    item.PropertyChanged -= handler;
                    _stuck.Remove(item);
                });
            }
        }
    }

    // The sections that add or remove a handler, by the rule at CollectionConnection, shared by a property connection
    // and the collection connections it makes: how deep they are, whether the owner's event came during one, and what
    // answers it.
    private sealed class Sections
    {
        public int Depth { get; set; }

        public bool OwnerOwed { get; set; }

        public Action? AnswerOwner { get; init; }
    }

    // The handler added to a followed item, which knows the item, and how many places of the mirror hold the item.
    private sealed class Follower(PropertyChangedEventHandler handler)
    {
        public PropertyChangedEventHandler Handler { get; } = handler;

        public int Places { get; set; } = 1;

        // Set when the add threw: the handler may or may not be on the item, so a resync removes it and adds it again.
        public bool Refused { get; set; }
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

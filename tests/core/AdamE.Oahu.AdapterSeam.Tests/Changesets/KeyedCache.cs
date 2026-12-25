namespace AdamE.Oahu.AdapterSeam.Tests.Changesets;

/// <summary>Why a row of a change set changed.</summary>
public enum ChangeReason
{
    Add,
    Update,
    Remove,
}

/// <summary>One change of a change set: a row, why it changed, and its index then.</summary>
public sealed record Change<T>(ChangeReason Reason, T Item, int Index);

/// <summary>
/// A stand-in for a keyed cache of a change-set library: rows in order, one for each key, whose changes it sends as
/// change sets, a batch of changes for each edit. A new connection receives the rows it holds as one change set of
/// adds first, as such a cache's connect does. It sends on the thread that edits it.
/// </summary>
public sealed class KeyedCache<T>
    where T : IOahuKeyed
{
    private readonly Lock _gate = new();
    private readonly List<T> _items = [];
    private readonly List<IObserver<IReadOnlyList<Change<T>>>> _connections = [];

    public IReadOnlyList<T> Items
    {
        get
        {
            lock (_gate)
                return [.. _items];
        }
    }

    /// <summary>How many connections are open now.</summary>
    public int ConnectionCount
    {
        get
        {
            lock (_gate)
                return _connections.Count;
        }
    }

    /// <summary>Adds the rows whose keys it lacks and updates the others, as one change set.</summary>
    public void AddOrUpdate(params T[] rows)
    {
        var changes = new List<Change<T>>();
        lock (_gate)
        {
            foreach (var row in rows)
            {
                var index = _items.FindIndex(item => item.Key == row.Key);
                if (index < 0)
                {
                    _items.Add(row);
                    changes.Add(new(ChangeReason.Add, row, _items.Count - 1));
                }
                else
                {
                    _items[index] = row;
                    changes.Add(new(ChangeReason.Update, row, index));
                }
            }
        }

        Send(changes);
    }

    public void Remove(string key)
    {
        var changes = new List<Change<T>>();
        lock (_gate)
        {
            var index = _items.FindIndex(item => item.Key == key);
            if (index >= 0)
            {
                changes.Add(new(ChangeReason.Remove, _items[index], index));
                _items.RemoveAt(index);
            }
        }

        Send(changes);
    }

    /// <summary>Ends every open connection with an error, on the calling thread.</summary>
    public void Fail(Exception error)
    {
        IObserver<IReadOnlyList<Change<T>>>[] connections;
        lock (_gate)
        {
            connections = [.. _connections];
            _connections.Clear();
        }

        foreach (var connection in connections)
            connection.OnError(error);
    }

    public IObservable<IReadOnlyList<Change<T>>> Connect() => new Connection(this);

    private void Send(List<Change<T>> changes)
    {
        if (changes.Count == 0)
            return;

        IObserver<IReadOnlyList<Change<T>>>[] connections;
        lock (_gate)
            connections = [.. _connections];
        foreach (var connection in connections)
            connection.OnNext(changes);
    }

    private sealed class Connection(KeyedCache<T> cache) : IObservable<IReadOnlyList<Change<T>>>
    {
        public IDisposable Subscribe(IObserver<IReadOnlyList<Change<T>>> observer)
        {
            List<Change<T>> initial;
            lock (cache._gate)
            {
                cache._connections.Add(observer);
                initial = [.. cache._items.Select((item, index) => new Change<T>(ChangeReason.Add, item, index))];
            }

            if (initial.Count > 0)
                observer.OnNext(initial);
            return new Disconnect(cache, observer);
        }
    }

    private sealed class Disconnect(KeyedCache<T> cache, IObserver<IReadOnlyList<Change<T>>> observer) : IDisposable
    {
        public void Dispose()
        {
            lock (cache._gate)
                cache._connections.Remove(observer);
        }
    }
}

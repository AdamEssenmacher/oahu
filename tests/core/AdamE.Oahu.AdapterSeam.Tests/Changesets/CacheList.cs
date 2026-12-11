namespace AdamE.Oahu.AdapterSeam.Tests.Changesets;

/// <summary>
/// A change-set adapter, as a package of its own would write it: a keyed cache seen as a keyed list. It holds its own
/// list, a <see cref="KeyedListSource{T}"/>, and applies each change set the cache sends to it as one batch, so the
/// source's checks, delivery, replay and thread rules are the adapter's. It connects to the cache only while it has
/// an observer, counting the subscriptions it hands out, and brings its list up to date as it connects.
/// </summary>
public sealed class CacheList<T> : IOahuKeyedList<T>
    where T : IOahuKeyed
{
    private readonly KeyedCache<T> _cache;
    private readonly KeyedListSource<T> _source = new();
    private IDisposable? _connection;
    private int _observers;

    public CacheList(KeyedCache<T> cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        _cache = cache;
    }

    /// <summary>The source's rows while connected, and the cache's own otherwise, which no change set updates.</summary>
    public IReadOnlyList<T> Items => _connection is null ? _cache.Items : _source.Items;

    public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<T>>> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);

        var connects = _connection is null;
        if (connects)
        {
            // The cache replays its rows as adds as it connects. With no observer the source queues nothing, so
            // starting from an empty list is not seen by anyone.
            _source.Reconcile([]);
            _connection = _cache.Connect().Subscribe(new Applier(_source));
        }

        IDisposable subscription;
        try
        {
            subscription = _source.Subscribe(observer);
        }
        catch
        {
            if (connects)
                Disconnect();
            throw;
        }

        _observers++;
        return new Subscription(this, subscription);
    }

    private void Disconnect()
    {
        var connection = _connection;
        _connection = null;
        connection?.Dispose();
    }

    private sealed class Applier(KeyedListSource<T> source) : IObserver<IReadOnlyList<Change<T>>>
    {
        public void OnNext(IReadOnlyList<Change<T>> changes)
        {
            var batch = new ListOp<T>[changes.Count];
            for (var i = 0; i < changes.Count; i++)
            {
                var change = changes[i];
                batch[i] = change.Reason switch
                {
                    ChangeReason.Add => new ListOp<T>.Insert(change.Index, change.Item),
                    ChangeReason.Update => new ListOp<T>.Replace(change.Index, change.Item),
                    _ => new ListOp<T>.Remove(change.Index),
                };
            }

            // On another thread than the source's loop this is a fault, as any change of a bound source there is.
            source.Apply(batch);
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }

    private sealed class Subscription(CacheList<T> list, IDisposable inner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            // The source checks the thread first: a dispose on another thread is a fault and changes nothing here.
            inner.Dispose();
            if (_disposed)
                return;

            _disposed = true;
            if (--list._observers == 0)
                list.Disconnect();
        }
    }
}

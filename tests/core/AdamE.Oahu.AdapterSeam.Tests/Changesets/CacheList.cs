namespace AdamE.Oahu.AdapterSeam.Tests.Changesets;

/// <summary>
/// A change-set adapter, as a package of its own would write it: a keyed cache seen as a keyed list. It is a
/// <see cref="KeyedListSource{T}"/> made with <see cref="KeyedListSource{T}.FromConnection"/>, which connects to the
/// cache only while the list has an observer and applies each change set the cache sends to it as one batch, through
/// the connection it is given, so the source's checks, delivery, replay and thread rules are the adapter's, and a
/// screen checks its loop. An error that ends the connection is a fault, reported through the source.
/// </summary>
public static class CacheList
{
    public static KeyedListSource<T> From<T>(KeyedCache<T> cache)
        where T : IOahuKeyed
    {
        ArgumentNullException.ThrowIfNull(cache);
        KeyedListSource<T> list = null!;
        list = KeyedListSource<T>.FromConnection(
            () => cache.Items,
            connection =>
            {
                // The cache replays its rows as adds as it connects. The source has no observer yet and queues
                // nothing, so clearing what it read first is not seen by anyone, and the replay gives the rows.
                connection.Reconcile([]);
                return cache.Connect().Subscribe(new Applier<T>(connection, list));
            });
        return list;
    }

    private sealed class Applier<T>(KeyedListSource<T>.Connection connection, KeyedListSource<T> list)
        : IObserver<IReadOnlyList<Change<T>>>
        where T : IOahuKeyed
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

            // On another thread than the source's loop this is a fault, as any change of a bound source there is. Once
            // the source has disconnected, it changes nothing.
            connection.Apply(batch);
        }

        public void OnCompleted()
        {
        }

        // The cache sends no more changes, and the list would keep its rows for good. On any thread.
        public void OnError(Exception error) => list.ReportFault(error);
    }
}

using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.WinUI;

// Each UI thread owns its registry. IDs are process-wide, so a second dispatcher cannot resolve
// a stale ID to a different screen.
internal sealed class MountRegistry(WinUIThreadHost host)
{
    private static long s_lastId;
    private readonly Dictionary<long, object> _open = [];

    internal OahuMount Mount<T>(Func<OahuScope, T> factory) where T : class
    {
        var owner = new OahuScopeOwner();
        T model;
        try
        {
            model = owner.Build(factory);
        }
        catch
        {
            DisposeAfterFailure<T>(owner);
            throw;
        }
        return Mount(model, owner);
    }

    internal OahuMount Mount<T>(T model, IDisposable? owned) where T : class
    {
        OahuScreen<Entry<T>> screen;
        try
        {
            var exporter = OahuExporter.Create(model);
            try
            {
                var entry = new Entry<T>(host, model, exporter.ContractName, exporter.ContractHash, owned);
                screen = exporter.CreateOwnedScreen(entry, static _ => { }, entry);
            }
            catch
            {
                exporter.Dispose();
                throw;
            }
        }
        catch
        {
            DisposeAfterFailure<T>(owned);
            throw;
        }

        // The core now owns the entry. It withdraws the ID at the close request, even if teardown waits.
        try
        {
            return screen.RegisterMount(entry =>
            {
                long id = Interlocked.Increment(ref s_lastId);
                _open.Add(id, entry);
                return id;
            }, id => _open.Remove(id));
        }
        catch
        {
            screen.Dispose();
            throw;
        }
    }

    internal OahuScreenLease<T>? Resolve<T>(long id) where T : class =>
        _open.TryGetValue(id, out var entry) && entry is Entry<T> match ? match.Acquire() : null;

    private void DisposeAfterFailure<T>(IDisposable? owned)
    {
        try
        {
            owned?.Dispose();
        }
        catch (Exception failure)
        {
            var name = typeof(T).Name;
            if (name.Length > 1 && name[0] == 'I' && char.IsAsciiLetterUpper(name[1]))
                name = name[1..];
            host.ReportCleanupFailure(new OahuFailure(failure, name, null));
        }
    }

    // The core tracks and traces this screen. WinUI reads the contract directly and needs no wire sink.
    private sealed class Entry<T>(WinUIThreadHost host, T model, string name, ulong hash, IDisposable? owned)
        : IOahuScreenProvider<Entry<T>>, IDisposable where T : class
    {
        private int _views;
        private bool _closed;

        public ulong ContractHash => hash;
        Entry<T> IOahuScreenProvider<Entry<T>>.CreateScreen(OahuExporter exporter) => this;

        internal OahuScreenLease<T> Acquire()
        {
            _views++;
            return new OahuScreenLease<T>(model, Release);
        }

        // The core calls this once, after exporter disposal. Immediate failures go in its teardown report.
        public void Dispose()
        {
            _closed = true;
            if (_views == 0) owned?.Dispose();
        }

        private void Release()
        {
            if (--_views != 0 || !_closed) return;
            try
            {
                owned?.Dispose();
            }
            catch (Exception failure)
            {
                // The core has already reported the close.
                host.ReportCleanupFailure(new OahuFailure(
                    new AggregateException("Closing the hosted screen failed.", failure), name, null));
            }
        }
    }
}

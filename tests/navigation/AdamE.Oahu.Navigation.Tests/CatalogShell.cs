using System.Text;

namespace AdamE.Oahu.Navigation.Tests;

// All types in this project belong to the consumer. Only the snapshot and the callbacks cross the shell contract.
internal sealed record Entry(string Key, long? MountId);
internal sealed record PathSnapshot(long Revision, OahuList<Entry> Entries, OahuList<string> GuardedKeys);
internal sealed record PopObservation(long Revision, OahuList<string> RemainingKeys);

[OahuContract]
internal interface IAppShell
{
    IOahuState<PathSnapshot> Path { get; }
    void ObservedPop(PopObservation observation);
    void RequestBack(long revision);
}

[OahuContract]
internal interface ICatalogPage
{
    IOahuState<string> Title { get; }
}

// Persist visits, never registrations. Two visits to the same product have different keys.
internal sealed record Visit(string Key, string Destination, bool HasEdits = false);

internal sealed class CatalogShell : IAppShell, IDisposable
{
    private sealed class Page(string title) : ICatalogPage
    {
        public IOahuState<string> Title { get; } = new StateSource<string>(title);
    }

    private sealed record Screen(Page Model, OahuMount Mount);

    private readonly Func<ICatalogPage, OahuMount> _mount;
    private readonly StateSource<PathSnapshot> _path;
    // A surface can miss the path which retired a key. Keep its destination for this shell's lifetime.
    private readonly Dictionary<string, string> _destinations = new(StringComparer.Ordinal);
    private Visit[] _visits = [];
    private Dictionary<string, Screen> _screens = [];
    private Dictionary<string, Screen>? _preparing;
    private bool _replaceMounts;
    private bool _repairPop;
    private bool _disposed;

    public CatalogShell(Func<ICatalogPage, OahuMount> mount, params Visit[] restored)
    {
        _mount = mount;
        _path = new StateSource<PathSnapshot>(new PathSnapshot(0, [], []));
        Show(restored.Length == 0 ? [new Visit("a", "Catalog")] : restored);
    }

    public IOahuState<PathSnapshot> Path => _path;
    public Visit[] Save() => [.. _visits];

    public void RequestBack(long revision)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (revision == Path.Current.Revision && _visits.Length > 1 && !_visits[^1].HasEdits)
            Show(_visits[..^1]);
    }

    public void ObservedPop(PopObservation observation)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var keys = observation.RemainingKeys;
        var accepted = observation.Revision == Path.Current.Revision &&
            keys.Count > 0 && keys.Count < _visits.Length &&
            keys.SequenceEqual(_visits.Take(keys.Count).Select(visit => visit.Key)) &&
            !_visits.Skip(keys.Count).Any(visit => visit.HasEdits);

        // A real pop is a new request. A stale or guarded one only needs the next publication,
        // which may already be in preparation for a different path.
        _repairPop = true;
        if (accepted || !ReferenceEquals(_preparing, _screens))
            Show(accepted ? _visits[..keys.Count] : _visits);
    }

    public void Reattach()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Keep this obligation through failed attempts. A mount in progress will restart on the new surface.
        _replaceMounts = true;
        if (!ReferenceEquals(_preparing, _screens))
            Show(_visits);
    }

    // Ordinary string fields can carry lossy text. Visit identities must survive the wire exactly.
    private static bool IsVisitKey(string key)
    {
        if (string.IsNullOrEmpty(key) || key.Contains('\0'))
            return false;
        for (var i = 0; i < key.Length;)
        {
            if (!Rune.TryGetRuneAt(key, i, out var rune))
                return false;
            i += rune.Utf16SequenceLength;
        }

        return true;
    }

    public void Show(params Visit[] visits)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (visits.Length == 0 || visits.Any(visit => !IsVisitKey(visit.Key)) ||
            visits.DistinctBy(visit => visit.Key).Count() != visits.Length)
            throw new ArgumentException("Supply a root and distinct nonempty visit keys that round-trip.", nameof(visits));

        if (visits.Any(visit => _destinations.TryGetValue(visit.Key, out var destination) &&
            destination != visit.Destination))
            throw new ArgumentException("A different destination needs a new visit key.", nameof(visits));

        var previous = _screens;
        var outer = _preparing;
        _preparing = previous;
        try
        {
            // A newer navigation can commit during a mount. Retry only if reattachment invalidated
            // this attempt and no newer navigation took its place.
            while (!_disposed && ReferenceEquals(previous, _screens))
            {
                var next = Prepare(visits, previous, _replaceMounts);
                if (next is null)
                    continue;

                foreach (var visit in visits)
                    _destinations.TryAdd(visit.Key, visit.Destination);
                _screens = next;
                _visits = [.. visits];
                _replaceMounts = false;
                _repairPop = false;
                Publish();
                foreach (var (key, screen) in previous)
                    if (!ReferenceEquals(screen, next.GetValueOrDefault(key)))
                        screen.Mount.Dispose();
                return;
            }
        }
        finally
        {
            _preparing = outer;
            // A failed request still owes a repair if the native surface has already popped.
            if (_repairPop && !_disposed && !ReferenceEquals(outer, _screens))
            {
                _repairPop = false;
                Publish();
            }
        }
    }

    private Dictionary<string, Screen>? Prepare(Visit[] visits, Dictionary<string, Screen> previous, bool reattach)
    {
        var next = new Dictionary<string, Screen>();
        var created = new List<OahuMount>();
        var prepared = false;
        try
        {
            foreach (var visit in visits)
            {
                previous.TryGetValue(visit.Key, out var retained);
                if (!reattach && retained?.Mount.State == OahuMountState.Open)
                {
                    next.Add(visit.Key, retained);
                    continue;
                }

                // The visit owns its model across reattachment and registration loss.
                var model = retained?.Model ?? new Page(visit.Destination);
                var mount = _mount(model);
                created.Add(mount);
                if (_disposed || !ReferenceEquals(previous, _screens) || reattach != _replaceMounts)
                    return null;
                next.Add(visit.Key, new Screen(model, mount));
            }

            // A later factory call could have retired an earlier registration.
            if (next.Values.Any(screen => screen.Mount.State != OahuMountState.Open))
                throw new InvalidOperationException("A screen closed while preparing the path.");
            prepared = true;
            return next;
        }
        finally
        {
            if (!prepared)
                foreach (var screen in created)
                    screen.Dispose();
        }
    }

    private void Publish() => _path.Set(new PathSnapshot(
        Path.Current.Revision + 1,
        [.. _visits.Select(visit =>
        {
            var mount = _screens[visit.Key].Mount;
            return new Entry(visit.Key, !_replaceMounts && mount.State == OahuMountState.Open ? mount.Id : null);
        })],
        [.. _visits.Where(visit => visit.HasEdits).Select(visit => visit.Key)]));

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        foreach (var screen in _screens.Values)
            screen.Mount.Dispose();
        _screens.Clear();
        _destinations.Clear();
    }
}

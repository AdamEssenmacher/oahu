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

    // A factory can synchronously replace the surface on every call. Do not spin on the UI thread.
    private const int MaxMountAttempts = 100;

    private readonly Func<ICatalogPage, OahuMount> _mount;
    private readonly StateSource<PathSnapshot> _path;
    // A surface can miss the path which retired a key. Keep its destination for this shell's lifetime.
    private readonly Dictionary<string, string> _destinations = new(StringComparer.Ordinal);
    private Visit[] _visits = [];
    private Dictionary<string, Screen> _screens = [];
    private Visit[]? _pending;
    private object? _replacement;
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
        if (revision == Path.Current.Revision && _visits.Length > 1 && PopTarget(_visits.Length - 1) is { } target)
            Show(target);
    }

    // A native action names a prefix of the committed path. A mount callback can arrive while
    // Show is adding guards. Preserve those by visit key, even if the pending path reordered them.
    private Visit[]? PopTarget(int count)
    {
        if (_visits.Skip(count).Any(visit => visit.HasEdits))
            return null;

        var target = _visits[..count];
        if (_pending is null)
            return target;

        var edited = _pending.Where(visit => visit.HasEdits).ToDictionary(visit => visit.Key, StringComparer.Ordinal);
        for (var i = 0; i < target.Length; i++)
            if (edited.Remove(target[i].Key, out var guarded))
                target[i] = guarded;

        return edited.Count == 0 ? target : null;
    }

    public void ObservedPop(PopObservation observation)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var keys = observation.RemainingKeys;
        var matches = observation.Revision == Path.Current.Revision &&
            keys.Count > 0 && keys.Count < _visits.Length &&
            keys.SequenceEqual(_visits.Take(keys.Count).Select(visit => visit.Key));
        var target = matches ? PopTarget(keys.Count) : null;

        // A real pop is a new request. A stale or guarded one only needs the next publication,
        // which may already be in preparation for a different path.
        _repairPop = true;
        if (target is not null || _pending is null)
            Show(target ?? _visits);
    }

    public void Reattach()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Each surface has a distinct identity, even if the last replacement has yet to commit.
        _replacement = new object();
        if (_pending is null)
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
        // A factory can still hold the caller's array. Validate and commit the same private snapshot.
        visits = [.. visits];
        if (visits.Length == 0 || visits.Any(visit => !IsVisitKey(visit.Key)) ||
            visits.DistinctBy(visit => visit.Key).Count() != visits.Length)
            throw new ArgumentException("Supply a root and distinct nonempty visit keys that round-trip.", nameof(visits));

        if (visits.Any(visit => _destinations.TryGetValue(visit.Key, out var destination) &&
            destination != visit.Destination))
            throw new ArgumentException("A different destination needs a new visit key.", nameof(visits));

        var previous = _screens;
        var outer = _pending;
        _pending = visits;
        try
        {
            // A newer navigation can commit during a mount. Retry only if reattachment invalidated
            // this attempt and no newer navigation took its place.
            for (var attempt = 0; !_disposed && ReferenceEquals(previous, _screens); attempt++)
            {
                if (attempt == MaxMountAttempts)
                    throw new InvalidOperationException($"The surface kept changing for {MaxMountAttempts} mount attempts.");
                var next = Prepare(visits, previous, _replacement);
                if (next is null)
                    continue;

                foreach (var visit in visits)
                    _destinations.TryAdd(visit.Key, visit.Destination);
                _screens = next;
                _visits = visits;
                _pending = null;
                _replacement = null;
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
            // A successful nested request supersedes every older preparation.
            if (ReferenceEquals(previous, _screens))
                _pending = outer;
            // A failed request still owes a repair if the native surface has already popped.
            if (_repairPop && !_disposed && _pending is null)
            {
                _repairPop = false;
                Publish();
            }
        }
    }

    private Dictionary<string, Screen>? Prepare(Visit[] visits, Dictionary<string, Screen> previous, object? replacement)
    {
        var next = new Dictionary<string, Screen>();
        var created = new List<OahuMount>();
        var prepared = false;
        try
        {
            foreach (var visit in visits)
            {
                previous.TryGetValue(visit.Key, out var retained);
                if (replacement is null && retained?.Mount.State == OahuMountState.Open)
                {
                    next.Add(visit.Key, retained);
                    continue;
                }

                // The visit owns its model across reattachment and registration loss.
                var model = retained?.Model ?? new Page(visit.Destination);
                var mount = _mount(model);
                created.Add(mount);
                if (_disposed || !ReferenceEquals(previous, _screens) || !ReferenceEquals(replacement, _replacement))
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
            return new Entry(visit.Key, _replacement is null && mount.State == OahuMountState.Open ? mount.Id : null);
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

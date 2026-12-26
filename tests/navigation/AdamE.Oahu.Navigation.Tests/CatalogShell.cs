using System.Text;

namespace AdamE.Oahu.Navigation.Tests;

// All types in this project belong to the consumer. Only the snapshot and the callbacks cross the shell contract.
internal sealed record Entry(string Key, long MountId);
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

    private readonly Func<ICatalogPage, OahuMount> _mount;
    private readonly StateSource<PathSnapshot> _path;
    // A surface can miss the path which retired a key. Keep its destination for this shell's lifetime.
    private readonly Dictionary<string, string> _destinations = new(StringComparer.Ordinal);
    private Visit[] _visits = [];
    private Dictionary<string, OahuMount> _screens = [];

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
        if (revision == Path.Current.Revision && _visits.Length > 1 && !_visits[^1].HasEdits)
            Show(_visits[..^1]);
    }

    public void ObservedPop(PopObservation observation)
    {
        var keys = observation.RemainingKeys;
        if (observation.Revision == Path.Current.Revision &&
            keys.Count > 0 && keys.Count < _visits.Length &&
            keys.SequenceEqual(_visits.Take(keys.Count).Select(visit => visit.Key)) &&
            !_visits.Skip(keys.Count).Any(visit => visit.HasEdits))
        {
            // Observation is after the fact. A host must enforce any guard before letting the pop happen.
            Show(_visits[..keys.Count]);
            return;
        }

        // Preserve unsaved work even if a native shortcut bypassed a guard. Reassertion can be visible
        // and cannot prevent the original dismissal. Stale or incompatible observations also need repair.
        Publish();
    }

    public void Show(params Visit[] visits) => Apply(visits, reattach: false);

    public void Reattach() => Apply(_visits, reattach: true);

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

    private void Apply(Visit[] visits, bool reattach)
    {
        if (visits.Length == 0 || visits.Any(visit => !IsVisitKey(visit.Key)) ||
            visits.DistinctBy(visit => visit.Key).Count() != visits.Length)
            throw new ArgumentException("Supply a root and distinct nonempty visit keys that round-trip.", nameof(visits));

        if (visits.Any(visit => _destinations.TryGetValue(visit.Key, out var destination) &&
            destination != visit.Destination))
            throw new ArgumentException("A different destination needs a new visit key.", nameof(visits));

        var previous = _screens;
        var next = new Dictionary<string, OahuMount>();
        var created = new List<OahuMount>();
        var prepared = false;
        try
        {
            foreach (var visit in visits)
            {
                if (!reattach && _screens.TryGetValue(visit.Key, out var retained) && retained.State == OahuMountState.Open)
                {
                    next.Add(visit.Key, retained);
                }
                else
                {
                    var screen = _mount(new Page(visit.Destination));
                    created.Add(screen);
                    // Each successful Apply installs a new dictionary. A nested request has already
                    // committed a newer path if the one we started with is no longer current.
                    if (!ReferenceEquals(previous, _screens))
                        return;
                    next.Add(visit.Key, screen);
                }
            }

            // A later factory call could have retired an earlier registration.
            if (next.Values.Any(screen => screen.State != OahuMountState.Open))
                throw new InvalidOperationException("A screen closed while preparing the path.");
            prepared = true;
        }
        finally
        {
            if (!prepared)
                foreach (var screen in created)
                    screen.Dispose();
        }

        foreach (var visit in visits)
            _destinations.TryAdd(visit.Key, visit.Destination);
        _screens = next;
        _visits = [.. visits];
        Publish();
        foreach (var (key, screen) in previous)
            if (reattach || !next.ContainsKey(key))
                screen.Dispose();
    }

    private void Publish() => _path.Set(new PathSnapshot(
        Path.Current.Revision + 1,
        [.. _visits.Select(visit => new Entry(visit.Key, _screens[visit.Key].Id))],
        [.. _visits.Where(visit => visit.HasEdits).Select(visit => visit.Key)]));

    public void Dispose()
    {
        foreach (var screen in _screens.Values)
            screen.Dispose();
    }
}

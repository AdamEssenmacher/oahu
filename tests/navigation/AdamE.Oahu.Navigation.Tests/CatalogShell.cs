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
    private readonly Func<Visit, OahuMount> _mount;
    private readonly StateSource<PathSnapshot> _path;
    private Visit[] _visits = [];
    private Dictionary<string, OahuMount> _screens = [];

    public CatalogShell(Func<Visit, OahuMount> mount, params Visit[] restored)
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
            keys.SequenceEqual(_visits.Take(keys.Count).Select(visit => visit.Key)))
        {
            // Observation is after the fact. A host must enforce any guard before letting the pop happen.
            Show(_visits[..keys.Count]);
            return;
        }

        // A stale or incompatible observation requires a new delivery even if all the entries are unchanged.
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

        var next = new Dictionary<string, OahuMount>();
        var created = new List<OahuMount>();
        try
        {
            foreach (var visit in visits)
            {
                if (!reattach && _screens.TryGetValue(visit.Key, out var retained))
                {
                    if (_visits.Single(item => item.Key == visit.Key).Destination != visit.Destination)
                        throw new ArgumentException("A different destination needs a new visit key.", nameof(visits));
                    next.Add(visit.Key, retained);
                }
                else
                {
                    var screen = _mount(visit);
                    created.Add(screen);
                    next.Add(visit.Key, screen);
                }
            }
        }
        catch
        {
            foreach (var screen in created)
                screen.Dispose();
            throw;
        }

        var previous = _screens;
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

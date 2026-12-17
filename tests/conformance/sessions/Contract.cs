using System.Threading;
using System.Threading.Tasks;
using AdamE.Oahu;

namespace Sessions;

// The contract of the recorded sessions, which only the sessions test reads: a state of edge values, an editable,
// valued and unit events, a keyed list, and methods with no value, with an optional value, with a value and the
// screen's token, and one that throws. Its names are plain, so every emitter takes them as they are.
[OahuContract]
public interface ISessionViewModel
{
    IOahuState<Reading> Level { get; }

    IOahuEditable<string> Title { get; }

    IOahuEvents<Notice> Notices { get; }

    IOahuEvents<OahuUnit> Pings { get; }

    IOahuKeyedList<Entry> Entries { get; }

    void Reset();

    void Choose(Shade? shade);

    Task Load(Query query, CancellationToken cancellation);

    void Fail();
}

public sealed record Reading(
    int Count,
    long Total,
    double Ratio,
    string Label,
    System.DateTimeOffset At,
    System.TimeSpan Took,
    System.DateOnly Due,
    System.TimeOnly Opens,
    OahuBytes Content,
    OahuColor Tint,
    bool On,
    Shade? Shade,
    OahuList<string> Tags);

public enum Shade
{
    Light,
    Dark,
}

public abstract record Notice
{
    public sealed record Saved(string Name, int Size) : Notice;

    public sealed record Lost : Notice;
}

public sealed record Entry(string Key, string Text, int Rank) : IOahuKeyed;

public sealed record Query(string Text, int Limit);

using AdamE.Oahu;
using Sessions;

var probe = new Probe();
var failures = new List<Exception>();
var result = OahuScreens.Run(() => OahuScreens.Open<ISessionViewModel>(probe), new OahuHostOptions
{
    OnFailure = failure => failures.Add(failure.Exception),
});

if (result != 0 || failures is not [InvalidOperationException { Message: "Expected failure" }] ||
    probe.Title.Current != "9223372036854775807" || !probe.Loads.SequenceEqual([1, 2, 3, 4]) ||
    !probe.Cancelled.SequenceEqual([3, 4]) || !probe.Choices.SequenceEqual([null, Shade.Dark]))
    throw new InvalidOperationException("The GTK model did not finish the expected sequence.");

Console.WriteLine("PASS GTK edits, events, 64-bit values, failure, completion and cancellation");

internal sealed class Probe : ISessionViewModel
{
    private readonly EventSource<Notice> _notices = new();
    private readonly EventSource<OahuUnit> _pings = new();

    private readonly KeyedListSource<Entry> _entries = new();

    public Probe() => _entries.Reconcile([new Entry("a", "first", 1)]);

    public List<int> Loads { get; } = [];
    public List<int> Cancelled { get; } = [];
    public List<Shade?> Choices { get; } = [];

    public IOahuState<Reading> Level { get; } = new StateSource<Reading>(new Reading(
        0, long.MaxValue, 0, "", DateTimeOffset.UnixEpoch, TimeSpan.MinValue,
        DateOnly.MinValue, TimeOnly.MinValue, OahuBytes.Empty, new OahuColor(1, 2, 3, 4), true, null, ["tag"]));
    public IOahuEditable<string> Title { get; } = new EditableSource<string>("", static (_, text) => text.Trim());
    public IOahuEvents<Notice> Notices => _notices;
    public IOahuEvents<OahuUnit> Pings => _pings;
    public IOahuKeyedList<Entry> Entries => _entries;

    public void Choose(Shade? shade) => Choices.Add(shade);

    public void Reset()
    {
        _notices.Publish(new Notice.Saved(Title.Current, 1));
        _pings.Publish(OahuUnit.Value);
    }

    public Task Load(Query query, CancellationToken cancellation)
    {
        if (query.Text != "9223372036854775807")
            throw new InvalidOperationException("Lost the 64-bit value on the way through Vala.");
        Loads.Add(query.Limit);
        if (query.Limit == 1)
            return Task.CompletedTask;

        if (query.Limit == 2)
            return FinishLater();

        var done = new TaskCompletionSource();
        cancellation.Register(() =>
        {
            Cancelled.Add(query.Limit);
            done.TrySetCanceled(cancellation);
        });
        return done.Task;
    }

    private static async Task FinishLater() => await Task.Yield();

    public void Fail() => throw new InvalidOperationException("Expected failure");
}

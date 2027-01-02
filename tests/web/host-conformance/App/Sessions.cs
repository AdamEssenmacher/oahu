using Sessions;

namespace AdamE.Oahu.Web.Conformance;

/// <summary>
/// The C# side of a recorded session of <c>tests/conformance/sessions</c>: the view model the recorder drove, and the
/// view model's changes of the session, in the order of its <c>view-model</c> steps. The page makes the native side's
/// calls through the generated model, and compares what crosses with the file.
/// </summary>
/// <remarks>
/// The view model and the changes are those of <c>SessionTests</c>, which records the files, written again here: that
/// test's are private to it.
/// </remarks>
internal sealed class SessionRun
{
    private readonly SessionModel _model;
    private readonly Action[] _changes;

    private SessionRun(SessionModel model, Action[] changes)
    {
        _model = model;
        _changes = changes;
        Mount = OahuScreens.Mount<ISessionViewModel>(model);
    }

    internal OahuMount Mount { get; }

    internal static SessionRun Open(string session) => session switch
    {
        "lifecycle" => Lifecycle(),
        "refused-batch" => RefusedBatch(),
        _ => throw new ArgumentException($"No session is named {session}.", nameof(session)),
    };

    internal void Change(int index) => _changes[index]();

    /// <summary>What the page cannot see: what became of the method that was running, and whether the screen is open.</summary>
    internal string Report() =>
        $"started {_model.Started.Count}, cancelled {_model.Started.Count(static task => task.IsCanceled)}, " +
        $"mount {Mount.State}, open screens {OahuScreens.OpenScreens.Count}";

    private static SessionRun Lifecycle()
    {
        var model = new SessionModel();
        // Before the screen opens, so the keyed list replays two rows.
        model.EntriesSource.Apply(
            [new ListOp<Entry>.Insert(0, new Entry("a", "first", 1)), new ListOp<Entry>.Insert(1, new Entry("b", "second", 2))]);
        return new SessionRun(
            model,
            [
                () => model.NoticesSource.Publish(new Notice.Saved("first", 1)),
                () => model.NoticesSource.Publish(new Notice.Saved("second", -1)),
                () => model.LevelSource.Set(SessionModel.Highs),
                () => model.EntriesSource.Apply([new ListOp<Entry>.Insert(1, new Entry("c", "third", 3))]),
                () => model.EntriesSource.Apply([new ListOp<Entry>.Remove(0)]),
                () => model.EntriesSource.Apply([new ListOp<Entry>.Move(0, 1)]),
                () => model.EntriesSource.Apply([new ListOp<Entry>.Replace(0, new Entry("b", "second, changed", -2))]),
                () =>
                {
                    model.EntriesSource.Apply([new ListOp<Entry>.Insert(2, new Entry("d", "fourth", 4))]);
                    model.EntriesSource.Apply([new ListOp<Entry>.Move(2, 0), new ListOp<Entry>.Remove(1)]);
                },
                () => model.EntriesSource.Apply([new ListOp<Entry>.Clear()]),
            ]);
    }

    private static SessionRun RefusedBatch()
    {
        var list = new HandMadeList([new Entry("a", "first", 1), new Entry("b", "second", 2)]);
        return new SessionRun(
            new SessionModel(list),
            [
                () => list.Send(
                    [new ListOp<Entry>.Insert(2, new Entry("c", "third", 3)), new ListOp<Entry>.Insert(0, new Entry("a", "again", 4))]),
            ]);
    }

    // The sessions' view model, with Oahu's own sources, but for a keyed list a session gives it.
    private sealed class SessionModel(IOahuKeyedList<Entry>? entries = null) : ISessionViewModel
    {
        // Edge values: the smallest and largest of each, negative zero, an empty string, no bytes, and no tags.
        private static readonly Reading s_lows = new(
            int.MinValue, long.MaxValue, -0.0, "", DateTimeOffset.FromUnixTimeMilliseconds(-62135596800000), TimeSpan.MinValue,
            DateOnly.MinValue, TimeOnly.MinValue, OahuBytes.Empty, new OahuColor(0, 0, 0, 0), false, null, []);

        // The other ends: a NaN, text beyond ASCII and outside the Basic Multilingual Plane, the lowest and highest
        // bytes and those either side of 0x80, and tags.
        public static readonly Reading Highs = new(
            int.MaxValue, long.MinValue, double.NaN, "naïve ☃ \U0001D11E", DateTimeOffset.FromUnixTimeMilliseconds(253402300799999),
            TimeSpan.MaxValue, DateOnly.MaxValue, TimeOnly.MaxValue, OahuBytes.Create([0x00, 0x7f, 0x80, 0xff]),
            new OahuColor(255, 128, 1, 255), true, Shade.Light, ["x", ""]);

        /// <summary>Every task a method returned, in order.</summary>
        public List<Task> Started { get; } = [];

        public StateSource<Reading> LevelSource { get; } = new(s_lows);

        public EditableSource<string> TitleSource { get; } = new("untitled", static (_, proposed) => proposed.Trim());

        public EventSource<Notice> NoticesSource { get; } = new();

        public EventSource<OahuUnit> PingsSource { get; } = new();

        public KeyedListSource<Entry> EntriesSource { get; } = new();

        public IOahuState<Reading> Level => LevelSource;

        public IOahuEditable<string> Title => TitleSource;

        public IOahuEvents<Notice> Notices => NoticesSource;

        public IOahuEvents<OahuUnit> Pings => PingsSource;

        public IOahuKeyedList<Entry> Entries => entries ?? EntriesSource;

        public void Reset() => PingsSource.Publish(OahuUnit.Value);

        public void Choose(Shade? shade) =>
            LevelSource.Set(LevelSource.Current with { Shade = shade, Count = shade is null ? 0 : 1 });

        public Task Load(Query query, CancellationToken cancellation)
        {
            var done = new TaskCompletionSource();
            cancellation.Register(() => done.TrySetCanceled(cancellation));
            Started.Add(done.Task);
            return done.Task;
        }

        public void Fail() => throw new InvalidOperationException("The session's method fails on purpose.");
    }

    // A keyed list that is not Oahu's own: it replays its rows after a Clear, and sends each batch it is given,
    // checking nothing.
    private sealed class HandMadeList(IReadOnlyList<Entry> rows) : IOahuKeyedList<Entry>
    {
        private IObserver<IReadOnlyList<ListOp<Entry>>>? _observer;

        public IReadOnlyList<Entry> Items { get; } = rows;

        public void Send(IReadOnlyList<ListOp<Entry>> batch) => _observer?.OnNext(batch);

        public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<Entry>>> observer)
        {
            _observer = observer;
            List<ListOp<Entry>> replay = [new ListOp<Entry>.Clear()];
            for (var index = 0; index < Items.Count; index++)
                replay.Add(new ListOp<Entry>.Insert(index, Items[index]));
            observer.OnNext(replay);
            return new Handle(this);
        }

        private sealed class Handle(HandMadeList list) : IDisposable
        {
            public void Dispose() => list._observer = null;
        }
    }
}

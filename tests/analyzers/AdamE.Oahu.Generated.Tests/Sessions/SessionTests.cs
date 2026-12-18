using System.Reflection;
using System.Text.Json.Nodes;
using AdamE.Oahu.Testing;
using Sessions;
using Xunit;

namespace AdamE.Oahu.Generated.Tests.Sessions;

/// <summary>
/// The recorded sessions of <c>tests/conformance/sessions</c>: each one is a script of the native side's calls and the
/// view model's changes, run against the exporter the generator wrote for the sessions' contract, with the recorder as
/// the screen's sink. This test checks that each file is what the recorder writes now. Run it with
/// <c>OAHU_WRITE_SESSIONS=1</c> to write the files instead, then review the change; under CI, where the variable could
/// only hide a difference, it fails instead of writing. The files' README gives their format.
/// </summary>
public sealed class SessionTests
{
    private const string WriteVariable = "OAHU_WRITE_SESSIONS";

    private const string About = "A recorded session of a generated exporter. tests/conformance/sessions/README.md gives the format.";

    private const int Level = 0, Title = 1, Notices = 2, Pings = 3, Entries = 4;

    private const int EditTitle = 0, Reset = 1, Choose = 2, Load = 3, Fail = 4;

    public static TheoryData<string> Sessions => new() { "lifecycle", "refused-batch" };

    [Theory]
    [MemberData(nameof(Sessions))]
    public void The_recorded_session_is_what_the_recorder_writes(string session)
    {
        var text = session == "lifecycle" ? Lifecycle() : RefusedBatch();
        var path = Path.Combine(Root, "tests", "conformance", "sessions", $"SessionViewModel.{session}.json");
        if (Environment.GetEnvironmentVariable(WriteVariable) == "1")
        {
            // CI sets CI; a rewrite there would pass whatever the checked-in file holds.
            Assert.True(
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")),
                $"{WriteVariable}=1 rewrites the checked-in sessions, so it is refused where CI is set. Unset one of them.");
            File.WriteAllText(path, text);
            return;
        }

        Assert.True(File.Exists(path), $"{path} is missing. Run the tests with {WriteVariable}=1 to write it, then review it.");
        var current = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.True(
            current == text,
            $"{path} is not what the recorder writes. Run the tests with {WriteVariable}=1 to write it, then review the change.");
    }

    // A player whose generated code does not carry the hash computes it as the README says: the first 8 bytes, big-endian,
    // of the SHA-256 of the signature's lines joined by line feeds, with none at the end. In write mode the other theory
    // is writing the file, maybe after this one runs, so this one checks nothing then.
    [Theory]
    [MemberData(nameof(Sessions))]
    public void The_recorded_hash_is_the_hash_of_the_recorded_signature_as_the_README_computes_it(string session)
    {
        if (Environment.GetEnvironmentVariable(WriteVariable) == "1")
            return;
        var path = Path.Combine(Root, "tests", "conformance", "sessions", $"SessionViewModel.{session}.json");
        Assert.True(File.Exists(path), $"{path} is missing. Run the tests with {WriteVariable}=1 to write it, then review it.");
        var file = JsonNode.Parse(File.ReadAllText(path))!;
        var signature = string.Join("\n", file["signature"]!.AsArray().Select(line => line!.GetValue<string>()));

        var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(signature));

        // The file's hash is the exporter's, as the check of the file against the recorder holds.
        Assert.Equal(Convert.ToHexStringLower(digest.AsSpan(0, 8)), file["hash"]!.GetValue<string>());
    }

    // The recorder refuses what a native runtime refuses, by the core's rules: a replay is a Clear and then an Insert of
    // each row at the next index, so a list that replays its rows with no Clear is refused at its first operation, and
    // the runtime holds no rows.
    [Fact]
    public void A_replay_with_no_Clear_is_marked_refused()
    {
        var list = new HandMadeList([new Entry("a", "first", 1)], replaysClear: false);
        using var recorder = Recorder(new SessionModel(list));

        recorder.Subscribe(Level);
        recorder.Subscribe(Title);
        recorder.Subscribe(Notices);
        recorder.Subscribe(Pings);
        recorder.Subscribe(Entries);

        var replay = Assert.Single(recorder.Steps, step => step!["stream"]?.GetValue<int>() == Entries && step["action"]!.GetValue<string>() == "message")!;
        Assert.Equal(0, replay["refused"]!["operation"]!.GetValue<int>());
        Assert.Contains("the replay begins with a Clear", replay["refused"]!["reason"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(replay["rows"]!.AsArray());
    }

    // Recording twice gives the same text: nothing in a file depends on the time, the machine or the order of a hash.
    [Fact]
    public void Recording_is_deterministic()
    {
        Assert.Equal(Lifecycle(), Lifecycle());
        Assert.Equal(RefusedBatch(), RefusedBatch());
    }

    // The session that covers each kind of stream and member: replay and later messages, edge values, each keyed-list
    // operation, a call made during the delivery of a message, edits settled as proposed and otherwise, events before and after the native
    // side collects, an optional argument absent and present, a call that fails, one cancelled by the close, and the
    // unsubscribes and close that end it.
    private static string Lifecycle()
    {
        var model = new SessionModel();
        using var recorder = Recorder(model);

        // The opening: a native model subscribes each stream when it opens, in the order of their numbers.
        model.EntriesSource.Apply([new ListOp<Entry>.Insert(0, new Entry("a", "first", 1)), new ListOp<Entry>.Insert(1, new Entry("b", "second", 2))]);
        recorder.Subscribe(Level, "The state replays its value, of edge values, before the subscribe returns.");
        recorder.Subscribe(Title, "The editable replays its settled value.");
        recorder.Subscribe(Notices, "Events replay nothing.");
        recorder.Subscribe(Pings);
        recorder.Subscribe(Entries, "The keyed list replays its rows as one batch: a clear, then an insert of each row.");

        recorder.ViewModel("A notice, published before the native side collects the events.", () => model.NoticesSource.Publish(new Notice.Saved("first", 1)));
        recorder.NativeOnly("collect", Notices, "The native side starts to collect the events.");
        recorder.NativeOnly("collect", Pings, "The native side collects the unit events.");
        recorder.OnMessage((stream, _) =>
        {
            if (stream != Notices)
                return;
            recorder.OnMessage(null);
            recorder.Call(Reset, null, CallOutcome.Returned, "The native side calls a member while an events message is delivered. The ping it publishes is sent after the delivery returns.");
        });
        recorder.ViewModel("A notice, published after the native side collects the events.", () => model.NoticesSource.Publish(new Notice.Saved("second", -1)));

        recorder.ViewModel("The state changes to other edge values; the change is sent in a later pass of the loop.", () => model.LevelSource.Set(SessionModel.Highs));
        recorder.ViewModel("An insert.", () => model.EntriesSource.Apply([new ListOp<Entry>.Insert(1, new Entry("c", "third", 3))]));
        recorder.ViewModel("A remove.", () => model.EntriesSource.Apply([new ListOp<Entry>.Remove(0)]));
        recorder.ViewModel("A move.", () => model.EntriesSource.Apply([new ListOp<Entry>.Move(0, 1)]));
        recorder.ViewModel("A replace.", () => model.EntriesSource.Apply([new ListOp<Entry>.Replace(0, new Entry("b", "second, changed", -2))]));
        recorder.ViewModel("Two batches before a pass are one message, in order.", () =>
        {
            model.EntriesSource.Apply([new ListOp<Entry>.Insert(2, new Entry("d", "fourth", 4))]);
            model.EntriesSource.Apply([new ListOp<Entry>.Move(2, 0), new ListOp<Entry>.Remove(1)]);
        });
        recorder.ViewModel("A clear.", () => model.EntriesSource.Apply([new ListOp<Entry>.Clear()]));

        recorder.Call(EditTitle, JsonValue.Create("  draft  "), CallOutcome.Returned, "An edit the view model settles otherwise: it trims the text. The settled value is sent inside the call.");
        recorder.Call(EditTitle, JsonValue.Create("final"), CallOutcome.Returned, "An edit the view model settles as proposed.");

        recorder.Call(Choose, null, CallOutcome.Returned, "An optional argument, absent. The state the method changes is sent inside the call.");
        recorder.Call(Choose, JsonValue.Create("Dark"), CallOutcome.Returned, "An optional argument, present.");

        recorder.Call(Load, new JsonObject { ["Text"] = "query", ["Limit"] = 10 }, CallOutcome.Running, "A method that takes the screen's token: its task is still running when the call returns.");
        recorder.Call(Fail, null, CallOutcome.Failed, "A method that throws: the core reports the failure to the host. The screen hears nothing of it, and the session goes on.");
        recorder.Call(Reset, null, CallOutcome.Returned, "The ping it publishes is sent before the call returns, as the outermost native call delivers what it changed.");

        recorder.Close("The native side closes the screen. It unsubscribes each stream, then the host disposes the exporter, which cancels the call still running and reports nothing.");
        return recorder.Text("lifecycle", About);
    }

    // The session whose keyed list sends a batch a native runtime refuses. The view model's list is not Oahu's own, so
    // the exporter sends what it is given: here an insert of a key the list has already, after a valid insert. The
    // runtime applies none of the batch, keeps the rows it had, and reports a fault, which ends the session.
    private static string RefusedBatch()
    {
        var list = new HandMadeList([new Entry("a", "first", 1), new Entry("b", "second", 2)]);
        var model = new SessionModel(list);
        using var recorder = Recorder(model);

        // A native model subscribes each stream when it opens, in the order of their numbers.
        recorder.Subscribe(Level);
        recorder.Subscribe(Title);
        recorder.Subscribe(Notices);
        recorder.Subscribe(Pings);
        recorder.Subscribe(Entries, "A list that is not Oahu's own replays its rows.");
        recorder.ViewModel(
            "The list sends a batch whose second operation inserts a key the list has: a native runtime refuses all of it.",
            () => list.Send([new ListOp<Entry>.Insert(2, new Entry("c", "third", 3)), new ListOp<Entry>.Insert(0, new Entry("a", "again", 4))]));
        return recorder.Text("refused-batch", About);
    }

    private static SessionRecorder Recorder(SessionModel model)
    {
        var loop = new OahuTestLoop();
        SessionViewModelExporter? exporter = null;
        loop.Run(() => exporter = new SessionViewModelExporter(model));
        return new SessionRecorder(
            loop,
            exporter!,
            SessionContract.Of<ISessionViewModel>(exporter!),
            stream =>
            {
                Assert.Equal(Entries, stream);
                return model.Entries.Items.Select(row => (JsonNode?)new JsonObject { ["Key"] = row.Key, ["Text"] = row.Text, ["Rank"] = row.Rank });
            },
            () => model.Started);
    }

    private static string Root { get; } =
        typeof(SessionTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "RepositoryRoot").Value!;

    // The sessions' view model, with Oahu's own sources, but for a keyed list a test gives it.
    private sealed class SessionModel(IOahuKeyedList<Entry>? entries = null) : ISessionViewModel
    {
        // Edge values: the smallest and largest of each, negative zero, an empty string, no bytes, and no tags.
        public static readonly Reading Lows = new(
            int.MinValue, long.MaxValue, -0.0, "", DateTimeOffset.FromUnixTimeMilliseconds(-62135596800000), TimeSpan.MinValue,
            DateOnly.MinValue, TimeOnly.MinValue, OahuBytes.Empty, new OahuColor(0, 0, 0, 0), false, null, []);

        // The other ends: a NaN, text beyond ASCII and outside the Basic Multilingual Plane, the lowest and highest
        // bytes and those either side of 0x80, and tags.
        public static readonly Reading Highs = new(
            int.MaxValue, long.MinValue, double.NaN, "naïve ☃ \U0001D11E", DateTimeOffset.FromUnixTimeMilliseconds(253402300799999),
            TimeSpan.MaxValue, DateOnly.MaxValue, TimeOnly.MaxValue, OahuBytes.Create([0x00, 0x7f, 0x80, 0xff]),
            new OahuColor(255, 128, 1, 255), true, Shade.Light, ["x", ""]);

        /// <summary>Every task a method returned, in order, which the recorder reads to see what a call did.</summary>
        public List<Task> Started { get; } = [];

        public StateSource<Reading> LevelSource { get; } = new(Lows);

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

        public void Choose(Shade? shade) => LevelSource.Set(LevelSource.Current with { Shade = shade, Count = shade is null ? 0 : 1 });

        public Task Load(Query query, CancellationToken cancellation)
        {
            var done = new TaskCompletionSource();
            cancellation.Register(() => done.TrySetCanceled(cancellation));
            Started.Add(done.Task);
            return done.Task;
        }

        public void Fail() => throw new InvalidOperationException("The session's method fails on purpose.");
    }

    // A keyed list that is not Oahu's own: it replays its rows, after a Clear unless told otherwise, and sends each batch
    // it is given, checking nothing.
    private sealed class HandMadeList(IReadOnlyList<Entry> rows, bool replaysClear = true) : IOahuKeyedList<Entry>
    {
        private IObserver<IReadOnlyList<ListOp<Entry>>>? _observer;

        public IReadOnlyList<Entry> Items { get; } = rows;

        public void Send(IReadOnlyList<ListOp<Entry>> batch) => _observer?.OnNext(batch);

        public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<Entry>>> observer)
        {
            _observer = observer;
            IEnumerable<ListOp<Entry>> inserts = Items.Select((row, index) => (ListOp<Entry>)new ListOp<Entry>.Insert(index, row));
            observer.OnNext([.. replaysClear ? inserts.Prepend(new ListOp<Entry>.Clear()) : inserts]);
            return new Unsubscriber(() => _observer = null);
        }

        private sealed class Unsubscriber(Action action) : IDisposable
        {
            public void Dispose() => action();
        }
    }
}

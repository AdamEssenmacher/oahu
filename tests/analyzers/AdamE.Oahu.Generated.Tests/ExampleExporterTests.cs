using AdamE.Oahu.Testing;
using AdamE.Oahu.Wire;
using App.Screens;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// The generated exporter of the example contract, the one whose text the analyzers' tests hold written out, run
/// against the real exporter base: its union, its record, its enum, its list, its nullable values and its keyed list
/// are sent as the wire format writes them, and its members reach the view model with the values read. The exporter
/// is the public class the generator wrote in the example's own assembly, used here from another.
/// </summary>
public sealed class ExampleExporterTests
{
    // The numbers the contract's declaration order gives, as docs/contract-model.md numbers them.
    private const int Status = 0, FileName = 1, Messages = 2, Parts = 3;

    private const int EditFileName = 0, Cancel = 1, SaveTo = 2;

    [Fact]
    public void Each_case_of_the_union_is_sent_with_its_index_and_its_fields()
    {
        using var screen = new Screen();

        screen.Loop.Run(() => screen.Exporter.Subscribe(Status));
        screen.Loop.Run(() => screen.ViewModel.StatusSource.Set(new DownloadStatus.Running(0.5)));
        screen.Loop.Run(() => screen.ViewModel.StatusSource.Set(new DownloadStatus.Failed("The disk is full.")));

        Assert.Equal(
            [
                Bytes(writer => Case(writer, 0, static _ => { })),
                Bytes(writer => Case(writer, 1, static writer => writer.WriteDouble(0.5))),
                Bytes(writer => Case(writer, 2, static writer => writer.WriteString("The disk is full."))),
            ],
            screen.Sink.Of(Status));
        screen.Loop.Finish();
    }

    [Fact]
    public void The_editable_and_the_events_are_sent_and_the_edit_reaches_the_editable()
    {
        using var screen = new Screen();

        screen.Loop.Run(() =>
        {
            screen.Exporter.Subscribe(FileName);
            screen.Exporter.Subscribe(Messages);
        });
        screen.Loop.Run(() => screen.ViewModel.MessagesSource.Publish("Saved"));
        screen.Loop.Run(() => screen.Exporter.Run(EditFileName, Bytes(writer => writer.WriteString("b.zip"))));

        Assert.Equal("b.zip", screen.ViewModel.FileNameSource.Current);
        Assert.Equal([Bytes(writer => writer.WriteString("a.zip")), Bytes(writer => writer.WriteString("b.zip"))], screen.Sink.Of(FileName));
        Assert.Equal([Bytes(writer => writer.WriteString("Saved"))], screen.Sink.Of(Messages));
        screen.Loop.Finish();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_replacement_loop_only_forwards_an_editable_it_can_deliver(bool retainViewModel)
    {
        var model = new DownloadViewModel();
        using (var first = new OahuTestLoop())
        {
            model.FileNameSource.Set("one.zip");
            first.Finish();
        }

        using var replacement = new OahuTestLoop();
        if (!retainViewModel)
            model = new DownloadViewModel();

        using var exporter = new DownloadViewModelExporter(model);
        var sink = new RecordingSink();
        exporter.Connect(sink);
        exporter.Subscribe(FileName);

        if (retainViewModel)
        {
            Assert.Empty(sink.Messages);
            var fault = Assert.Throws<OahuFaultException>(replacement.Finish);
            Assert.Contains("Stream 1", fault.Message);
            Assert.Contains("different loop", fault.Message);
            Assert.Contains("create the view model again", fault.Message);
        }
        else
        {
            exporter.Run(EditFileName, Bytes(writer => writer.WriteString("two.zip")));
            Assert.Equal([Bytes(writer => writer.WriteString("a.zip")), Bytes(writer => writer.WriteString("two.zip"))], sink.Of(FileName));
            replacement.RunPosted();
            replacement.Finish();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_edit_before_subscription_checks_the_editables_loop(bool boundToFirstLoop)
    {
        var proposals = new List<string>();
        var model = new DownloadViewModel(fileName: new EditableSource<string>("a.zip", (_, proposed) =>
        {
            proposals.Add(proposed);
            return proposed;
        }));
        using (var first = new OahuTestLoop())
        {
            if (boundToFirstLoop)
                model.FileNameSource.Set("one.zip");
            first.Finish();
        }

        using var replacement = new OahuTestLoop();
        using var exporter = new DownloadViewModelExporter(model);
        var sink = new RecordingSink();
        exporter.Connect(sink);
        exporter.Run(EditFileName, Bytes(writer => writer.WriteString("two.zip")));

        if (boundToFirstLoop)
        {
            Assert.Empty(proposals);
            Assert.Equal("one.zip", model.FileNameSource.Current);
            Assert.Empty(replacement.TakeFailures());
            var fault = Assert.Throws<OahuFaultException>(replacement.Finish);
            Assert.Contains("Stream 1", fault.Message);
            Assert.Contains("different loop", fault.Message);
        }
        else
        {
            Assert.Equal(["two.zip"], proposals);
            exporter.Subscribe(FileName);
            Assert.Equal([Bytes(writer => writer.WriteString("two.zip"))], sink.Of(FileName));
            replacement.Finish();
        }
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("subscribe")]
    [InlineData("subscribe widened")]
    public void A_screen_using_an_editable_bound_on_another_thread_faults_only_its_own_loop(string use)
    {
        var proposals = new List<string>();
        var status = new EditableSource<DownloadStatus.Running>(new(0.25));
        var model = new DownloadViewModel(status, new EditableSource<string>("a.zip", (_, proposed) =>
        {
            proposals.Add(proposed);
            return proposed;
        }));

        UseSourcesBoundOnAnotherThread(
            bind: () =>
            {
                model.FileNameSource.Set("one.zip");
                status.Set(new(0.5));
                return () =>
                {
                    Assert.Equal("one.zip", model.FileNameSource.Current);
                    Assert.Equal(new DownloadStatus.Running(0.5), status.Current);
                };
            },
            model,
            exporter =>
            {
                if (use == "edit")
                    exporter.Run(EditFileName, Bytes(writer => writer.WriteString("two.zip")));
                else if (use == "subscribe")
                    exporter.Subscribe(FileName);
                else
                    exporter.Subscribe(Status);
            },
            use == "subscribe widened" ? Status : FileName);

        Assert.Empty(proposals);
    }

    [Theory]
    [InlineData("events")]
    [InlineData("keyed list")]
    [InlineData("derived state")]
    [InlineData("derived input")]
    [InlineData("state input")]
    public void A_screen_subscribing_to_a_source_bound_on_another_thread_faults_only_its_own_loop(string kind)
    {
        var input = new StateSource<double>(0.25);
        var inner = OahuState.Derive(input, value => value);
        var model = kind switch
        {
            "derived state" => new DownloadViewModel(OahuState.Derive(input, value => new DownloadStatus.Running(value))),
            "derived input" => new DownloadViewModel(
                OahuState.Derive(new StateSource<double>(0), inner, (offset, value) => new DownloadStatus.Running(offset + value))),
            // The derived state and its first input are unbound, so the walk reaches a state source bound elsewhere.
            "state input" => new DownloadViewModel(
                OahuState.Derive(new StateSource<double>(0), input, (offset, value) => new DownloadStatus.Running(offset + value))),
            _ => new DownloadViewModel(),
        };
        var stream = kind switch
        {
            "events" => Messages,
            "keyed list" => Parts,
            _ => Status,
        };

        UseSourcesBoundOnAnotherThread(
            bind: () =>
            {
                switch (kind)
                {
                    case "events":
                        model.MessagesSource.Publish("started");
                        return null;
                    case "keyed list":
                        model.PartsSource.Apply([new ListOp<PartRow>.Clear()]);
                        return null;
                    case "derived state":
                        var state = model.Status.Subscribe(new IgnoringObserver<DownloadStatus>());
                        return state.Dispose;
                    case "state input":
                        input.Set(0.5);
                        return () => Assert.Equal(0.5, input.Current);
                    default:
                        var watch = inner.Subscribe(new IgnoringObserver<double>());
                        return watch.Dispose;
                }
            },
            model,
            exporter => exporter.Subscribe(stream),
            stream);
    }

    // Binds sources to a loop that stays open on a thread of its own while this thread's screen uses them. The screen's
    // loop reports one fault naming the stream, and the other loop finishes cleanly. bind returns what the other
    // thread runs before it finishes its loop.
    private static void UseSourcesBoundOnAnotherThread(
        Func<Action?> bind, DownloadViewModel model, Action<DownloadViewModelExporter> use, int stream)
    {
        using var bound = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        Exception? otherFailure = null;
        var other = new Thread(() =>
        {
            try
            {
                using var loop = new OahuTestLoop();
                var beforeFinish = bind();
                bound.Set();
                done.Wait();
                beforeFinish?.Invoke();
                loop.Finish();
            }
            catch (Exception caught)
            {
                otherFailure = caught;
                bound.Set();
            }
        })
        {
            IsBackground = true,
        };
        other.Start();

        try
        {
            bound.Wait(TestContext.Current.CancellationToken);
            using var replacement = new OahuTestLoop();
            using var exporter = new DownloadViewModelExporter(model);
            var sink = new RecordingSink();
            exporter.Connect(sink);
            use(exporter);

            Assert.Empty(sink.Messages);
            Assert.Empty(replacement.TakeFailures());
            var fault = Assert.Throws<OahuFaultException>(replacement.Finish);
            Assert.Contains(FormattableString.Invariant($"Stream {stream}"), fault.Message);
            Assert.Contains("different loop", fault.Message);
        }
        finally
        {
            done.Set();
            other.Join();
        }

        Assert.Null(otherFailure);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_widened_state_checks_its_editable_sources_loop_before_replay(bool boundToFirstLoop)
    {
        var source = new EditableSource<DownloadStatus.Running>(new(0.25));
        using (var first = new OahuTestLoop())
        {
            if (boundToFirstLoop)
                source.Edit(new(0.25));
            first.Finish();
        }

        using var replacement = new OahuTestLoop();
        using var exporter = new DownloadViewModelExporter(new DownloadViewModel(source));
        var sink = new RecordingSink();
        exporter.Connect(sink);
        exporter.Subscribe(Status);

        if (boundToFirstLoop)
        {
            Assert.Empty(sink.Messages);
            var fault = Assert.Throws<OahuFaultException>(replacement.Finish);
            Assert.Contains("Stream 0", fault.Message);
            Assert.Contains("different loop", fault.Message);
            Assert.Contains("create the view model again", fault.Message);
        }
        else
        {
            replacement.Run(() => source.Set(new(0.75)));
            Assert.Equal(
                [
                    Bytes(writer => Case(writer, 1, static writer => writer.WriteDouble(0.25))),
                    Bytes(writer => Case(writer, 1, static writer => writer.WriteDouble(0.75))),
                ],
                sink.Of(Status));
            replacement.Finish();
        }
    }

    [Theory]
    [InlineData(Status)]
    [InlineData(Messages)]
    [InlineData(Parts)]
    public void A_screen_refuses_a_source_bound_to_a_previous_loop(int stream)
    {
        var model = new DownloadViewModel();
        using (var first = new OahuTestLoop())
        {
            model.StatusSource.Set(new DownloadStatus.Running(0.5));
            model.MessagesSource.Publish("started");
            model.PartsSource.Apply([new ListOp<PartRow>.Clear()]);
            first.Finish();
        }

        using var replacement = new OahuTestLoop();
        using var exporter = new DownloadViewModelExporter(model);
        var sink = new RecordingSink();
        exporter.Connect(sink);
        exporter.Subscribe(stream);

        Assert.Empty(sink.Messages);
        var fault = Assert.Throws<OahuFaultException>(replacement.Finish);
        Assert.Contains(FormattableString.Invariant($"Stream {stream}"), fault.Message);
        Assert.Contains("different loop", fault.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_screen_checks_transitive_inputs_even_when_a_derived_state_is_already_watched(bool retainInput)
    {
        var input = new EditableSource<double>(0);
        using (var first = new OahuTestLoop())
        {
            if (retainInput)
                input.Set(0.25);
            first.Finish();
        }

        using var replacement = new OahuTestLoop();
        var inner = OahuState.Derive(input, value => value);
        using var watch = inner.Subscribe(new IgnoringObserver<double>());
        var live = new StateSource<double>(0);
        var status = OahuState.Derive(live, inner, (offset, value) => new DownloadStatus.Running(offset + value));
        using var exporter = new DownloadViewModelExporter(new DownloadViewModel(status));
        var sink = new RecordingSink();
        exporter.Connect(sink);
        exporter.Subscribe(Status);

        if (retainInput)
        {
            Assert.Empty(sink.Messages);
            var fault = Assert.Throws<OahuFaultException>(replacement.Finish);
            Assert.Contains("Stream 0", fault.Message);
            Assert.Contains("different loop", fault.Message);
        }
        else
        {
            replacement.Run(() => input.Set(0.75));
            Assert.Equal(
                [
                    Bytes(writer => Case(writer, 1, static writer => writer.WriteDouble(0))),
                    Bytes(writer => Case(writer, 1, static writer => writer.WriteDouble(0.75))),
                ],
                sink.Of(Status));
            replacement.Finish();
        }
    }

    private sealed class IgnoringObserver<T> : IObserver<T>
    {
        public void OnNext(T value) { }
        public void OnError(Exception error) => Assert.Fail(error.Message);
        public void OnCompleted() { }
    }

    [Fact]
    public void A_row_of_the_keyed_list_is_sent_with_its_record_its_enum_and_its_list()
    {
        using var screen = new Screen();
        ListOp<PartRow>[] batch =
        [
            new ListOp<PartRow>.Insert(0, new PartRow("1", "First", Priority.High, ["a", "b"])),
            new ListOp<PartRow>.Insert(1, new PartRow("2", "Second", Priority.Low, [])),
        ];

        screen.Loop.Run(() => screen.Exporter.Subscribe(Parts));
        var replayed = screen.Sink.Of(Parts).Count;
        screen.Loop.Run(() => screen.ViewModel.PartsSource.Apply(batch));

        var sent = screen.Sink.Of(Parts);
        Assert.Equal(replayed + 1, sent.Count);
        Assert.Equal(
            Bytes(writer => writer.WriteBatch<PartRow>(batch, static (writer, row) =>
            {
                writer.EnterNested();
                writer.WriteString(row.Key);
                writer.WriteString(row.Name);
                writer.WriteIndex((int)row.Priority, 3);
                writer.WriteList<string>(row.Tags, static (writer, tag) => writer.WriteString(tag));
                writer.ExitNested();
            })),
            sent[^1]);
        screen.Loop.Finish();
    }

    [Fact]
    public void A_failure_names_the_contract_and_the_member_by_the_names_the_generator_gives_them()
    {
        using var screen = new Screen();
        var broke = new IOException("The save broke.");
        screen.ViewModel.SaveFailure = broke;

        screen.Loop.Run(() => screen.Exporter.Run(SaveTo, Bytes(writer =>
        {
            writer.EnterNested();
            writer.WriteString("Desktop");
            writer.WriteBool(false);
            writer.WritePresence(false);
            writer.WritePresence(false);
            writer.ExitNested();
        })));

        var failure = Assert.Single(screen.Loop.TakeFailures());
        Assert.Same(broke, failure.Exception);
        Assert.Equal("DownloadViewModel", failure.ContractName);
        Assert.Equal("saveTo", failure.MemberName);
        screen.Loop.Finish();
    }

    [Fact]
    public void The_methods_reach_the_view_model_with_the_record_read_present_values_and_absent_ones()
    {
        using var screen = new Screen();

        screen.Loop.Run(() =>
        {
            screen.Exporter.Run(Cancel, []);
            screen.Exporter.Run(SaveTo, Bytes(writer =>
            {
                writer.EnterNested();
                writer.WriteString("Downloads");
                writer.WriteBool(true);
                writer.WritePresence(true);
                writer.WriteIndex(2, 3);
                writer.WritePresence(true);
                writer.WriteString("Keep it.");
                writer.ExitNested();
            }));
            screen.Exporter.Run(SaveTo, Bytes(writer =>
            {
                writer.EnterNested();
                writer.WriteString("Desktop");
                writer.WriteBool(false);
                writer.WritePresence(false);
                writer.WritePresence(false);
                writer.ExitNested();
            }));
        });

        Assert.Equal(
            [
                "Cancel",
                new Destination("Downloads", true, Priority.High, "Keep it.") + " with a token",
                new Destination("Desktop", false, null, null) + " with a token",
            ],
            screen.ViewModel.Calls);
        screen.Loop.Finish();
    }

    // A union's value: one nesting level, the case's index of the three, then the case's fields.
    private static void Case(OahuWriter writer, int index, Action<OahuWriter> fields)
    {
        writer.EnterNested();
        writer.WriteIndex(index, 3);
        fields(writer);
        writer.ExitNested();
    }

    private static byte[] Bytes(Action<OahuWriter> write) =>
        new OahuWriter().WriteMessage(write, static (writer, write) => write(writer)).ToArray();

    // The view model, its generated exporter and a sink, on a test loop.
    private sealed class Screen : IDisposable
    {
        public Screen()
        {
            Loop = new OahuTestLoop();
            ViewModel = new DownloadViewModel();
            Exporter = new DownloadViewModelExporter(ViewModel);
            Loop.Run(() => Exporter.Connect(Sink));
        }

        public OahuTestLoop Loop { get; }

        public DownloadViewModel ViewModel { get; }

        public DownloadViewModelExporter Exporter { get; }

        public RecordingSink Sink { get; } = new();

        public void Dispose() => Loop.Dispose();
    }

    private sealed class DownloadViewModel(IOahuState<DownloadStatus>? status = null, EditableSource<string>? fileName = null) : IDownloadViewModel
    {
        public List<string> Calls { get; } = [];

        public StateSource<DownloadStatus> StatusSource { get; } = new(new DownloadStatus.Waiting());

        public EditableSource<string> FileNameSource { get; } = fileName ?? new("a.zip");

        public EventSource<string> MessagesSource { get; } = new();

        public KeyedListSource<PartRow> PartsSource { get; } = new();

        public IOahuState<DownloadStatus> Status => status ?? StatusSource;

        public IOahuEditable<string> FileName => FileNameSource;

        public IOahuEvents<string> Messages => MessagesSource;

        public IOahuKeyedList<PartRow> Parts => PartsSource;

        public void Cancel() => Calls.Add("Cancel");

        public Exception? SaveFailure { get; set; }

        public Task SaveTo(Destination destination, CancellationToken cancellation)
        {
            Calls.Add(destination + (cancellation.CanBeCanceled ? " with a token" : " with no token"));
            return SaveFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
        }
    }
}

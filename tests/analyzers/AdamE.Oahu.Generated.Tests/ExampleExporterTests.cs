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

    [Theory]
    [InlineData("Finish")]
    [InlineData("Dispose")]
    public void A_call_through_the_exporter_after_the_end_throws_nothing_and_a_fault_is_recorded_and_a_failure_kept(
        string end)
    {
        using var screen = new Screen();
        screen.Loop.Run(() =>
        {
            screen.Exporter.Subscribe(Status);
            screen.Exporter.Unsubscribe(Status);
        });
        if (end == "Finish")
            screen.Loop.Finish();
        else
            screen.Loop.Dispose();
        var broke = new InvalidOperationException("The sink broke.");
        var failed = new InvalidOperationException("The method broke.");
        screen.Sink.Throws = broke;
        screen.ViewModel.CancelThrows = failed;

        // On the test's thread, after the end. The subscribe replays the state's value to the sink, which throws: a
        // fault. The method runs and throws: a failure.
        Assert.Null(Record.Exception(() => screen.Exporter.Subscribe(Status)));
        Assert.Null(Record.Exception(() => screen.Exporter.Run(Cancel, [])));

        // Neither is thrown by anything. The loop records the fault, and the failure is kept for TakeFailures.
        Assert.Same(broke, screen.Loop.Loop.GetFirstFault()?.InnerException);
        Assert.Equal([failed], screen.Loop.TakeFailures());
        Assert.Equal(["Cancel"], screen.ViewModel.Calls);
    }

    [Theory]
    [InlineData("Finish")]
    [InlineData("Dispose")]
    public void A_call_through_the_exporter_on_another_thread_after_the_end_records_the_fault_and_returns(string end)
    {
        using var screen = new Screen();
        if (end == "Finish")
            screen.Loop.Finish();
        else
            screen.Loop.Dispose();

        // A rule broken on another thread: the exporter's check records the fault, and the call does nothing and
        // returns, where a source's own operation there throws the fault to its caller.
        Exception? thrown = null;
        var other = new Thread(() => thrown = Record.Exception(() => screen.Exporter.Subscribe(Status)));
        other.Start();
        other.Join();

        Assert.Null(thrown);
        Assert.IsType<OahuFaultException>(screen.Loop.Loop.GetFirstFault()?.InnerException);
        Assert.Empty(screen.Sink.Of(Status));
    }

    [Theory]
    [InlineData("Finish")]
    [InlineData("Dispose")]
    public void A_subscribe_through_the_exporter_after_the_end_to_a_stream_not_bound_yet_is_a_fault_nothing_throws(
        string end)
    {
        using var screen = new Screen();
        if (end == "Finish")
            screen.Loop.Finish();
        else
            screen.Loop.Dispose();

        // The editable was never used, so it is not bound yet, and the thread has no loop to bind it to. Its subscribe
        // throws the InvalidOperationException a subscribe there throws outside an exporter, and the exporter makes it
        // a fault.
        Assert.Null(Record.Exception(() => screen.Exporter.Subscribe(FileName)));

        Assert.IsType<InvalidOperationException>(screen.Loop.Loop.GetFirstFault()?.InnerException);
        Assert.Empty(screen.Sink.Of(FileName));
    }

    [Theory]
    [InlineData("Finish")]
    [InlineData("Dispose")]
    public void A_subscribe_through_the_exporter_after_the_end_to_a_stream_that_is_not_Oahus_replays_with_no_fault(
        string end)
    {
        using var screen = new Screen();
        var custom = new CustomEditable("b.zip");
        screen.ViewModel.FileNameInstead = custom;
        if (end == "Finish")
            screen.Loop.Finish();
        else
            screen.Loop.Dispose();

        // The exporter subscribes through the stream's own Subscribe. This one needs no loop, so it subscribes and
        // replays as it does anywhere, and nothing is a fault.
        Assert.Null(Record.Exception(() => screen.Exporter.Subscribe(FileName)));

        Assert.Null(screen.Loop.Loop.GetFirstFault());
        Assert.Equal(1, custom.Subscribed);
        Assert.Single(screen.Sink.Of(FileName));
    }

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

    // An editable that is not Oahu's own, which needs no loop: it replays its value at once to each observer.
    private sealed class CustomEditable(string current) : IOahuEditable<string>
    {
        public string Current { get; private set; } = current;

        public int Subscribed { get; private set; }

        public void Edit(string value) => Current = value;

        public IDisposable Subscribe(IObserver<string> observer)
        {
            Subscribed++;
            observer.OnNext(Current);
            return new Unsubscribed();
        }

        private sealed class Unsubscribed : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    private sealed class DownloadViewModel : IDownloadViewModel
    {
        public List<string> Calls { get; } = [];

        public StateSource<DownloadStatus> StatusSource { get; } = new(new DownloadStatus.Waiting());

        public EditableSource<string> FileNameSource { get; } = new("a.zip");

        public EventSource<string> MessagesSource { get; } = new();

        public KeyedListSource<PartRow> PartsSource { get; } = new();

        public IOahuState<DownloadStatus> Status => StatusSource;

        public IOahuEditable<string>? FileNameInstead { get; set; }

        public IOahuEditable<string> FileName => FileNameInstead ?? FileNameSource;

        public IOahuEvents<string> Messages => MessagesSource;

        public IOahuKeyedList<PartRow> Parts => PartsSource;

        public Exception? CancelThrows { get; set; }

        public void Cancel()
        {
            Calls.Add("Cancel");
            if (CancelThrows is { } thrown)
                throw thrown;
        }

        public Task SaveTo(Destination destination, CancellationToken cancellation)
        {
            Calls.Add(destination + (cancellation.CanBeCanceled ? " with a token" : " with no token"));
            return Task.CompletedTask;
        }
    }
}

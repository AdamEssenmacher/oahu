using System.Collections;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

/// <summary>
/// The batches of a keyed list that is not Oahu's own: the exporter checks each against the rows it sent before, and
/// sends nothing of one that would not apply. A list whose batches are Oahu's own source's is not checked again.
/// </summary>
public sealed class ExporterCustomListTests
{
    private const int List = 0;

    private const string NotValid = "Stream 0 is a keyed list that is not Oahu's own, and it delivered a batch that does not apply";

    [Fact]
    public void A_custom_lists_valid_batches_reach_the_screen()
    {
        using var host = new LoopHarness();
        var list = new CustomList(new Row("a"), new Row("b"));
        var screen = new Screen(list);

        screen.Exporter.Subscribe(List);
        list.Deliver(Insert(2, "c"), Move(0, 2), Replace(0, "b", "B"), Remove(0));
        list.Deliver(new ListOp<Row>.Clear(), Insert(0, "a"));

        Assert.Equal(3, screen.Sink.Messages.Count);
        Assert.Equal(["a"], screen.Sink.Rows());
        AssertNothingWentWrong(host);
    }

    public static TheoryData<string, ListOp<Row>[], string> BadBatches => new()
    {
        { "an insert past the end", [Insert(3, "c")], "The operation at position 0 of the batch is not valid: the index 3 is not from 0 to 2." },
        { "a key the list has", [Insert(0, "b")], "The operation at position 0 of the batch is not valid: the row at index 1 already has the key of the row it inserts." },
        { "a remove past the end", [Remove(2)], "The operation at position 0 of the batch is not valid: the index 2 is not from 0 to 1." },
        { "a move past the end", [Move(0, 2)], "The operation at position 0 of the batch is not valid: the index 2 is not from 0 to 1." },
        { "a replace that changes the key", [Replace(0, "x", "A")], "The operation at position 0 of the batch is not valid: a replace keeps the key of the row it replaces." },
        { "a null operation", [Insert(2, "c"), null!], "The operation at position 1 of the batch is not valid: it is null." },
        { "a null row", [new ListOp<Row>.Insert(0, null!)], "The operation at position 0 of the batch is not valid: its row is null." },
        { "a key with U+0000", [Insert(0, "c\0")], "The operation at position 0 of the batch is not valid: the row's key \"c\\u0000\" has U+0000 or a lone surrogate at index 1." },
        { "a later operation that is not valid", [Insert(2, "c"), Remove(0), Insert(0, "c")], "The operation at position 2 of the batch is not valid: the row at index 1 already has the key of the row it inserts." },
    };

    [Theory]
    [MemberData(nameof(BadBatches))]
    public void A_batch_that_would_not_apply_is_a_fault_and_nothing_of_it_is_sent(
        string what, ListOp<Row>[] batch, string why)
    {
        using var host = new LoopHarness();
        var list = new CustomList(new Row("a"), new Row("b"));
        var screen = new Screen(list);
        screen.Exporter.Subscribe(List);

        list.Deliver(batch);

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith(NotValid, fault.Message);
        Assert.Equal(why + " Nothing was changed. (Parameter 'batch')", Assert.IsType<ArgumentException>(fault.InnerException).Message);
        Assert.Single(screen.Sink.Messages);
        Assert.NotNull(what);
    }

    [Fact]
    public void A_batch_is_checked_against_the_rows_sent_and_one_that_was_not_sent_changes_nothing()
    {
        using var host = new LoopHarness();
        var list = new CustomList(new Row("a"));
        var screen = new Screen(list);
        screen.Exporter.Subscribe(List);

        // Valid against the list's own rows, but not against what the screen has: the list skipped a batch.
        list.Items = [new Row("a"), new Row("b")];
        list.Deliver(Remove(1));
        Assert.StartsWith(NotValid, Assert.Single(host.Sink.Faults).Message);

        // A batch that was not sent leaves the rows sent as they were: this applies to [a].
        list.Deliver(Insert(1, "c"));
        Assert.Single(host.Sink.Faults);
        Assert.Equal(["a", "c"], screen.Sink.Rows());
    }

    [Fact]
    public void A_replay_need_not_start_with_a_clear_as_each_subscription_starts_from_no_rows()
    {
        using var host = new LoopHarness();
        var list = new CustomList(new Row("a")) { ReplaysWithClear = false };
        var screen = new Screen(list);

        screen.Exporter.Subscribe(List);
        screen.Exporter.Unsubscribe(List);
        screen.Exporter.Subscribe(List);

        Assert.Equal(2, screen.Sink.Messages.Count);
        AssertNothingWentWrong(host);
    }

    [Fact]
    public void Each_exporter_checks_against_what_it_sent()
    {
        using var host = new LoopHarness();
        var list = new CustomList(new Row("a"));
        var first = new Screen(list);
        first.Exporter.Subscribe(List);
        list.Deliver(Insert(1, "b"));
        var second = new Screen(list);
        list.Items = [new Row("a"), new Row("b")];
        second.Exporter.Subscribe(List);

        list.Deliver(Remove(1));

        Assert.Equal(["a"], first.Sink.Rows());
        Assert.Equal(["a"], second.Sink.Rows());
        AssertNothingWentWrong(host);
    }

    [Fact]
    public void What_is_checked_is_what_is_written_as_the_batch_is_read_once()
    {
        using var host = new LoopHarness();
        var list = new CustomList(new Row("a"));
        var screen = new Screen(list);
        screen.Exporter.Subscribe(List);

        // Enumerated once it inserts at 1. Read again by index or count it would insert at 5.
        list.DeliverBatch(new ChangingBatch(Insert(1, "b"), Insert(5, "b")));

        AssertNothingWentWrong(host);
        Assert.Equal(["a", "b"], screen.Sink.Rows());
    }

    [Fact]
    public void A_batch_that_could_not_be_written_leaves_the_rows_sent_as_they_were()
    {
        using var host = new LoopHarness();
        var list = new CustomList(new Row("a"));
        var screen = new Screen(list);
        screen.Exporter.Subscribe(List);

        // Valid, but the row's codec throws: a fault, and nothing is sent.
        list.Deliver(new ListOp<Row>.Insert(1, new Row("b", "boom")));
        Assert.Single(host.Sink.Faults);

        // So the screen does not have b, and inserting it is valid.
        list.Deliver(Insert(1, "b"));
        Assert.Single(host.Sink.Faults);
        Assert.Equal(["a", "b"], screen.Sink.Rows());
    }

    [Theory]
    [InlineData("an empty batch")]
    [InlineData("a null batch")]
    public void A_batch_the_wire_format_has_no_bytes_for_is_a_fault_and_changes_nothing(string what)
    {
        using var host = new LoopHarness();
        var list = new CustomList(new Row("a"));
        var screen = new Screen(list);
        screen.Exporter.Subscribe(List);

        list.DeliverBatch(what == "an empty batch" ? [] : null!);
        list.Deliver(Insert(1, "b"));

        Assert.Single(host.Sink.Faults);
        Assert.Equal(["a", "b"], screen.Sink.Rows());
    }

    [Fact]
    public void A_list_that_passes_the_exporters_observer_on_to_an_Oahu_source_is_not_checked_again()
    {
        using var host = new LoopHarness();
        var readsByList = new List<int>();
        foreach (var kind in new[] { "the source", "a list that passes the observer on", "a list of its own" })
        {
            var reads = new KeyReads();
            var source = new KeyedListSource<CountedRow>();
            IOahuKeyedList<CountedRow> list = kind switch
            {
                "the source" => source,
                "a list that passes the observer on" => new PassesOn(source),
                _ => new WrapsObserver<CountedRow>(source),
            };
            var exporter = new ListExporter<CountedRow>(list, static (writer, row) => writer.WriteString(row.Key));
            exporter.Connect(new RecordingSink());
            source.Apply([new ListOp<CountedRow>.Insert(0, new CountedRow("a", reads))]);

            // Only what the replay to the screen reads, then only what the delivery to it reads.
            reads.Count = 0;
            exporter.Subscribe(List);
            readsByList.Add(reads.Count);
            source.Apply([new ListOp<CountedRow>.Insert(1, new CountedRow("b", reads))]);
            reads.Count = 0;
            host.Dispatcher.RunPosted();
            readsByList.Add(reads.Count);
        }

        // An Oahu source's batches, passed on as they are, cost no more than the source's own, in the replay and after
        // it. A list that observes the source itself and sends batches of its own is checked: the key is read for
        // the check too.
        Assert.Equal(readsByList[0..2], readsByList[2..4]);
        Assert.True(readsByList[4] > readsByList[0], $"Key reads: {string.Join(", ", readsByList)}");
        Assert.True(readsByList[5] > readsByList[1], $"Key reads: {string.Join(", ", readsByList)}");
        AssertNothingWentWrong(host);
    }

    [Fact]
    public void A_list_that_observes_an_Oahu_source_and_sends_batches_of_its_own_is_checked()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        source.Apply([Insert(0, "a")]);
        var list = new WrapsObserver<Row>(source) { ShiftsIndexes = true };
        var screen = new Screen(list);
        screen.Exporter.Subscribe(List);

        source.Apply([Insert(1, "b")]);
        host.Dispatcher.RunPosted();

        Assert.StartsWith(NotValid, Assert.Single(host.Sink.Faults).Message);
        Assert.Equal(["a"], screen.Sink.Rows());
    }

    private static void AssertNothingWentWrong(LoopHarness host)
    {
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    private static ListOp<Row> Insert(int index, string key) => new ListOp<Row>.Insert(index, new Row(key));

    private static ListOp<Row> Remove(int index) => new ListOp<Row>.Remove(index);

    private static ListOp<Row> Move(int from, int to) => new ListOp<Row>.Move(from, to);

    private static ListOp<Row> Replace(int index, string key, string text) =>
        new ListOp<Row>.Replace(index, new Row(key, text));

    public sealed record Row(string Key, string Text = "") : IOahuKeyed;

    // A row that counts the reads of its key.
    private sealed class CountedRow(string key, KeyReads reads) : IOahuKeyed
    {
        public string Key
        {
            get
            {
                reads.Count++;
                return key;
            }
        }
    }

    private sealed class KeyReads
    {
        public int Count { get; set; }
    }

    // A keyed list that is not Oahu's own, which delivers what the test gives it.
    private sealed class CustomList(params Row[] rows) : IOahuKeyedList<Row>
    {
        private readonly List<IObserver<IReadOnlyList<ListOp<Row>>>> _observers = [];

        public IReadOnlyList<Row> Items { get; set; } = rows;

        public bool ReplaysWithClear { get; set; } = true;

        public void Deliver(params ListOp<Row>[] batch) => DeliverBatch(batch);

        public void DeliverBatch(IReadOnlyList<ListOp<Row>> batch)
        {
            foreach (var observer in _observers.ToArray())
                observer.OnNext(batch);
        }

        public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<Row>>> observer)
        {
            _observers.Add(observer);
            var replay = new List<ListOp<Row>>();
            if (ReplaysWithClear)
                replay.Add(new ListOp<Row>.Clear());
            for (var i = 0; i < Items.Count; i++)
                replay.Add(new ListOp<Row>.Insert(i, Items[i]));
            observer.OnNext(replay);
            return new Subscription(this, observer);
        }

        private sealed class Subscription(CustomList list, IObserver<IReadOnlyList<ListOp<Row>>> observer) : IDisposable
        {
            public void Dispose() => list._observers.Remove(observer);
        }
    }

    // A list that is not Oahu's own, which passes the exporter's observer on to an Oahu source.
    private sealed class PassesOn(KeyedListSource<CountedRow> source) : IOahuKeyedList<CountedRow>
    {
        public IReadOnlyList<CountedRow> Items => source.Items;

        public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<CountedRow>>> observer) => source.Subscribe(observer);
    }

    // A list that is not Oahu's own, which observes an Oahu source itself and sends what it receives, as a list of its
    // own. One that shifts indexes sends batches that do not apply.
    private sealed class WrapsObserver<T>(KeyedListSource<T> source) : IOahuKeyedList<T>
        where T : IOahuKeyed
    {
        public bool ShiftsIndexes { get; set; }

        public IReadOnlyList<T> Items => source.Items;

        public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<T>>> observer) =>
            source.Subscribe(new Forwarding(this, observer));

        private sealed class Forwarding(WrapsObserver<T> list, IObserver<IReadOnlyList<ListOp<T>>> observer)
            : IObserver<IReadOnlyList<ListOp<T>>>
        {
            private bool _replayed;

            public void OnNext(IReadOnlyList<ListOp<T>> batch)
            {
                if (list.ShiftsIndexes && _replayed)
                {
                    batch = [.. batch.Select(operation => operation is ListOp<T>.Insert(var index, var row)
                        ? new ListOp<T>.Insert(index + 1, row)
                        : operation)];
                }

                _replayed = true;
                observer.OnNext([.. batch]);
            }

            public void OnCompleted() => observer.OnCompleted();

            public void OnError(Exception error) => observer.OnError(error);
        }
    }

    // A batch whose enumeration gives one operation, and whose count and indexer give another.
    private sealed class ChangingBatch(ListOp<Row> enumerated, ListOp<Row> indexed) : IReadOnlyList<ListOp<Row>>
    {
        public int Count => 1;

        public ListOp<Row> this[int index] => indexed;

        public IEnumerator<ListOp<Row>> GetEnumerator()
        {
            yield return enumerated;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class Screen
    {
        public Screen(IOahuKeyedList<Row> list)
        {
            Exporter = new ListExporter<Row>(list, static (writer, row) =>
            {
                if (row.Text == "boom")
                    throw new InvalidOperationException("The codec broke.");
                writer.WriteString(row.Key);
                writer.WriteString(row.Text);
            });
            Exporter.Connect(Sink);
        }

        public RecordingSink Sink { get; } = new();

        public ListExporter<Row> Exporter { get; }
    }

    private sealed class ListExporter<T>(IOahuKeyedList<T> list, Action<OahuWriter, T> writeRow) : OahuExporter
        where T : IOahuKeyed
    {
        protected override IDisposable OpenStream(int stream) => stream switch
        {
            List => ForwardList(stream, list, writeRow),
            _ => throw UnknownStream(stream),
        };

        protected override void CallMember(int member, ReadOnlySpan<byte> argument) => throw UnknownMember(member);
    }

    private sealed class RecordingSink : IOahuSink
    {
        public List<byte[]> Messages { get; } = [];

        public void Receive(int stream, ReadOnlySpan<byte> message) => Messages.Add(message.ToArray());

        // The keys of the rows the screen holds after applying every batch it received.
        public List<string> Rows()
        {
            var keys = new List<string>();
            foreach (var bytes in Messages)
            {
                var reader = new OahuReader(bytes);
                var batch = reader.ReadBatch(static (ref OahuReader reader) =>
                {
                    var key = reader.ReadString();
                    reader.ReadString();
                    return new Row(key);
                });
                foreach (var operation in batch)
                {
                    switch (operation)
                    {
                        case ListOp<Row>.Insert(var index, var row):
                            keys.Insert(index, row.Key);
                            break;
                        case ListOp<Row>.Remove(var index):
                            keys.RemoveAt(index);
                            break;
                        case ListOp<Row>.Move(var from, var to):
                            var moved = keys[from];
                            keys.RemoveAt(from);
                            keys.Insert(to, moved);
                            break;
                        case ListOp<Row>.Replace(var index, var row):
                            keys[index] = row.Key;
                            break;
                        case ListOp<Row>.Clear:
                            keys.Clear();
                            break;
                    }
                }
            }

            return keys;
        }
    }
}

using AdamE.Oahu.Tests.Loop;
using Xunit;
using Batch = System.Collections.Generic.IReadOnlyList<AdamE.Oahu.ListOp<AdamE.Oahu.Tests.Sources.ConnectedKeyedListTests.Row>>;
using Op = AdamE.Oahu.ListOp<AdamE.Oahu.Tests.Sources.ConnectedKeyedListTests.Row>;

namespace AdamE.Oahu.Tests.Sources;

public sealed class ConnectedKeyedListTests
{
    private static readonly Row A = new("a", "A");
    private static readonly Row B = new("b", "B");
    private static readonly Row C = new("c", "C");

    [Fact]
    public void A_null_argument_throws_and_names_it()
    {
        Assert.Equal("read", Assert.Throws<ArgumentNullException>(
            () => KeyedListSource<Row>.FromConnection(null!, _ => new Stop(() => { }))).ParamName);
        Assert.Equal("connect", Assert.Throws<ArgumentNullException>(
            () => KeyedListSource<Row>.FromConnection(() => [], null!)).ParamName);
    }

    [Fact]
    public void The_first_observer_reads_then_connects_then_receives_the_rows_as_a_replay()
    {
        using var host = new LoopHarness();
        var store = new Store(A, B);
        var source = store.Source();
        var observer = new RecordingObserver<Batch>("observer", store.Log);

        using var subscription = source.Subscribe(observer);

        Assert.Equal(["read", "connect", "observer:" + observer.Values[0]], store.Log);
        Assert.Equal([new Op.Clear(), new Op.Insert(0, A), new Op.Insert(1, B)], Assert.Single(observer.Values));
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Changes_the_connection_applies_reach_the_observer_in_a_later_turn()
    {
        using var host = new LoopHarness();
        var store = new Store(A);
        var source = store.Source();
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);

        store.Add(B);
        Assert.Equal([A, B], source.Items);
        Assert.Single(observer.Values);
        host.Dispatcher.RunPosted();

        Assert.Equal([new Op.Insert(1, B)], observer.Values[1]);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void It_connects_once_for_all_its_observers_and_disconnects_at_the_last_ones_dispose()
    {
        using var host = new LoopHarness();
        var store = new Store(A);
        var source = store.Source();

        var first = source.Subscribe(new RecordingObserver<Batch>());
        var second = source.Subscribe(new RecordingObserver<Batch>());
        Assert.Equal(["read", "connect"], store.Log);

        first.Dispose();
        first.Dispose();
        Assert.Equal(["read", "connect"], store.Log);
        Assert.True(store.IsConnected);
        second.Dispose();
        Assert.Equal(["read", "connect", "disconnect"], store.Log);
        Assert.False(store.IsConnected);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Unconnected_its_rows_are_read_afresh_at_each_read_and_connected_they_are_its_own()
    {
        using var host = new LoopHarness();
        var store = new Store(A);
        var source = store.Source();

        Assert.Equal([A], source.Items);
        store.Rows.Add(B);
        Assert.Equal([A, B], source.Items);
        Assert.Equal(1, source.IndexOf("b"));
        Assert.Equal(-1, source.IndexOf("c"));
        Assert.Equal(4, store.Reads);
        Assert.Equal(0, store.Connects);

        using (source.Subscribe(new RecordingObserver<Batch>()))
        {
            var reads = store.Reads;
            Assert.Equal([A, B], source.Items);
            Assert.Equal(1, source.IndexOf("b"));
            Assert.Equal(reads, store.Reads);
        }

        // Disconnected: read afresh again, and a change made with no signal is seen.
        store.Rows.Remove(A);
        Assert.Equal([B], source.Items);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Unconnected_a_row_read_that_is_not_valid_throws_to_the_reader()
    {
        var store = new Store(A, new Row("a", "again"));
        var source = store.Source();

        Assert.Equal("rows", Assert.Throws<ArgumentException>(() => source.Items).ParamName);
        Assert.Equal("rows", Assert.Throws<ArgumentException>(() => source.IndexOf("a")).ParamName);
    }

    [Fact]
    public void A_batch_connect_applies_as_it_connects_is_in_the_replay_and_queues_nothing()
    {
        using var host = new LoopHarness();
        var store = new Store(A) { ReplaysAsItConnects = true };
        var source = store.Source();
        var observer = new RecordingObserver<Batch>();

        using var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.Equal([new Op.Clear(), new Op.Insert(0, A)], Assert.Single(observer.Values));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_new_connection_after_a_disconnect_reads_again_and_replays_the_rows_as_they_are_then()
    {
        using var host = new LoopHarness();
        var store = new Store(A, B);
        var source = store.Source();
        source.Subscribe(new RecordingObserver<Batch>()).Dispose();

        // Changed while it was not connected: nothing tells the source.
        store.Rows.Clear();
        store.Rows.AddRange([C, A]);
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.Equal(["read", "connect", "disconnect", "read", "connect"], store.Log);
        Assert.Equal([new Op.Clear(), new Op.Insert(0, C), new Op.Insert(1, A)], Assert.Single(observer.Values));
        store.Add(B);
        host.Dispatcher.RunPosted();
        Assert.Equal([new Op.Insert(2, B)], observer.Values[1]);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void What_read_throws_goes_to_the_subscriber_and_nothing_is_subscribed_or_connected()
    {
        using var host = new LoopHarness();
        var store = new Store(A) { ReadThrows = true };
        var source = store.Source();

        Assert.Throws<ReadFailed>(() => source.Subscribe(new RecordingObserver<Batch>()));

        Assert.Equal(0, store.Connects);
        Assert.Equal(0, source.ObserverCount);
        Assert.Equal(0, source.SubscriptionCount);

        store.ReadThrows = false;
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        Assert.Equal([new Op.Clear(), new Op.Insert(0, A)], Assert.Single(observer.Values));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void What_connect_throws_goes_to_the_subscriber_and_a_later_subscribe_reads_and_connects_again()
    {
        using var host = new LoopHarness();
        var store = new Store(A) { ConnectThrows = true };
        var source = store.Source();

        Assert.Throws<ReadFailed>(() => source.Subscribe(new RecordingObserver<Batch>()));
        Assert.Equal(0, source.ObserverCount);
        Assert.Equal(0, source.SubscriptionCount);
        Assert.False(store.IsConnected);

        store.ConnectThrows = false;
        store.Rows.Add(B);
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);

        Assert.Equal(["read", "connect", "read", "connect"], store.Log);
        Assert.Equal([new Op.Clear(), new Op.Insert(0, A), new Op.Insert(1, B)], Assert.Single(observer.Values));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_connect_that_returns_null_is_refused_and_nothing_is_subscribed()
    {
        using var host = new LoopHarness();
        var source = KeyedListSource<Row>.FromConnection(() => [A], _ => null!);

        var refusal = Assert.Throws<InvalidOperationException>(() => source.Subscribe(new RecordingObserver<Batch>()));

        Assert.Contains("returned null", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(0, source.ObserverCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_connection_that_throws_as_it_is_disposed_is_a_fault_not_thrown_to_the_caller()
    {
        using var host = new LoopHarness();
        var failure = new ReadFailed();
        var source = KeyedListSource<Row>.FromConnection(() => [A], _ => new Stop(() => throw failure));
        var subscription = source.Subscribe(new RecordingObserver<Batch>());

        subscription.Dispose();

        Assert.Same(failure, Assert.Single(host.Sink.Faults));
        Assert.Equal(0, source.ObserverCount);
    }

    [Fact]
    public void A_subscribe_from_read_from_connect_or_from_the_disconnect_is_refused()
    {
        using var host = new LoopHarness();
        KeyedListSource<Row>? source = null;
        Exception? fromRead = null;
        Exception? fromConnect = null;
        Exception? fromDisconnect = null;
        bool readAsked = false, connectAsked = false;
        // Each asks once, so that a subscribe that is not refused does not recurse.
        source = KeyedListSource<Row>.FromConnection(
            () =>
            {
                if (!readAsked)
                {
                    readAsked = true;
                    fromRead = Record.Exception(() => source!.Subscribe(new RecordingObserver<Batch>()));
                }

                return [A];
            },
            _ =>
            {
                if (!connectAsked)
                {
                    connectAsked = true;
                    fromConnect = Record.Exception(() => source!.Subscribe(new RecordingObserver<Batch>()));
                }

                return new Stop(() => fromDisconnect ??= Record.Exception(() => source!.Subscribe(new RecordingObserver<Batch>())));
            });

        source.Subscribe(new RecordingObserver<Batch>()).Dispose();

        Assert.IsType<InvalidOperationException>(fromRead);
        Assert.IsType<InvalidOperationException>(fromConnect);
        Assert.IsType<InvalidOperationException>(fromDisconnect);
        Assert.Equal(0, source.ObserverCount);
        Assert.Equal(0, source.SubscriptionCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Unconnected_a_change_is_refused_before_it_binds_or_changes_anything()
    {
        using var host = new LoopHarness();
        var store = new Store(A);
        var source = store.Source();

        // Never connected, and not bound: an append at the count of the rows readers see, and an insert at 0.
        AssertRefused(() => source.Apply([new Op.Insert(1, B)]));
        AssertRefused(() => source.Apply([new Op.Insert(0, B)]));
        AssertRefused(() => source.Reconcile([B]));
        AssertRefused(() => source.Apply([]));
        Assert.Equal([A], source.Items);

        // Bound by a first subscription, then disconnected: refused again, and the next connection reads the store.
        source.Subscribe(new RecordingObserver<Batch>()).Dispose();
        AssertRefused(() => source.Reconcile([B]));
        AssertRefused(() => source.Apply([new Op.Insert(1, B)]));
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        Assert.Equal([new Op.Clear(), new Op.Insert(0, A)], Assert.Single(observer.Values));
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);

        static void AssertRefused(Action change) =>
            Assert.StartsWith(
                "A keyed-list source made with KeyedListSource<T>.FromConnection was changed while it was not connected",
                Assert.Throws<InvalidOperationException>(change).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unconnected_a_change_off_the_loops_thread_of_a_bound_source_is_a_fault()
    {
        using var host = new LoopHarness();
        var source = new Store(A).Source();
        source.Subscribe(new RecordingObserver<Batch>()).Dispose();

        Assert.IsType<OahuFaultException>(OtherThread.Catch(() => source.Reconcile([B])));

        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void A_change_from_the_disconnect_is_applied()
    {
        using var host = new LoopHarness();
        KeyedListSource<Row>? source = null;
        source = KeyedListSource<Row>.FromConnection(() => [A], _ => new Stop(() => source!.Reconcile([B])));

        source.Subscribe(new RecordingObserver<Batch>()).Dispose();

        Assert.Equal([A], source.Items);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unconnected_a_subscribe_or_a_read_from_read_as_it_is_read_is_refused(bool lazily)
    {
        using var host = new LoopHarness();
        KeyedListSource<Row>? source = null;
        var asks = new List<Func<object>>();
        var thrown = new List<Exception?>();
        // As the read function runs, or as what it returns is enumerated. Each asks once, so that one that is not
        // refused does not recurse.
        source = KeyedListSource<Row>.FromConnection(lazily ? Lazily : Eagerly, _ => new Stop(() => { }));

        asks.AddRange([() => source.Subscribe(new RecordingObserver<Batch>()), () => source.Items, () => source.IndexOf("a")]);
        Assert.Equal([A], source.Items);
        asks.AddRange([() => source.Subscribe(new RecordingObserver<Batch>()), () => source.Items, () => source.IndexOf("a")]);
        Assert.Equal(0, source.IndexOf("a"));

        Assert.Equal(6, thrown.Count);
        Assert.All(thrown, exception => Assert.IsType<InvalidOperationException>(exception));
        Assert.Equal(0, source.ObserverCount);
        Assert.Equal(0, source.SubscriptionCount);
        Assert.Empty(host.Sink.Faults);

        // Once read, it is read and subscribed to as before.
        Assert.Equal([A], source.Items);
        using var subscription = source.Subscribe(new RecordingObserver<Batch>());
        Assert.Equal(1, source.ObserverCount);

        IEnumerable<Row> Eagerly()
        {
            Ask();
            return [A];
        }

        IEnumerable<Row> Lazily()
        {
            Ask();
            yield return A;
        }

        void Ask()
        {
            foreach (var ask in asks)
                thrown.Add(Record.Exception(ask));
            asks.Clear();
        }
    }

    [Fact]
    public void A_read_that_returns_null_is_refused_to_the_reader_and_the_subscriber_and_nothing_is_subscribed()
    {
        using var host = new LoopHarness();
        var connects = 0;
        var source = KeyedListSource<Row>.FromConnection(() => null!, _ =>
        {
            connects++;
            return new Stop(() => { });
        });

        foreach (var use in new Action[]
                 {
                     () => _ = source.Items, () => source.IndexOf("a"),
                     () => source.Subscribe(new RecordingObserver<Batch>()),
                 })
        {
            Assert.StartsWith(
                "The read function of a keyed-list source made with KeyedListSource<T>.FromConnection returned null",
                Assert.Throws<InvalidOperationException>(use).Message, StringComparison.Ordinal);
        }

        Assert.Equal(0, connects);
        Assert.Equal(0, source.ObserverCount);
        Assert.Equal(0, source.SubscriptionCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_connect_over_a_system_changed_on_another_thread_closes_the_gap_after_read_by_reconciling(
        bool reconciles)
    {
        using var host = new LoopHarness();
        var store = new Store(A);
        Action<Batch>? listener = null;
        var source = KeyedListSource<Row>.FromConnection(store.Snapshot, source =>
        {
            // A worker changes the system after read gave its rows and before connect listens: no one is told.
            OtherThread.Catch(() => store.Rows.Add(B));
            listener = source.Apply;
            if (reconciles)
                source.Reconcile(store.Snapshot());
            return new Stop(() => listener = null);
        });
        var observer = new RecordingObserver<Batch>();

        using var subscription = source.Subscribe(observer);

        Row[] expected = reconciles ? [A, B] : [A];
        Assert.Equal([new Op.Clear(), .. expected.Select((row, index) => (Op)new Op.Insert(index, row))], Assert.Single(observer.Values));
        Assert.Equal(expected, source.Items);
        Assert.NotNull(listener);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_batch_the_connection_applies_off_the_loops_thread_is_a_fault_that_changes_nothing()
    {
        using var host = new LoopHarness();
        var store = new Store(A);
        var source = store.Source();
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);

        var thrown = OtherThread.Catch(() => store.Add(B));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal([A], source.Items);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_subscribe_on_a_thread_with_no_loop_throws_and_neither_reads_nor_connects()
    {
        var store = new Store(A);
        var source = store.Source();

        Assert.Throws<InvalidOperationException>(() => source.Subscribe(new RecordingObserver<Batch>()));

        Assert.Empty(store.Log);
    }

    public sealed record Row(string Key, string Text) : IOahuKeyed;

    private sealed class ReadFailed : Exception;

    private sealed class Stop(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }

    // Rows held elsewhere, which apply each change to the source they are connected to.
    private sealed class Store(params Row[] rows)
    {
        private KeyedListSource<Row>? _connected;

        public List<Row> Rows { get; } = [.. rows];

        public List<string> Log { get; } = [];

        public int Reads { get; private set; }

        public int Connects { get; private set; }

        public bool ReadThrows { get; set; }

        public bool ConnectThrows { get; set; }

        public bool ReplaysAsItConnects { get; set; }

        public bool IsConnected => _connected is not null;

        public KeyedListSource<Row> Source() => KeyedListSource<Row>.FromConnection(Read, Connect);

        public void Add(Row row)
        {
            Rows.Add(row);
            _connected?.Apply([new Op.Insert(Rows.Count - 1, row)]);
        }

        public IEnumerable<Row> Snapshot() => [.. Rows];

        private IEnumerable<Row> Read()
        {
            Reads++;
            Log.Add("read");
            return ReadThrows ? throw new ReadFailed() : [.. Rows];
        }

        private IDisposable Connect(KeyedListSource<Row> source)
        {
            Connects++;
            Log.Add("connect");
            if (ConnectThrows)
                throw new ReadFailed();
            if (ReplaysAsItConnects)
            {
                // As a system that sends its rows as adds as it connects.
                source.Reconcile([]);
                source.Apply([.. Rows.Select((row, index) => (Op)new Op.Insert(index, row))]);
            }

            _connected = source;
            return new Stop(() =>
            {
                Log.Add("disconnect");
                _connected = null;
            });
        }
    }
}

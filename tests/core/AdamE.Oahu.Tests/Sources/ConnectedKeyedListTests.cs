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
    public void The_source_itself_refuses_every_change_connected_or_not_before_it_binds_or_changes_anything()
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

        // Connected: refused too, and the connection changes it.
        var observer = new RecordingObserver<Batch>();
        using (source.Subscribe(observer))
        {
            AssertRefused(() => source.Reconcile([B]));
            AssertRefused(() => source.Apply([new Op.Insert(1, B)]));
            Assert.Equal([A], source.Items);
            store.Add(B);
            Assert.Equal([A, B], source.Items);
        }

        // Disconnected: refused again.
        AssertRefused(() => source.Apply([new Op.Insert(2, C)]));
        Assert.Empty(host.Sink.Faults);

        static void AssertRefused(Action change) =>
            Assert.StartsWith(
                "A keyed-list source made with KeyedListSource<T>.FromConnection was changed through Apply, Reconcile or Update of the source itself",
                Assert.Throws<InvalidOperationException>(change).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_of_the_source_itself_off_the_loops_thread_once_it_is_bound_is_a_fault()
    {
        using var host = new LoopHarness();
        var source = new Store(A).Source();
        source.Subscribe(new RecordingObserver<Batch>()).Dispose();

        Assert.IsType<OahuFaultException>(OtherThread.Catch(() => source.Reconcile([B])));

        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
    }

    [Theory]
    [InlineData("insert")]
    [InlineData("replace")]
    [InlineData("remove")]
    public void A_change_posted_before_a_disconnect_and_run_after_a_reconnect_is_ignored(string change)
    {
        using var host = new LoopHarness();
        var store = new Store(A, B);
        var source = store.Source();
        var first = source.Subscribe(new RecordingObserver<Batch>());
        var connection = store.Connection!;

        // The system changes, and its adapter posts the change to the loop; the screen goes and comes back first.
        Op posted;
        switch (change)
        {
            case "insert":
                store.Rows.Add(C);
                posted = new Op.Insert(2, C);
                break;
            case "replace":
                store.Rows[0] = A with { Text = "A2" };
                posted = new Op.Replace(0, store.Rows[0]);
                break;
            default:
                store.Rows.RemoveAt(1);
                posted = new Op.Remove(1);
                break;
        }

        host.Dispatcher.TryPost(() => connection.Apply([posted]));
        first.Dispose();
        var observer = new RecordingObserver<Batch>();
        using var second = source.Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.NotSame(connection, store.Connection);
        Assert.False(connection.IsConnected);
        Assert.Equal(store.Rows, source.Items);
        Assert.Single(observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_connect_over_a_system_that_posts_its_notices_reconciles_to_a_fresh_snapshot_at_each_notice()
    {
        using var host = new LoopHarness();
        var store = new Store(A);
        var source = KeyedListSource<Row>.FromConnection(store.Snapshot, connection =>
        {
            // The system tells of each change by a post to the loop. One is posted after connect listens and before
            // the snapshot below is taken: the snapshot holds it, and the notice arrives after.
            void Notice() => host.Dispatcher.TryPost(() => connection.Reconcile(store.Snapshot()));
            OtherThread.Catch(() =>
            {
                store.Rows.Add(B);
                Notice();
            });
            connection.Reconcile(store.Snapshot());
            return new Stop(() => { });
        });
        var observer = new RecordingObserver<Batch>();

        using var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.Equal([A, B], source.Items);
        Assert.Single(observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_change_whose_reading_ends_the_connection_and_connects_again_is_ignored(bool reconciles)
    {
        using var host = new LoopHarness();
        var store = new Store(A);
        var source = store.Source();
        var first = source.Subscribe(new RecordingObserver<Batch>());
        var connection = store.Connection!;
        var observer = new RecordingObserver<Batch>();
        IDisposable? second = null;
        // As the change is read: the screen goes, the store changes, and the screen comes back, connecting again.
        void Reconnect()
        {
            first.Dispose();
            store.Rows.Clear();
            store.Rows.Add(C);
            second = source.Subscribe(observer);
        }

        if (reconciles)
            connection.Reconcile(Rows());
        else
            connection.Apply(new Reading(Reconnect, new Op.Insert(1, B)));

        Assert.False(connection.IsConnected);
        Assert.Equal([C], source.Items);
        Assert.Equal([new Op.Clear(), new Op.Insert(0, C)], Assert.Single(observer.Values));
        host.Dispatcher.RunPosted();
        Assert.Single(observer.Values);
        Assert.Empty(host.Sink.Faults);
        second!.Dispose();

        IEnumerable<Row> Rows()
        {
            Reconnect();
            yield return A;
        }
    }

    [Fact]
    public void A_dead_connection_used_off_the_loops_thread_is_a_fault()
    {
        using var host = new LoopHarness();
        var store = new Store(A);
        var source = store.Source();
        source.Subscribe(new RecordingObserver<Batch>()).Dispose();
        var dead = store.LastConnection!;

        Assert.IsType<OahuFaultException>(OtherThread.Catch(() => dead.Apply([new Op.Insert(1, B)])));
        Assert.IsType<OahuFaultException>(OtherThread.Catch(() => dead.Reconcile([B])));

        Assert.Equal(2, host.Sink.Faults.Count);
    }

    [Fact]
    public void A_dead_connection_does_not_read_its_input_and_still_refuses_null()
    {
        using var host = new LoopHarness();
        var store = new Store(A);
        var source = store.Source();
        source.Subscribe(new RecordingObserver<Batch>()).Dispose();
        var dead = store.LastConnection!;
        using var again = source.Subscribe(new RecordingObserver<Batch>());

        // Work queued before the disconnect, whose batch and rows read a store the old adapter has disposed since.
        dead.Apply(new Reading(() => throw new ObjectDisposedException("store"), new Op.Insert(1, B)));
        dead.Reconcile(GoneRows());

        Assert.Equal("batch", Assert.Throws<ArgumentNullException>(() => dead.Apply(null!)).ParamName);
        Assert.Equal("rows", Assert.Throws<ArgumentNullException>(() => dead.Reconcile(null!)).ParamName);
        Assert.Equal([A], source.Items);
        Assert.Empty(host.Sink.Faults);

        static IEnumerable<Row> GoneRows()
        {
            throw new ObjectDisposedException("store");
#pragma warning disable CS0162 // An iterator needs a yield.
            yield break;
#pragma warning restore CS0162
        }
    }

    [Fact]
    public void A_change_made_as_the_connection_is_disposed_is_ignored()
    {
        using var host = new LoopHarness();
        bool? connectedAsDisposed = null;
        var source = KeyedListSource<Row>.FromConnection(() => [A], connection => new Stop(() =>
        {
            connectedAsDisposed = connection.IsConnected;
            connection.Reconcile([B]);
            connection.Apply([new Op.Insert(1, B)]);
        }));
        var observer = new RecordingObserver<Batch>();

        source.Subscribe(observer).Dispose();

        Assert.False(connectedAsDisposed);
        Assert.Equal([A], source.Items);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Single(observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_connect_that_throws_leaves_its_connection_dead()
    {
        using var host = new LoopHarness();
        KeyedListSource<Row>.Connection? given = null;
        var source = KeyedListSource<Row>.FromConnection(() => [A], connection =>
        {
            given = connection;
            throw new ReadFailed();
        });

        Assert.Throws<ReadFailed>(() => source.Subscribe(new RecordingObserver<Batch>()));

        Assert.False(given!.IsConnected);
        given.Apply([new Op.Insert(1, B)]);
        given.Reconcile([B]);
        Assert.Equal([A], source.Items);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Each_connection_is_a_new_object_live_from_connect_until_the_disconnect()
    {
        using var host = new LoopHarness();
        var store = new Store(A);
        var source = store.Source();

        var subscription = source.Subscribe(new RecordingObserver<Batch>());
        var first = store.LastConnection!;
        Assert.True(store.ConnectedAsConnecting);
        Assert.True(first.IsConnected);
        Assert.Equal([A], first.Items);
        subscription.Dispose();
        Assert.False(first.IsConnected);

        // Dead, its rows are those any reader sees.
        store.Rows.Add(B);
        Assert.Equal([A, B], first.Items);

        using var again = source.Subscribe(new RecordingObserver<Batch>());
        Assert.NotSame(first, store.LastConnection);
        Assert.True(store.LastConnection!.IsConnected);
        Assert.False(first.IsConnected);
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
        var source = KeyedListSource<Row>.FromConnection(store.Snapshot, connection =>
        {
            // A worker changes the system after read gave its rows and before connect listens: no one is told.
            OtherThread.Catch(() => store.Rows.Add(B));
            listener = connection.Apply;
            if (reconciles)
                connection.Reconcile(store.Snapshot());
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

    [Fact]
    public void A_settle_hook_runs_before_a_read_on_the_loops_thread_while_connected_and_not_otherwise()
    {
        using var host = new LoopHarness();
        var store = new Settling(A);
        var source = store.Source();

        // While it has no subscription it is not connected, and there is no hook.
        Assert.Equal([A], source.Items);
        Assert.Equal(0, store.Settles);

        var subscription = source.Subscribe(new RecordingObserver<Batch>());
        var connected = store.Settles;
        store.Pending = B;
        Assert.Equal([A, B], source.Items);
        Assert.Equal(connected + 1, store.Settles);
        store.Pending = C;
        Assert.Equal(2, source.IndexOf("c"));
        Assert.Equal(connected + 2, store.Settles);

        // A read on another thread gives the rows as they are.
        IReadOnlyList<Row>? rows = null;
        Assert.Null(OtherThread.Catch(() => rows = source.Items));
        Assert.Equal(connected + 2, store.Settles);

        subscription.Dispose();
        _ = source.Items;
        Assert.Equal(connected + 2, store.Settles);
        host.Dispatcher.RunPosted();
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void The_hook_runs_before_a_second_subscribers_replay_and_what_it_applies_is_in_that_replay()
    {
        using var host = new LoopHarness();
        var store = new Settling(A);
        var source = store.Source();
        var first = new RecordingObserver<Batch>();
        using var firstSubscription = source.Subscribe(first);

        store.Pending = B;
        var second = new RecordingObserver<Batch>();
        using var secondSubscription = source.Subscribe(second);

        Assert.Equal([new Op.Clear(), new Op.Insert(0, A), new Op.Insert(1, B)], Assert.Single(second.Values));
        host.Dispatcher.RunPosted();
        Assert.Equal([new Op.Insert(1, B)], first.Values[1]);
        Assert.Single(second.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void What_the_hook_throws_before_a_second_subscribers_replay_goes_to_it_and_the_first_subscription_stays()
    {
        using var host = new LoopHarness();
        var store = new Settling(A);
        var source = store.Source();
        using var first = source.Subscribe(new RecordingObserver<Batch>());

        store.Throws = true;
        var second = new RecordingObserver<Batch>();
        Assert.Throws<ReadFailed>(() => source.Subscribe(second));

        Assert.Empty(second.Values);
        Assert.Equal((1, 1), (source.ObserverCount, source.SubscriptionCount));
        Assert.Equal((1, 0), (store.Connects, store.Stops));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void What_the_hook_throws_for_the_first_subscriber_goes_to_it_and_what_connect_returned_is_disposed()
    {
        using var host = new LoopHarness();
        var store = new Settling(A) { Throws = true };
        var source = store.Source();
        var observer = new RecordingObserver<Batch>();

        Assert.Throws<ReadFailed>(() => source.Subscribe(observer));

        Assert.Empty(observer.Values);
        Assert.Equal((0, 0), (source.ObserverCount, source.SubscriptionCount));
        Assert.Equal((1, 1), (store.Connects, store.Stops));

        store.Throws = false;
        using var subscription = source.Subscribe(observer);
        Assert.Equal((2, 1), (store.Connects, store.Stops));
        Assert.Equal([new Op.Clear(), new Op.Insert(0, A)], Assert.Single(observer.Values));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void In_the_delivery_the_hook_runs_before_the_batch_is_built_and_what_it_applies_rides_in_that_delivery()
    {
        using var host = new LoopHarness();
        var store = new Settling(A);
        var source = store.Source();
        var first = new RecordingObserver<Batch>();
        var second = new RecordingObserver<Batch>();
        using var firstSubscription = source.Subscribe(first);
        using var secondSubscription = source.Subscribe(second);

        store.Add(B);
        store.Pending = C;
        var before = store.Settles;
        host.Dispatcher.RunPosted();

        // One delivery, which ran the hook once, and each observer received its batch once.
        Assert.Equal(before + 1, store.Settles);
        Assert.Equal([new Op.Insert(1, B), new Op.Insert(2, C)], first.Values[1]);
        Assert.Equal([new Op.Insert(1, B), new Op.Insert(2, C)], second.Values[1]);
        Assert.Equal((2, 2), (first.Values.Count, second.Values.Count));
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void What_the_hook_throws_in_the_delivery_is_a_fault_and_the_source_is_no_longer_queued()
    {
        using var host = new LoopHarness();
        var store = new Settling(A);
        var source = store.Source();
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);

        store.Add(B);
        store.Throws = true;
        host.Dispatcher.RunPosted();

        Assert.IsType<ReadFailed>(Assert.Single(host.Sink.Faults));
        Assert.Single(observer.Values);

        // It can be claimed again: the delivery that threw did not leave it marked as queued.
        Assert.Same(source, source.ClaimDelivery());
    }

    [Fact]
    public void A_claim_gives_the_source_once_while_it_has_an_observer_and_a_batch_after_it_queues_no_second_entry()
    {
        using var host = new LoopHarness();
        var store = new Settling(A);
        var source = store.Source();
        Assert.Null(source.ClaimDelivery());

        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        var claimed = source.ClaimDelivery();
        Assert.Same(source, claimed);
        Assert.Null(source.ClaimDelivery());

        // The claimer queues what it claimed. A batch applied after the claim rides in that delivery.
        host.Loop.Enqueue(claimed);
        store.Add(B);
        Assert.Null(source.ClaimDelivery());
        var before = store.Settles;
        host.Dispatcher.RunPosted();

        Assert.Equal(before + 1, store.Settles);
        Assert.Equal([new Op.Insert(1, B)], observer.Values[1]);
        Assert.Equal(2, observer.Values.Count);
        Assert.Same(source, source.ClaimDelivery());
        Assert.Empty(host.Sink.Faults);
    }

    public sealed record Row(string Key, string Text) : IOahuKeyed;

    private sealed class ReadFailed : Exception;

    // A batch whose first read, by its count, indexer or enumerator, runs an action.
    private sealed class Reading(Action first, params Op[] operations) : IReadOnlyList<Op>
    {
        private Action? _first = first;

        public int Count
        {
            get
            {
                Run();
                return operations.Length;
            }
        }

        public Op this[int index]
        {
            get
            {
                Run();
                return operations[index];
            }
        }

        public IEnumerator<Op> GetEnumerator()
        {
            Run();
            return ((IEnumerable<Op>)operations).GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        private void Run()
        {
            var action = _first;
            _first = null;
            action?.Invoke();
        }
    }

    // Rows held elsewhere whose connection sets a settle hook: the hook counts its calls, applies a pending row, or
    // throws.
    private sealed class Settling(params Row[] rows)
    {
        private KeyedListSource<Row>.Connection? _connection;

        public List<Row> Rows { get; } = [.. rows];

        public int Settles { get; private set; }

        public int Connects { get; private set; }

        public int Stops { get; private set; }

        public bool Throws { get; set; }

        // A row the next settle adds.
        public Row? Pending { get; set; }

        public KeyedListSource<Row> Source() => KeyedListSource<Row>.FromConnection(() => [.. Rows], connection =>
        {
            Connects++;
            _connection = connection;
            connection.Settle = Settle;
            return new Stop(() =>
            {
                Stops++;
                _connection = null;
            });
        });

        public void Add(Row row)
        {
            Rows.Add(row);
            _connection?.Apply([new Op.Insert(Rows.Count - 1, row)]);
        }

        private void Settle()
        {
            Settles++;
            if (Throws)
                throw new ReadFailed();
            if (Pending is { } row)
            {
                Pending = null;
                Add(row);
            }
        }
    }

    private sealed class Stop(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }

    // Rows held elsewhere, which apply each change to the source they are connected to.
    private sealed class Store(params Row[] rows)
    {
        public KeyedListSource<Row>.Connection? Connection { get; private set; }

        public KeyedListSource<Row>.Connection? LastConnection { get; private set; }

        public bool ConnectedAsConnecting { get; private set; }

        public List<Row> Rows { get; } = [.. rows];

        public List<string> Log { get; } = [];

        public int Reads { get; private set; }

        public int Connects { get; private set; }

        public bool ReadThrows { get; set; }

        public bool ConnectThrows { get; set; }

        public bool ReplaysAsItConnects { get; set; }

        public bool IsConnected => Connection is not null;

        public KeyedListSource<Row> Source() => KeyedListSource<Row>.FromConnection(Read, Connect);

        public void Add(Row row)
        {
            Rows.Add(row);
            Connection?.Apply([new Op.Insert(Rows.Count - 1, row)]);
        }

        public IEnumerable<Row> Snapshot() => [.. Rows];

        private IEnumerable<Row> Read()
        {
            Reads++;
            Log.Add("read");
            return ReadThrows ? throw new ReadFailed() : [.. Rows];
        }

        private IDisposable Connect(KeyedListSource<Row>.Connection connection)
        {
            Connects++;
            Log.Add("connect");
            if (ConnectThrows)
                throw new ReadFailed();
            if (ReplaysAsItConnects)
            {
                // As a system that sends its rows as adds as it connects.
                connection.Reconcile([]);
                connection.Apply([.. Rows.Select((row, index) => (Op)new Op.Insert(index, row))]);
            }

            LastConnection = connection;
            ConnectedAsConnecting = connection.IsConnected;
            Connection = connection;
            return new Stop(() =>
            {
                Log.Add("disconnect");
                Connection = null;
            });
        }
    }
}

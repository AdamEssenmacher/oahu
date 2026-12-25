using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using Xunit;
using static AdamE.Oahu.AdapterSeam.Tests.Collections.CollectionListTests;
using Batch = System.Collections.Generic.IReadOnlyList<AdamE.Oahu.ListOp<AdamE.Oahu.AdapterSeam.Tests.Collections.CollectionListTests.Row>>;
using Op = AdamE.Oahu.ListOp<AdamE.Oahu.AdapterSeam.Tests.Collections.CollectionListTests.Row>;

namespace AdamE.Oahu.AdapterSeam.Tests.Collections;

// A keyed list over a collection whose items each give their row as a state.
public sealed class CollectionStateRowTests
{
    [Fact]
    public void A_natural_call_binds_to_the_state_form_and_a_null_argument_throws_and_names_it()
    {
        var entries = new ObservableCollection<Entry>([new("a")]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);

        Assert.Equal([new Row("a", "")], list.Items);
        Assert.Equal("collection", Assert.Throws<ArgumentNullException>(
            () => OahuKeyedList.FromCollection<Entry, Row>(null!, entry => entry.Row)).ParamName);
        Assert.Equal("row", Assert.Throws<ArgumentNullException>(
            () => OahuKeyedList.FromCollection<Entry, Row>(entries, (Func<Entry, IOahuState<Row>>)null!)).ParamName);
        Assert.Equal("collection", Assert.Throws<ArgumentException>(
            () => OahuKeyedList.FromCollection(new List<Entry>(), entry => entry.Row)).ParamName);

        // A state that is also a row is taken as a row, by the other overload; the type arguments follow it as a state.
        var both = new ObservableCollection<Both>([new("a")]);
        KeyedListSource<KeyedState> asRows = OahuKeyedList.FromCollection(both, item => item.State);
        Assert.Same(both[0].State, Assert.Single(asRows.Items));
        KeyedListSource<Row> asStates = OahuKeyedList.FromCollection<Both, Row>(both, item => item.State);
        Assert.Equal([new Row("a", "state")], asStates.Items);
    }

    [Fact]
    public void A_row_states_change_delivers_one_batch_with_one_replace()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var b = new Entry("b");
        var entries = new ObservableCollection<Entry>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() => b.Text.Set("B2"));

        Assert.Equal([[new Op.Replace(1, new Row("b", "B2"))]], observer.Values.Skip(1));
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void Several_rows_changed_in_one_run_reach_an_observer_as_one_batch()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var b = new Entry("b");
        var entries = new ObservableCollection<Entry>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            b.Text.Set("B2");
            a.Text.Set("A2");
        });

        Assert.Equal(2, observer.Values.Count);
        // In the collection's order.
        Assert.Equal(
            [new Op.Replace(0, new Row("a", "A2")), new Op.Replace(1, new Row("b", "B2"))],
            observer.Values[1]);
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void Two_changes_of_one_row_before_the_turn_deliver_one_replace_with_the_latest_value()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            a.Text.Set("A2");
            a.Text.Set("A3");
        });

        Assert.Equal([[new Op.Replace(0, new Row("a", "A3"))]], observer.Values.Skip(1));
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void A_change_and_its_reversal_before_the_turn_deliver_nothing()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            a.Text.Set("A2");
            a.Text.Set("");
        });

        Assert.Single(observer.Values);
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void A_change_that_leaves_the_row_equal_delivers_nothing()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        // The row does not show this input.
        test.Run(() => a.Hidden.Set(1));

        Assert.Single(observer.Values);
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void Items_and_IndexOf_read_inside_the_run_right_after_the_set_give_the_new_row()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var b = new Entry("b");
        var entries = new ObservableCollection<Entry>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            b.Key.Set("z");
            Assert.Equal(1, list.IndexOf("z"));
            Assert.Equal(-1, list.IndexOf("b"));
            b.Text.Set("Z2");
            Assert.Equal([new Row("a", ""), new Row("z", "Z2")], list.Items);

            // Not delivered yet: the turn delivers it.
            Assert.Single(observer.Values);
        });

        Assert.Equal(
            [new Op.Remove(1), new Op.Insert(1, new Row("z", "")), new Op.Replace(1, new Row("z", "Z2"))],
            observer.Values[1]);
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void A_derived_rows_function_does_not_run_inside_the_set()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        var before = a.Computed;

        test.Run(() =>
        {
            a.Text.Set("A2");
            Assert.Equal(0, a.Computed - before);
            Assert.Equal([new Row("a", "A2")], list.Items);
            Assert.Equal(1, a.Computed - before);
        });

        Assert.Equal(1, a.Computed - before);
        Assert.Equal([[new Op.Replace(0, new Row("a", "A2"))]], observer.Values.Skip(1));
        test.Finish();
    }

    [Fact]
    public void The_lists_delivery_comes_after_its_row_sources_and_before_an_event_published_after_the_change()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var events = new EventSource<string>();
        var log = new List<string>();
        using var text = a.Text.Subscribe(new Recording<string>("text", log));
        using var rows = list.Subscribe(new Recording<Batch>("list", log));
        using var published = events.Subscribe(new Recording<string>("event", log));
        log.Clear();

        test.Run(() =>
        {
            a.Text.Set("A2");
            events.Publish("saved");
        });

        Assert.Equal(["text", "list", "event"], log.Select(entry => entry[..entry.IndexOf(':')]));
        test.Finish();
    }

    [Fact]
    public void A_row_change_before_a_collection_change_in_one_run_comes_before_it_in_the_batch()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            a.Text.Set("A2");
            entries.Insert(0, new("b"));
        });

        Assert.Equal(
            [[new Op.Replace(0, new Row("a", "A2")), new Op.Insert(0, new Row("b", ""))]],
            observer.Values.Skip(1));
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void A_key_change_is_a_remove_and_an_insert()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a, new("b")]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() => a.Key.Set("z"));

        Assert.Equal([[new Op.Remove(0), new Op.Insert(0, new Row("z", ""))]], observer.Values.Skip(1));
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void An_item_removed_from_the_collection_is_no_longer_watched_and_its_changes_change_nothing()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var b = new Notified("b");
        var entries = new ObservableCollection<Notified>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<IReadOnlyList<ListOp<Row>>>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        Assert.Equal((1, 1), (a.Watched, b.Watched));

        test.Run(() => entries.RemoveAt(1));
        Assert.Equal((1, 0), (a.Watched, b.Watched));

        test.Run(() => b.Change("B2"));

        Assert.Equal([[new Op.Remove(1)]], observer.Values.Skip(1));
        VerifyMatches(list, entries, NotifiedRow, check);
        test.Finish();
    }

    // Two changes before the turn: the second finds the list queued already, and claims nothing.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_connected_list_does_not_keep_a_removed_item_whose_row_changed(int changes)
    {
        using var test = new OahuTestLoop();
        var entries = new ObservableCollection<Entry>();
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var subscription = list.Subscribe(new Recording<Batch>());

        var removed = ChangeAndRemove(test, entries, changes);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(removed.IsAlive);
        Assert.Empty(list.Items);
        test.Finish();
        GC.KeepAlive(entries);
    }

    // In a method of its own, so that no local of the test keeps the item.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ChangeAndRemove(OahuTestLoop test, ObservableCollection<Entry> entries, int changes)
    {
        var entry = new Entry("a");
        test.Run(() => entries.Add(entry));
        test.Run(() =>
        {
            for (var i = 0; i < changes; i++)
                entry.Text.Set("A" + i);
        });
        test.Run(() => entries.Remove(entry));
        return new WeakReference(entry);
    }

    [Fact]
    public void Disconnecting_releases_every_watch_and_reconnecting_follows_each_item_once()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var b = new Notified("b");
        var entries = new ObservableCollection<Notified>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);

        var first = OahuKeyedListCheck<Row>.Attach(list);
        Assert.Equal((1, 1), (a.Watched, b.Watched));
        first.Dispose();
        Assert.Equal((0, 0), (a.Watched, b.Watched));

        // A change while it is not observed is in the next replay.
        b.Change("B2");
        using var second = OahuKeyedListCheck<Row>.Attach(list);
        Assert.Equal([new Row("a", ""), new Row("b", "B2")], second.Rows);
        Assert.Equal((1, 1), (a.Watched, b.Watched));
        Assert.Equal((2, 2), (a.Listens, b.Listens));
        test.Finish();
    }

    [Fact]
    public void While_an_item_is_followed_its_row_is_read_from_the_state_kept_for_it_and_the_row_function_is_not_called()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var b = new Entry("b");
        var entries = new ObservableCollection<Entry>([a, b]);
        var calls = 0;
        var counted = OahuKeyedList.FromCollection(entries, entry =>
        {
            calls++;
            return entry.Row;
        });
        using var check = OahuKeyedListCheck<Row>.Attach(counted);
        var connected = calls;

        // Each item's state is kept: the row function is not called again while it is followed.
        test.Run(() => a.Text.Set("A2"));
        Assert.Equal(connected, calls);
        VerifyMatches(counted, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void A_reset_keeps_the_watch_of_an_item_that_stays_and_releases_one_that_left()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var b = new Notified("b");
        var c = new Notified("c");
        var entries = new Counted<Notified>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() => entries.ResetTo([a, c]));

        Assert.Equal((1, 0, 1), (a.Listens, b.Watched, c.Watched));
        Assert.Equal(0, a.Releases);
        VerifyMatches(list, entries, NotifiedRow, check);
        test.Run(() => c.Change("C2"));
        VerifyMatches(list, entries, NotifiedRow, check);
        Assert.Equal(new Row("c", "C2"), list.Items[1]);
        test.Finish();
    }

    [Fact]
    public void An_item_removed_and_inserted_again_is_followed_again_and_shows_its_current_value()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var b = new Notified("b");
        var entries = new ObservableCollection<Notified>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() => entries.Remove(b));
        b.Change("B2");
        test.Run(() => entries.Insert(0, b));

        Assert.Equal([new Row("b", "B2"), new Row("a", "")], list.Items);
        Assert.Equal((2, 1), (b.Listens, b.Watched));
        test.Run(() => b.Change("B3"));
        Assert.Equal(new Row("b", "B3"), check.Rows[0]);
        VerifyMatches(list, entries, NotifiedRow, check);
        test.Finish();
    }

    [Fact]
    public void A_second_subscribers_replay_holds_a_row_change_not_yet_delivered()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var first = new Recording<Batch>();
        var second = new Recording<Batch>();
        using var firstSubscription = list.Subscribe(first);
        IDisposable? secondSubscription = null;

        test.Run(() =>
        {
            a.Text.Set("A2");
            secondSubscription = list.Subscribe(second);
        });

        Assert.Equal([new Op.Clear(), new Op.Insert(0, new Row("a", "A2"))], second.Values.Single());
        Assert.Equal([[new Op.Replace(0, new Row("a", "A2"))]], first.Values.Skip(1));
        secondSubscription!.Dispose();
        test.Finish();
    }

    [Fact]
    public void Unobserved_each_read_calls_the_row_function_and_reads_the_state_with_no_watch()
    {
        var a = new Notified("a");
        var entries = new ObservableCollection<Notified>([a]);
        var calls = 0;
        var list = OahuKeyedList.FromCollection(entries, entry =>
        {
            calls++;
            return entry.Row;
        });

        Assert.Equal([new Row("a", "")], list.Items);
        a.Change("A2");
        entries.Add(new("b"));

        Assert.Equal([new Row("a", "A2"), new Row("b", "")], list.Items);
        Assert.Equal(1, list.IndexOf("b"));
        Assert.Equal(5, calls);
        Assert.Equal(0, a.Listens);
    }

    [Fact]
    public void A_row_that_signals_as_it_is_listened_to_shows_its_value_after_connect_and_after_an_add()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a") { LoadsAs = "loaded" };
        var entries = new ObservableCollection<Notified>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        Assert.Equal([new Op.Clear(), new Op.Insert(0, new Row("a", "loaded"))], observer.Values.Single());

        test.Run(() =>
        {
            entries.Add(new("b") { LoadsAs = "loaded" });

            // Read before the add returned: a read on another thread, which settles nothing, sees it too.
            IReadOnlyList<Row>? rows = null;
            Assert.Null(OtherThread.Catch(() => rows = list.Items));
            Assert.Equal([new Row("a", "loaded"), new Row("b", "loaded")], rows);
            Assert.Equal([new Row("a", "loaded"), new Row("b", "loaded")], list.Items);
        });

        Assert.Equal(
            [[new Op.Insert(1, new Row("b", "")), new Op.Replace(1, new Row("b", "loaded"))]],
            observer.Values.Skip(1));
        VerifyMatches(list, entries, NotifiedRow, check);
        test.Finish();
    }

    [Fact]
    public void A_state_that_refuses_its_watch_as_the_list_connects_throws_to_the_subscriber_and_connects_nothing()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var refusing = new Notified("r") { Refuses = true };
        var entries = new Counted<Notified>([a, refusing]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);

        test.Run(() => Assert.Throws<RefusedException>(() => list.Subscribe(new Recording<Batch>())));
        Assert.Equal((0, 0, 0), (entries.Handlers, a.Watched, refusing.Watched));

        refusing.Refuses = false;
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        Assert.Equal((1, 1, 1), (entries.Handlers, a.Watched, refusing.Watched));
        VerifyMatches(list, entries, NotifiedRow, check);
        test.Finish();
    }

    [Fact]
    public void A_state_that_refuses_its_watch_as_it_is_added_throws_to_the_raiser_and_the_next_change_maps_again()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var refusing = new Notified("r") { Refuses = true };
        var entries = new ObservableCollection<Notified>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            Assert.Throws<RefusedException>(() => entries.Add(refusing));
            Assert.Equal((0, 0), (a.Watched, refusing.Watched));

            // A read maps the collection again, and the state refuses again.
            Assert.Throws<RefusedException>(() => list.Items);
            Assert.Equal((0, 0), (a.Watched, refusing.Watched));
        });

        // The next change of the collection follows them all again.
        refusing.Refuses = false;
        test.Run(() => entries.Add(new("b")));
        Assert.Equal((1, 1, 1), (a.Watched, refusing.Watched, entries[2].Watched));
        VerifyMatches(list, entries, NotifiedRow, check);
        test.Finish();
    }

    [Fact]
    public void A_row_function_that_returns_null_is_refused_to_the_reader_and_to_the_subscriber()
    {
        using var test = new OahuTestLoop();
        var entries = new Counted<Entry>([new("a")]);
        var list = OahuKeyedList.FromCollection(entries, _ => (IOahuState<Row>)null!);

        Assert.Throws<InvalidOperationException>(() => list.Items);
        test.Run(() => Assert.Throws<InvalidOperationException>(() => list.Subscribe(new Recording<Batch>())));
        Assert.Equal(0, entries.Handlers);
        test.Finish();
    }

    [Fact]
    public void A_function_that_throws_at_a_read_goes_to_the_reader_with_the_rows_as_they_were_and_is_read_again()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            a.Fails = true;
            a.Text.Set("A2");
            Assert.Throws<RefusedException>(() => list.Items);

            // Read on another thread, which settles nothing, the rows are as they were.
            IReadOnlyList<Row>? rows = null;
            Assert.Null(OtherThread.Catch(() => rows = list.Items));
            Assert.Equal([new Row("a", "")], rows);

            a.Fails = false;
            Assert.Equal([new Row("a", "A2")], list.Items);
        });

        Assert.Equal([[new Op.Replace(0, new Row("a", "A2"))]], observer.Values.Skip(1));
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void A_function_that_throws_in_the_lists_delivery_is_a_fault()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);

        var fault = Assert.Throws<OahuFaultException>(() => test.Run(() =>
        {
            a.Fails = true;
            a.Text.Set("A2");
        }));

        Assert.IsType<RefusedException>(fault.InnerException);
        Assert.Single(observer.Values);

        // The loop has ended: the rows stay as they were.
        Assert.Equal([new Row("a", "")], list.Items);
        test.Finish();
    }

    [Fact]
    public void A_function_that_throws_as_the_collection_changes_goes_to_the_raiser_and_the_next_change_maps_again()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            a.Fails = true;
            a.Text.Set("A2");
            Assert.Throws<RefusedException>(() => entries.Add(new("b")));
            a.Fails = false;
            entries.Add(new("c"));
        });

        VerifyMatches(list, entries, EntryRow, check);
        Assert.Equal([new Row("a", "A2"), new Row("b", ""), new Row("c", "")], list.Items);
        test.Finish();
    }

    [Fact]
    public void A_state_that_is_not_Oahus_own_changes_nothing_as_it_replays_and_its_delivery_replaces_the_row_later_in_the_turn()
    {
        using var test = new OahuTestLoop();
        var a = new Custom(new Row("a", ""));
        var entries = new ObservableCollection<Custom>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        Assert.Single(observer.Values);
        Assert.Equal(1, a.Subscriptions);

        test.Run(() =>
        {
            a.Inner.Set(new Row("a", "A2"));

            // It has not delivered yet: the list has not heard of the change.
            Assert.Equal([new Row("a", "")], list.Items);
        });

        Assert.Equal([[new Op.Replace(0, new Row("a", "A2"))]], observer.Values.Skip(1));
        VerifyMatches(list, entries, entry => entry.Inner.Current, check);
        test.Finish();
    }

    [Fact]
    public void A_subscription_of_a_state_that_is_not_Oahus_own_that_throws_as_it_is_disposed_is_a_fault()
    {
        using var test = new OahuTestLoop();
        var a = new Custom(new Row("a", "")) { DisposeThrows = true };
        var entries = new ObservableCollection<Custom>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var subscription = list.Subscribe(new Recording<Batch>());

        // Disposing the subscription throws nothing: the fault is the loop's.
        var fault = Assert.Throws<OahuFaultException>(() => test.Run(subscription.Dispose));

        Assert.IsType<RefusedException>(fault.InnerException);
        Assert.Equal(0, a.Subscriptions);
        test.Finish();
    }

    [Fact]
    public void A_row_state_change_that_gives_a_row_the_key_of_another_is_a_fault_and_the_rows_stay_as_they_were()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a, new("b")]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);

        var fault = Assert.Throws<OahuFaultException>(() => test.Run(() => a.Key.Set("b")));

        Assert.Contains("left a row that is not valid", fault.Message, StringComparison.Ordinal);
        Assert.Single(observer.Values);
        Assert.Equal([new Row("a", ""), new Row("b", "")], list.Items);
        test.Finish();
    }

    [Fact]
    public void A_state_function_that_reads_the_list_gets_the_rows_as_they_are_and_does_not_recurse()
    {
        using var test = new OahuTestLoop();
        KeyedListSource<Row>? list = null;
        var a = new Entry("a", read: () => list!.Items.Count);
        var entries = new ObservableCollection<Entry>([a]);
        list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            a.Text.Set("A2");
            Assert.Equal([new Row("a", "A2/1")], list.Items);
        });

        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void After_the_loop_has_ended_a_row_state_change_does_not_reach_the_connected_rows()
    {
        var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var subscription = list.Subscribe(new Recording<Batch>());
        test.Finish();

        a.Text.Set("A2");

        Assert.Equal([new Row("a", "")], list.Items);
        subscription.Dispose();
    }

    [Fact]
    public void An_item_that_also_raises_PropertyChanged_is_not_followed_by_its_event()
    {
        using var test = new OahuTestLoop();
        var a = new Raising("a");
        var entries = new ObservableCollection<Raising>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);

        test.Run(() => a.Raise());

        Assert.Equal(0, a.Handlers);
        Assert.Single(observer.Values);
        test.Run(() => a.Text.Set("A2"));
        Assert.Equal([[new Op.Replace(0, new Row("a", "A2"))]], observer.Values.Skip(1));
        test.Finish();
    }

    [Fact]
    public void A_screen_receives_the_rows_and_the_row_states_changes_and_disconnects_with_it()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var entries = new ObservableCollection<Notified>([a]);
        var exporter = new RowsExporter(OahuKeyedList.FromCollection(entries, entry => entry.Row));
        var sink = new CountingSink();

        test.Run(() =>
        {
            exporter.Connect(sink);
            exporter.Subscribe(0);
        });
        Assert.Equal(1, sink.Messages);
        Assert.Equal(1, a.Watched);

        test.Run(() => a.Change("A2"));
        Assert.Equal(2, sink.Messages);

        test.Run(exporter.Dispose);
        Assert.Equal(0, a.Watched);
        test.Finish();
    }

    [Fact]
    public void Several_rows_marked_in_one_run_where_one_changes_its_key_reach_an_observer_as_one_valid_batch()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var b = new Entry("b");
        var c = new Entry("c");
        var entries = new ObservableCollection<Entry>([a, b, c]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            c.Text.Set("C2");
            b.Key.Set("z");
            a.Text.Set("A2");
        });

        // In the collection's order, whatever the order of the changes.
        Assert.Equal(
            [
                [
                    new Op.Replace(0, new Row("a", "A2")), new Op.Remove(1), new Op.Insert(1, new Row("z", "")),
                    new Op.Replace(2, new Row("c", "C2")),
                ],
            ],
            observer.Values.Skip(1));
        VerifyMatches(list, entries, EntryRow, check);
        Assert.Null(check.FirstFault);
        test.Finish();
    }

    [Fact]
    public void Several_rows_marked_and_one_function_that_throws_at_the_read_change_no_row_until_it_stops()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var b = new Entry("b");
        var c = new Entry("c");
        var entries = new ObservableCollection<Entry>([a, b, c]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            b.Fails = true;
            a.Text.Set("A2");
            b.Text.Set("B2");
            c.Text.Set("C2");
            Assert.Throws<RefusedException>(() => list.Items);

            // Read on another thread, which settles nothing: no row changed, not even those that read.
            IReadOnlyList<Row>? rows = null;
            Assert.Null(OtherThread.Catch(() => rows = list.Items));
            Assert.Equal([new Row("a", ""), new Row("b", ""), new Row("c", "")], rows);

            b.Fails = false;
            Assert.Equal([new Row("a", "A2"), new Row("b", "B2"), new Row("c", "C2")], list.Items);
        });

        Assert.Equal(2, observer.Values.Count);
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void A_state_its_own_read_marks_again_stays_marked_and_the_next_read_gives_its_later_value()
    {
        using var test = new OahuTestLoop();
        var a = new Echoing("a");
        var b = new Echoing("b");
        var entries = new ObservableCollection<Echoing>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            a.Text.Set("go");
            b.Text.Set("B2");

            // The read of "go" set the text to "done": that change is read at the next read, not in this one.
            Assert.Equal([new Row("a", "go"), new Row("b", "B2")], list.Items);
            Assert.Equal([new Row("a", "done"), new Row("b", "B2")], list.Items);
        });

        VerifyMatches(list, entries, entry => entry.Row.Current, check);
        test.Finish();
    }

    [Fact]
    public void A_state_that_marks_itself_at_every_read_holds_neither_a_read_nor_the_lists_delivery()
    {
        using var test = new OahuTestLoop();
        var a = new Spinning("a");
        var entries = new ObservableCollection<Spinning>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);

        // Each read of the state changes it again. It stops after a large count, so a settle that read it again until
        // nothing was marked would fail here rather than hold the run.
        test.Run(() =>
        {
            var before = a.Reads;
            _ = list.Items;
            Assert.Equal(1, a.Reads - before);
        });
        Assert.InRange(a.Reads, 1, 10);

        var delivered = a.Reads;
        test.Run(() => a.Count.Set(-1));
        Assert.InRange(a.Reads - delivered, 1, 2);
        Assert.Equal(3, observer.Values.Count);
        test.Finish();
    }

    [Fact]
    public void A_state_that_is_not_Oahus_own_delivering_off_the_loops_thread_is_a_fault_thrown_to_the_code_that_delivered()
    {
        using var test = new OahuTestLoop();
        var a = new Pushing(new Row("a", ""));
        var entries = new ObservableCollection<Pushing>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var subscription = list.Subscribe(new Recording<Batch>());

        var thrown = OtherThread.Catch(() => a.Push(new Row("a", "A2")));

        var fault = Assert.IsType<OahuFaultException>(thrown);
        Assert.Contains("delivered off its loop's thread", fault.Message, StringComparison.Ordinal);
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    [Fact]
    public void A_read_that_throws_as_the_first_subscriber_connects_goes_to_it_and_leaves_nothing_subscribed_or_watched()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var b = new Notified("b") { FailsWhenWatched = true };
        var entries = new Counted<Notified>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();

        // The rows read as the source connects come from states not yet watched; the read of the watched state throws.
        test.Run(() => Assert.Throws<RefusedException>(() => list.Subscribe(observer)));
        Assert.Empty(observer.Values);
        Assert.Equal((0, 0, 0), (entries.Handlers, a.Watched, b.Watched));
        Assert.Equal((1, 1), (a.Listens, b.Listens));

        b.FailsWhenWatched = false;
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        Assert.Equal((1, 1, 1), (entries.Handlers, a.Watched, b.Watched));
        VerifyMatches(list, entries, NotifiedRow, check);
        test.Finish();
    }

    [Fact]
    public void Several_rows_marked_after_a_collection_change_that_failed_map_the_whole_collection_again()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var b = new Entry("b");
        var entries = new ObservableCollection<Entry>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            // The read before the add throws: the add is not applied, and the rows are behind the collection.
            a.Fails = true;
            a.Text.Set("A2");
            Assert.Throws<RefusedException>(() => entries.Add(new("c")));
            a.Fails = false;

            b.Text.Set("B2");
            Assert.Equal([new Row("a", "A2"), new Row("b", "B2"), new Row("c", "")], list.Items);
        });

        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void Changing_500_of_2000_connected_rows_in_one_run_delivers_one_batch_of_500_replaces()
    {
        using var test = new OahuTestLoop();
        var entries = new ObservableCollection<Entry>(
            Enumerable.Range(0, 2000).Select(i => new Entry(i.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            for (var i = 0; i < 2000; i += 4)
                entries[i].Text.Set("changed");
        });

        Assert.Equal(2, observer.Values.Count);
        Assert.Equal(500, observer.Values[1].Count);
        Assert.All(observer.Values[1], op => Assert.IsType<Op.Replace>(op));
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void The_row_function_is_called_once_as_an_items_row_is_first_read_and_once_as_it_is_followed_and_the_second_state_is_kept()
    {
        using var test = new OahuTestLoop();
        var a = new Fresh("a");
        var b = new Fresh("b");
        var entries = new ObservableCollection<Fresh>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Make());
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        // Once by the read as the list connects, once as it starts to follow the item.
        Assert.Equal((2, 2), (a.Made.Count, b.Made.Count));

        test.Run(() =>
        {
            a.Made[0].Set(new Row("a", "first"));
            Assert.Equal([new Row("a", ""), new Row("b", "")], list.Items);
            a.Made[1].Set(new Row("a", "kept"));
            Assert.Equal([new Row("a", "kept"), new Row("b", "")], list.Items);
        });
        Assert.Equal([[new Op.Replace(0, new Row("a", "kept"))]], observer.Values.Skip(1));

        // Once as the item enters the collection, once as it starts to follow it; the others are not called again.
        var c = new Fresh("c");
        test.Run(() => entries.Add(c));
        Assert.Equal((2, 2, 2), (a.Made.Count, b.Made.Count, c.Made.Count));

        test.Run(() =>
        {
            c.Made[0].Set(new Row("c", "first"));
            Assert.Equal(new Row("c", ""), list.Items[2]);
            c.Made[1].Set(new Row("c", "kept"));
        });
        Assert.Equal(new Row("c", "kept"), list.Items[2]);
        Assert.Equal((2, 2, 2), (a.Made.Count, b.Made.Count, c.Made.Count));
        VerifyMatches(list, entries, entry => entry.Made[1].Current, check);
        test.Finish();
    }

    [Fact]
    public void A_null_item_is_mapped_but_not_followed()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var none = new Notified("none");
        var entries = new ObservableCollection<Notified?>([a, null]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry is null ? none.Row : entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);

        Assert.Equal([new Row("a", ""), new Row("none", "")], list.Items);
        Assert.Equal((1, 0, 0), (a.Watched, none.Listens, none.Watched));

        test.Run(() => none.Change("N2"));
        Assert.Single(observer.Values);
        Assert.Equal(0, none.Listens);
        test.Finish();
    }

    [Fact]
    public void Unobserved_a_state_function_that_reads_the_list_is_refused_to_the_reader()
    {
        KeyedListSource<Row>? list = null;
        var a = new Entry("a", read: () => list!.Items.Count);
        var entries = new ObservableCollection<Entry>([a]);
        list = OahuKeyedList.FromCollection(entries, entry => entry.Row);

        Assert.Throws<InvalidOperationException>(() => list.Items);
        Assert.Throws<InvalidOperationException>(() => list.IndexOf("a"));
    }

    [Fact]
    public void A_row_function_that_returns_null_as_an_item_enters_throws_to_the_raiser_and_the_next_change_maps_again()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var entries = new ObservableCollection<Notified>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Key == "null" ? null! : entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            Assert.Throws<InvalidOperationException>(() => entries.Add(new("null")));

            // A read maps the collection again, and the row function returns null again.
            Assert.Throws<InvalidOperationException>(() => list.Items);
        });

        // The next change maps the collection again and follows its items.
        test.Run(() => entries.RemoveAt(1));
        Assert.Equal(1, a.Watched);
        test.Run(() => a.Change("A2"));
        Assert.Equal([new Row("a", "A2")], list.Items);
        VerifyMatches(list, entries, NotifiedRow, check);
        test.Finish();
    }

    [Fact]
    public void A_set_off_the_loops_thread_of_a_source_a_row_derives_from_is_a_fault_and_the_rows_stay_as_they_were()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);

        var thrown = OtherThread.Catch(() => a.Text.Set("A2"));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.Equal([new Row("a", "")], list.Items);
        Assert.Single(observer.Values);
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    [Fact]
    public void An_item_held_at_two_places_is_watched_once_and_its_duplicate_key_is_a_fault()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var b = new Notified("b");
        var entries = new ObservableCollection<Notified>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var thrown = Record.Exception(() => entries.Add(a));

        var fault = Assert.IsType<OahuFaultException>(thrown);
        Assert.Contains("left a row that is not valid", fault.Message, StringComparison.Ordinal);
        Assert.Equal([new Row("a", ""), new Row("b", "")], list.Items);
        Assert.Equal((1, 1), (a.Listens, a.Watched));

        // Removing the second place maps the collection again; the item is still watched once.
        entries.RemoveAt(2);
        VerifyMatches(list, entries, NotifiedRow);
        Assert.Equal((1, 1), (a.Listens, a.Watched));

        // The fault ended the loop, so a change of the state no longer reaches the rows, as a source follows its loop.
        a.Change("A2");
        Assert.Equal([new Row("a", ""), new Row("b", "")], list.Items);
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_remove_whose_read_before_it_threw_is_in_the_rows_at_the_next_read_and_delivered_in_the_turn(bool reads)
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var b = new Entry("b");
        var entries = new ObservableCollection<Entry>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            // The read before the remove throws: the remove is not applied, and a is let go, so nothing is marked.
            a.Fails = true;
            a.Text.Set("A2");
            Assert.Throws<RefusedException>(() => entries.Remove(a));

            // The read, or else the list's delivery, maps the collection again.
            if (reads)
                Assert.Equal([new Row("b", "")], list.Items);
        });

        Assert.Equal([[new Op.Remove(0)]], observer.Values.Skip(1));
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void One_row_marked_after_a_remove_that_failed_maps_the_whole_collection_again()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var b = new Entry("b");
        var entries = new ObservableCollection<Entry>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            a.Fails = true;
            a.Text.Set("A2");
            Assert.Throws<RefusedException>(() => entries.Remove(a));

            // Only b is marked, and the connection is diverged: the read maps the whole collection again.
            b.Text.Set("B2");
            Assert.Equal([new Row("b", "B2")], list.Items);
        });

        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void Nothing_marked_after_an_add_that_failed_the_next_read_maps_the_whole_collection_again()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var refusing = new Notified("r") { Refuses = true };
        var entries = new ObservableCollection<Notified>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            // The refusal leaves no item followed, so nothing is marked.
            Assert.Throws<RefusedException>(() => entries.Add(refusing));
            Assert.Equal((0, 0), (a.Watched, refusing.Watched));

            refusing.Refuses = false;
            Assert.Equal([new Row("a", ""), new Row("r", "")], list.Items);
            Assert.Equal((1, 1), (a.Watched, refusing.Watched));
        });

        Assert.Equal([[new Op.Insert(1, new Row("r", ""))]], observer.Values.Skip(1));
        VerifyMatches(list, entries, NotifiedRow, check);
        test.Finish();
    }

    [Theory]
    [InlineData("an add")]
    [InlineData("a remove")]
    public void A_change_whose_read_before_it_threw_follows_the_items_of_the_collection(string change)
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var b = new Notified("b");
        var c = new Notified("c");
        var entries = new ObservableCollection<Notified>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            a.FailsWhenWatched = true;
            a.Change("A2");
            if (change == "an add")
            {
                Assert.Throws<RefusedException>(() => entries.Add(c));
                Assert.Equal((1, 1, 1), (a.Watched, b.Watched, c.Watched));
            }
            else
            {
                Assert.Throws<RefusedException>(() => entries.Remove(b));
                Assert.Equal((1, 0, 0), (a.Watched, b.Watched, c.Watched));
            }

            a.FailsWhenWatched = false;
        });

        VerifyMatches(list, entries, NotifiedRow, check);
        test.Finish();
    }

    [Fact]
    public void A_state_that_reads_the_list_as_it_is_watched_after_a_read_before_an_event_threw_gets_the_rows_as_they_are()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var b = new Notified("b");
        var c = new Notified("c");
        var entries = new ObservableCollection<Notified>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        IReadOnlyList<Row>? seen = null;
        c.Listening = () =>
        {
            a.FailsWhenWatched = false;
            seen = list.Items;
        };

        test.Run(() =>
        {
            a.FailsWhenWatched = true;
            a.Change("A2");
            Assert.Throws<RefusedException>(() => entries.Add(c));
        });

        // c is watched as the items are followed again after the read threw: its read of the list settles nothing.
        Assert.Equal([new Row("a", ""), new Row("b", "")], seen);
        Assert.Equal([new Row("a", "A2"), new Row("b", ""), new Row("c", "")], list.Items);
        VerifyMatches(list, entries, NotifiedRow, check);
        test.Finish();
    }

    [Fact]
    public void A_replace_after_a_row_change_delivers_the_row_change_the_replace_and_the_new_items_value_in_order()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var entries = new ObservableCollection<Notified>([a, new("b")]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            a.Change("A2");

            // x loads a value as it is watched, after its row was read for the replace.
            entries[1] = new Notified("x") { LoadsAs = "loaded" };
        });

        Assert.Equal(
            [[
                new Op.Replace(0, new Row("a", "A2")),
                new Op.Remove(1),
                new Op.Insert(1, new Row("x", "")),
                new Op.Replace(1, new Row("x", "loaded")),
            ]],
            observer.Values.Skip(1));
        VerifyMatches(list, entries, NotifiedRow, check);
        test.Finish();
    }

    [Fact]
    public void A_change_read_before_it_is_changed_back_gives_a_replace_for_each_read_in_one_batch()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            a.Text.Set("A2");
            Assert.Equal([new Row("a", "A2")], list.Items);
            a.Text.Set("");
        });

        Assert.Equal(
            [[new Op.Replace(0, new Row("a", "A2")), new Op.Replace(0, new Row("a", ""))]],
            observer.Values.Skip(1));
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void A_state_read_in_a_pass_of_several_rows_that_changes_the_collection_leaves_the_rows_those_of_the_collection()
    {
        using var test = new OahuTestLoop();
        var a = new Custom(new Row("a", ""));
        var b = new Custom(new Row("b", ""));
        var c = new Custom(new Row("c", ""));
        var entries = new ObservableCollection<Custom>([a, b]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        // Both rows are marked as their states deliver, and read in one pass; the first read inserts an item, whose
        // change resyncs inside the pass, which then gives way to it.
        test.Run(() =>
        {
            a.Inner.Set(new Row("a", "A2"));
            b.Inner.Set(new Row("b", "B2"));
            a.OnRead = () => entries.Insert(0, c);
        });

        Assert.Null(a.OnRead);
        Assert.Equal([new Row("c", ""), new Row("a", "A2"), new Row("b", "B2")], list.Items);
        VerifyMatches(list, entries, entry => entry.Inner.Current, check);
        Assert.Equal((1, 1, 1), (a.Subscriptions, b.Subscriptions, c.Subscriptions));
        test.Finish();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_lists_delivery_comes_after_every_row_state_one_change_reaches_however_deep(bool deepFirst)
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<string>("x");
        var shallow = OahuState.Derive(source, text => new Row("a", text));
        var first = OahuState.Derive(source, text => text + "!");
        var second = OahuState.Derive(first, text => text + "!");
        var deep = OahuState.Derive(second, text => new Row("b", text));
        var entries = new ObservableCollection<Held>(deepFirst ? [new(deep), new(shallow)] : [new(shallow), new(deep)]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var log = new List<string>();
        using var shallowRows = shallow.Subscribe(new Recording<Row>("a", log));
        using var deepRows = deep.Subscribe(new Recording<Row>("b", log));
        using var rows = list.Subscribe(new Logged("list", log));
        log.Clear();

        test.Run(() => source.Set("y"));

        var a = new Row("a", "y");
        var b = new Row("b", "y!!");
        Assert.Equal(
            [
                $"a:{a}",
                $"b:{b}",
                deepFirst ? $"list:{new Op.Replace(0, b)}, {new Op.Replace(1, a)}" : $"list:{new Op.Replace(0, a)}, {new Op.Replace(1, b)}",
            ],
            log);
        test.Finish();
    }

    [Fact]
    public void A_list_an_earlier_change_queued_keeps_its_place_ahead_of_a_row_state_that_changed_later()
    {
        using var test = new OahuTestLoop();
        var early = new StateSource<string>("x");
        var late = new StateSource<string>("x");
        var shallow = OahuState.Derive(early, text => new Row("a", text));
        var deep = OahuState.Derive(OahuState.Derive(late, text => text + "!"), text => new Row("b", text));
        var entries = new ObservableCollection<Held>([new(shallow), new(deep)]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var log = new List<string>();
        using var shallowRows = shallow.Subscribe(new Recording<Row>("a", log));
        using var deepRows = deep.Subscribe(new Recording<Row>("b", log));
        using var rows = list.Subscribe(new Logged("list", log));
        log.Clear();

        test.Run(() =>
        {
            early.Set("y");
            late.Set("y");
        });

        // The list delivers where the first change put it, with the later row in its batch, ahead of that row's state.
        var a = new Row("a", "y");
        var b = new Row("b", "y!");
        Assert.Equal([$"a:{a}", $"list:{new Op.Replace(0, a)}, {new Op.Replace(1, b)}", $"b:{b}"], log);
        test.Finish();
    }

    [Fact]
    public void An_add_and_a_function_that_throws_in_the_lists_delivery_in_one_run_is_a_fault_and_delivers_no_batch()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        var events = new EventSource<string>();
        var published = new Recording<string>();
        using var heard = events.Subscribe(published);

        var fault = Assert.Throws<OahuFaultException>(() => test.Run(() =>
        {
            entries.Add(new("b"));
            a.Fails = true;
            a.Text.Set("A2");
            events.Publish("after");
        }));

        // The loop stops at the fault: neither the list's batch nor the entry queued after it is delivered.
        Assert.IsType<RefusedException>(fault.InnerException);
        Assert.Single(observer.Values);
        Assert.Empty(published.Values);
        test.Finish();
    }

    [Fact]
    public void An_add_whose_read_before_it_threw_is_delivered_in_the_turn_once_the_function_recovers()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        // Nothing reads the list: the change that marked a queued the list's delivery, which maps the collection again.
        test.Run(() =>
        {
            a.Text.Set(Entry.ThrowingText);
            Assert.Throws<RefusedException>(() => entries.Add(new("b")));
            a.Text.Set("A2");
        });

        Assert.Contains(new Op.Insert(1, new Row("b", "")), Assert.Single(observer.Values.Skip(1)));
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void An_add_whose_read_before_it_threw_is_a_fault_in_the_lists_delivery_if_the_function_still_throws()
    {
        using var test = new OahuTestLoop();
        var a = new Entry("a");
        var entries = new ObservableCollection<Entry>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);

        var fault = Assert.Throws<OahuFaultException>(() => test.Run(() =>
        {
            a.Text.Set(Entry.ThrowingText);
            Assert.Throws<RefusedException>(() => entries.Add(new("b")));
        }));

        Assert.IsType<RefusedException>(fault.InnerException);
        Assert.Single(observer.Values);
        test.Finish();
    }

    [Fact]
    public void An_added_item_whose_own_function_threw_is_followed_and_its_change_delivers_it_with_no_read()
    {
        using var test = new OahuTestLoop();
        var entries = new ObservableCollection<Entry>([new("a")]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        var c = new Entry("c", Entry.ThrowingText);

        // The add fails and changes no row, so nothing is delivered.
        test.Run(() => Assert.Throws<RefusedException>(() => entries.Add(c)));
        Assert.Single(observer.Values);

        // c is followed after the failure, so its change queues the list, whose delivery maps the collection again.
        test.Run(() => c.Text.Set("C2"));

        Assert.Equal([[new Op.Insert(1, new Row("c", "C2"))]], observer.Values.Skip(1));
        VerifyMatches(list, entries, EntryRow, check);
        test.Finish();
    }

    [Fact]
    public void A_read_before_an_event_that_throws_goes_to_the_raiser_and_a_refusal_as_the_items_are_followed_again_is_thrown_by_the_next_read()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var refusal = new InvalidOperationException("refused");
        var c = new Notified("c") { Refuses = true, Refusal = refusal };
        var entries = new ObservableCollection<Notified>([a]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            a.FailsWhenWatched = true;
            a.Change("A2");

            // The first failure is the one thrown; the refusal as the items are followed again leaves none followed.
            Assert.IsType<RefusedException>(Record.Exception(() => entries.Add(c)));
            Assert.Equal((0, 0), (a.Watched, c.Watched));

            a.FailsWhenWatched = false;
            Assert.Same(refusal, Record.Exception(() => list.Items));
            c.Refuses = false;
        });

        Assert.Equal((1, 1), (a.Watched, c.Watched));
        VerifyMatches(list, entries, NotifiedRow, check);
        test.Finish();
    }

    [Fact]
    public void A_change_whose_new_item_throws_goes_to_the_raiser_and_its_refusal_as_it_is_followed_is_thrown_by_the_next_read()
    {
        using var test = new OahuTestLoop();
        var a = new Notified("a");
        var refusal = new InvalidOperationException("refused");
        var x = new Notified("x") { Fails = true, Refuses = true, Refusal = refusal };
        var entries = new ObservableCollection<Notified>([a, new("b")]);
        var list = OahuKeyedList.FromCollection(entries, entry => entry.Row);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            Assert.IsType<RefusedException>(Record.Exception(() => { entries[1] = x; }));
            Assert.Equal((0, 0), (a.Watched, x.Watched));

            x.Fails = false;
            Assert.Same(refusal, Record.Exception(() => list.Items));
            x.Refuses = false;
            Assert.Equal([new Row("a", ""), new Row("x", "")], list.Items);
        });

        VerifyMatches(list, entries, NotifiedRow, check);
        Assert.Equal((1, 1), (a.Watched, x.Watched));
        test.Finish();
    }

    private static Row EntryRow(Entry entry) => new(entry.Key.Current, entry.Text.Current + entry.Suffix());

    private static Row NotifiedRow(Notified entry) => new(entry.Key, entry.Text);

    // An item whose row is derived from its states, and counts the runs of its function.
    public sealed class Entry
    {
        private readonly Func<int>? _read;

        public Entry(string key, string text = "", Func<int>? read = null)
        {
            _read = read;
            Key = new StateSource<string>(key);
            Text = new StateSource<string>(text);
            Row = OahuState.Derive(Key, Text, Hidden, (k, t, _) =>
            {
                Computed++;
                if (Fails || t == ThrowingText)
                    throw new RefusedException();
                return new Row(k, t + Suffix());
            });
        }

        public StateSource<string> Key { get; }

        public StateSource<string> Text { get; }

        // An input the row does not show.
        public StateSource<int> Hidden { get; } = new(0);

        public IOahuState<Row> Row { get; }

        public int Computed { get; private set; }

        public bool Fails { get; set; }

        // A text its function throws for.
        public const string ThrowingText = "throws";

        // What the function reads from elsewhere, as the list it is in.
        public string Suffix() => _read is null ? "" : "/" + _read();
    }

    // An item whose row is a state made from notifications, which counts how often it is listened to.
    public sealed class Notified(string key)
    {
        private Action? _signal;

        public string Key { get; } = key;

        public string Text { get; private set; } = "";

        public int Listens { get; private set; }

        public int Releases { get; private set; }

        public int Watched => Listens - Releases;

        public bool Refuses { get; set; }

        // What it refuses with, if not a RefusedException.
        public Exception? Refusal { get; init; }

        // Its read throws.
        public bool Fails { get; set; }

        // A text it loads as it is listened to, and tells its listener of then.
        public string? LoadsAs { get; init; }

        // Its read throws while it is listened to.
        public bool FailsWhenWatched { get; set; }

        // Run as it is listened to.
        public Action? Listening { get; set; }

        public IOahuState<Row> Row => field ??= OahuState.FromNotification(
            () => Fails || (FailsWhenWatched && Watched > 0) ? throw new RefusedException() : new Row(Key, Text), (signal, _) =>
        {
            if (Refuses)
                throw Refusal ?? new RefusedException();
            Listens++;
            _signal = signal;
            Listening?.Invoke();
            if (LoadsAs is { } loaded)
                Change(loaded);
            return new Released(() =>
            {
                Releases++;
                _signal = null;
            });
        });

        public void Change(string text)
        {
            Text = text;
            _signal?.Invoke();
        }
    }

    // An item whose row is a state that is not Oahu's own: it forwards to a state source, which delivers in a turn.
    public sealed class Custom(Row initial)
    {
        public StateSource<Row> Inner { get; } = new(initial);

        public bool DisposeThrows { get; set; }

        public int Subscriptions { get; private set; }

        // Run once, at the next read of the row.
        public Action? OnRead { get; set; }

        public IOahuState<Row> Row => field ??= new Forwarding(this);

        private sealed class Forwarding(Custom owner) : IOahuState<Row>
        {
            public Row Current
            {
                get
                {
                    var read = owner.OnRead;
                    owner.OnRead = null;
                    read?.Invoke();
                    return owner.Inner.Current;
                }
            }

            public IDisposable Subscribe(IObserver<Row> observer)
            {
                var inner = owner.Inner.Subscribe(observer);
                owner.Subscriptions++;
                return new Released(() =>
                {
                    inner.Dispose();
                    owner.Subscriptions--;
                    if (owner.DisposeThrows)
                        throw new RefusedException();
                });
            }
        }
    }

    // A state that is also a row: a call whose row function returns it fits both overloads.
    public sealed class KeyedState(string key) : IOahuKeyed, IOahuState<Row>
    {
        public string Key => key;

        public Row Current => new(key, "state");

        public IDisposable Subscribe(IObserver<Row> observer) => throw new NotSupportedException();
    }

    // An item whose row function returns a state that is also a row.
    public sealed class Both(string key)
    {
        public KeyedState State { get; } = new(key);
    }

    // An item whose row is a state and which also raises PropertyChanged.
    public sealed class Raising(string key) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public StateSource<string> Text { get; } = new("");

        public IOahuState<Row> Row => field ??= OahuState.Derive(Text, text => new Row(key, text));

        public int Handlers => PropertyChanged?.GetInvocationList().Length ?? 0;

        public void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    // An item whose row derives from its text and, read with the text "go", sets the text to "done": a function that
    // changes its own input as it is read.
    public sealed class Echoing
    {
        public Echoing(string key)
        {
            Row = OahuState.Derive(Text, text =>
            {
                if (text == "go")
                    Text.Set("done");
                return new Row(key, text);
            });
        }

        public StateSource<string> Text { get; } = new("");

        public IOahuState<Row> Row { get; }
    }

    // An item whose row function gives a new state at each call, and keeps each state it made.
    public sealed class Fresh(string key)
    {
        public List<StateSource<Row>> Made { get; } = [];

        public IOahuState<Row> Make()
        {
            var state = new StateSource<Row>(new Row(key, ""));
            Made.Add(state);
            return state;
        }
    }

    // An item whose row's function sets its own input at each read, up to a large count: a state that marks itself.
    public sealed class Spinning
    {
        public Spinning(string key)
        {
            Row = OahuState.Derive(Count, count =>
            {
                Reads++;
                if (Reads < 10_000)
                    Count.Set(count + 1);
                return new Row(key, count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            });
        }

        public StateSource<int> Count { get; } = new(0);

        public IOahuState<Row> Row { get; }

        public int Reads { get; private set; }
    }

    // An item whose row is a state that is not Oahu's own and delivers at once, on whatever thread it is pushed on.
    public sealed class Pushing(Row initial) : IOahuState<Row>
    {
        private readonly List<IObserver<Row>> _observers = [];

        public Row Current { get; private set; } = initial;

        public IOahuState<Row> Row => this;

        public IDisposable Subscribe(IObserver<Row> observer)
        {
            _observers.Add(observer);
            observer.OnNext(Current);
            return new Released(() => _observers.Remove(observer));
        }

        public void Push(Row value)
        {
            Current = value;
            foreach (var observer in _observers.ToArray())
                observer.OnNext(value);
        }
    }

    // An item that holds the state of its row.
    public sealed class Held(IOahuState<Row> row)
    {
        public IOahuState<Row> Row => row;
    }

    // Logs each batch it receives as "name:" and its operations.
    private sealed class Logged(string name, List<string> log) : IObserver<Batch>
    {
        public void OnNext(Batch value) => log.Add(name + ":" + string.Join(", ", value));

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }

    private sealed class Released(Action release) : IDisposable
    {
        public void Dispose() => release();
    }

    private sealed class RowsExporter(IOahuKeyedList<Row> rows) : OahuExporter("RowsViewModel", 0x524F5753564D31UL)
    {
        protected override IDisposable? OpenStream(int stream) =>
            stream == 0 ? ForwardList(stream, rows, static (writer, row) =>
            {
                writer.WriteString(row.Key);
                writer.WriteString(row.Text);
            }) : null;

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
        }
    }

    private sealed class CountingSink : IOahuSink
    {
        public int Messages { get; private set; }

        public void Receive(int stream, ReadOnlySpan<byte> message) => Messages++;

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
    }
}

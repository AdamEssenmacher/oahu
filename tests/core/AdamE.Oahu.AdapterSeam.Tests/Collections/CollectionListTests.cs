using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using Xunit;
using Batch = System.Collections.Generic.IReadOnlyList<AdamE.Oahu.ListOp<AdamE.Oahu.AdapterSeam.Tests.Collections.CollectionListTests.Row>>;
using Op = AdamE.Oahu.ListOp<AdamE.Oahu.AdapterSeam.Tests.Collections.CollectionListTests.Row>;

namespace AdamE.Oahu.AdapterSeam.Tests.Collections;

public sealed class CollectionListTests
{
    [Fact]
    public void A_null_argument_or_a_collection_that_does_not_notify_throws_and_names_it()
    {
        Assert.Equal("collection", Assert.Throws<ArgumentNullException>(
            () => OahuKeyedList.FromCollection<Item, Row>(null!, ToRow)).ParamName);
        Assert.Equal("row", Assert.Throws<ArgumentNullException>(
            () => OahuKeyedList.FromCollection<Item, Row>(new ObservableCollection<Item>(), null!)).ParamName);
        Assert.Equal("collection", Assert.Throws<ArgumentException>(
            () => OahuKeyedList.FromCollection(new List<Item>(), ToRow)).ParamName);
    }

    [Fact]
    public void Each_change_of_an_observable_collection_is_one_batch_that_passes_the_check()
    {
        using var test = new OahuTestLoop();
        var collection = new ObservableCollection<Item>([new("a"), new("b"), new("c")]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        // One run for each change, so that each reaches the observer as a batch of its own.
        test.Run(() => collection.Add(new("d")));
        VerifyMatches(list, collection, check);
        test.Run(() => collection.Insert(0, new("e")));
        VerifyMatches(list, collection, check);
        test.Run(() => collection.RemoveAt(2));
        VerifyMatches(list, collection, check);
        test.Run(() => collection[1] = new("a", "A2"));
        VerifyMatches(list, collection, check);
        test.Run(() => collection[1] = new("f"));
        VerifyMatches(list, collection, check);
        test.Run(() => collection.Move(0, 3));
        VerifyMatches(list, collection, check);

        Assert.Equal(
            [
                [new Op.Insert(3, new Row("d", ""))],
                [new Op.Insert(0, new Row("e", ""))],
                [new Op.Remove(2)],
                [new Op.Replace(1, new Row("a", "A2"))],
                [new Op.Remove(1), new Op.Insert(1, new Row("f", ""))],
                [new Op.Move(0, 3)],
            ],
            observer.Values.Skip(1));
        Assert.Equal(["f", "c", "d", "e"], list.Items.Select(row => row.Key));
        test.Finish();
    }

    [Fact]
    public void A_reset_maps_the_whole_collection_again_and_keeps_the_rows_whose_keys_stay()
    {
        using var test = new OahuTestLoop();
        var collection = new ResettingCollection([new("a"), new("b"), new("c")]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() => collection.ResetTo([new("c"), new("d"), new("a", "A2")]));
        VerifyMatches(list, collection, check);

        // No clear: the rows a and c stay, so a native list keeps them.
        Assert.DoesNotContain(observer.Values[1], op => op is Op.Clear);
        Assert.Equal([new Row("c", ""), new Row("d", ""), new Row("a", "A2")], list.Items);

        test.Run(() => collection.ResetTo([]));
        VerifyMatches(list, collection, check);
        Assert.Empty(list.Items);
        test.Finish();
    }

    [Fact]
    public void Clearing_an_observable_collection_is_a_reset()
    {
        using var test = new OahuTestLoop();
        var collection = new ObservableCollection<Item>([new("a"), new("b")]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(collection.Clear);
        test.Run(() => collection.Add(new("c")));

        VerifyMatches(list, collection, check);
        Assert.Equal([new Row("c", "")], check.Rows);
        test.Finish();
    }

    [Fact]
    public void Several_changes_in_one_turn_reach_an_observer_as_one_batch()
    {
        using var test = new OahuTestLoop();
        var collection = new ObservableCollection<Item>([new("a")]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            collection.Add(new("b"));
            VerifyMatches(list, collection);
            collection.RemoveAt(0);
            VerifyMatches(list, collection);
            collection.Add(new("c"));
        });

        Assert.Equal(2, observer.Values.Count);
        Assert.Equal(
            [new Op.Insert(1, new Row("b", "")), new Op.Remove(0), new Op.Insert(1, new Row("c", ""))],
            observer.Values[1]);
        VerifyMatches(list, collection, check);
        test.Finish();
    }

    [Theory]
    [InlineData("add", 1)]
    [InlineData("add", 4)]
    [InlineData("remove", 1)]
    [InlineData("replace", 1)]
    [InlineData("replace with other keys", 1)]
    [InlineData("replace with keys swapped", 0)]
    [InlineData("move down", 1)]
    [InlineData("move up", 3)]
    public void A_range_event_of_a_custom_collection_is_one_batch_that_passes_the_check(string change, int at)
    {
        using var test = new OahuTestLoop();
        var collection = new RangeCollection([new("a"), new("b"), new("c"), new("d"), new("e")]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            switch (change)
            {
                case "add":
                    collection.AddRange(at, [new("x"), new("y")]);
                    break;
                case "remove":
                    collection.RemoveRange(at, 2);
                    break;
                case "replace":
                    collection.ReplaceRange(at, [new("b", "B2"), new("c", "C2")]);
                    break;
                case "replace with other keys":
                    collection.ReplaceRange(at, [new("x"), new("y")]);
                    break;
                case "replace with keys swapped":
                    collection.ReplaceRange(at, [new("b"), new("a")]);
                    break;
                case "move down":
                    collection.MoveRange(at, 3, 2);
                    break;
                default:
                    collection.MoveRange(at, 0, 2);
                    break;
            }
        });

        VerifyMatches(list, collection, check);
        Assert.Equal(2, observer.Values.Count);
        test.Finish();
    }

    [Theory]
    [InlineData("an index of -1")]
    [InlineData("indexes that do not match the rows")]
    [InlineData("a count that does not match the rows")]
    public void An_event_that_cannot_be_trusted_maps_the_whole_collection_again(string change)
    {
        using var test = new OahuTestLoop();
        var collection = new RangeCollection([new("a"), new("b"), new("c")]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            switch (change)
            {
                case "an index of -1":
                    collection.AddRange(1, [new("x")], reportedIndex: -1);
                    break;
                case "indexes that do not match the rows":
                    collection.RemoveRange(0, 1, reportedIndex: 7);
                    break;
                default:
                    // It adds two items and says it added one.
                    collection.AddRange(3, [new("x"), new("y")], reportedCount: 1);
                    break;
            }
        });

        VerifyMatches(list, collection, check);
        test.Finish();
    }

    [Fact]
    public void After_an_add_that_misreports_its_items_the_items_it_did_not_report_are_followed()
    {
        using var test = new OahuTestLoop();
        var x = new Item("x");
        var y = new Item("y");
        var collection = new RangeCollection([new("a"), new("b"), new("c")]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() => collection.AddRange(3, [x, y], reportedCount: 1));
        VerifyMatches(list, collection);
        test.Run(() => y.Text = "Y2");
        VerifyMatches(list, collection);

        Assert.Equal(new Row("y", "Y2"), list.Items[4]);
        Assert.Equal((1, 1), (x.Handlers, y.Handlers));
        VerifyMatches(list, collection, check);
        test.Finish();
    }

    [Fact]
    public void An_add_that_misreports_its_items_and_leaves_a_row_not_valid_leaves_the_rows_as_they_were()
    {
        using var test = new OahuTestLoop();
        var x = new Item("x");
        var again = new Item("a");
        var collection = new RangeCollection([new("a")]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);

        // It adds x and a second "a", and says it added x only: the batch for x alone cannot leave three rows.
        var thrown = Record.Exception(() => collection.AddRange(0, [x, again], reportedCount: 1));

        Assert.Contains("left a row that is not valid", Assert.IsType<OahuFaultException>(thrown).Message, StringComparison.Ordinal);
        Assert.Equal([new Row("a", "")], list.Items);
        Assert.Equal((1, 1), (x.Handlers, again.Handlers));
        Assert.Throws<OahuFaultException>(test.Finish);
        Assert.Single(observer.Values);
    }

    [Theory]
    [InlineData("a reset")]
    [InlineData("a change after a divergence")]
    public void What_the_row_function_throws_as_the_collection_is_mapped_again_goes_to_the_raiser_as_itself(string change)
    {
        using var test = new OahuTestLoop();
        var collection = new ResettingCollection([new("a")]);
        Exception? throws = null;
        var list = OahuKeyedList.FromCollection(collection, item => throws is { } thrown ? throw thrown : ToRow(item));
        using var subscription = list.Subscribe(new Recording<Batch>());

        if (change == "a change after a divergence")
        {
            throws = new InvalidOperationException("diverge");
            Assert.Throws<InvalidOperationException>(() => collection.Add(new("b")));
        }

        var notValid = new ArgumentException("bad item");
        throws = notValid;
        var raised = Record.Exception(() =>
        {
            if (change == "a reset")
                collection.ResetTo([new("x")]);
            else
                collection.Add(new("c"));
        });

        Assert.Same(notValid, raised);
        Assert.Empty(test.TakeFailures());
        throws = null;
        collection.Add(new("d"));
        VerifyMatches(list, collection);
        test.RunPosted();
        test.Finish();
    }

    [Fact]
    public void An_item_whose_handler_cannot_be_added_as_it_connects_leaves_nothing_connected()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var refusing = new Refusing("r") { Throws = true };
        var collection = new Counted<INotifyPropertyChanged>([a, refusing]);
        var list = OahuKeyedList.FromCollection(collection, ToAnyRow);

        test.Run(() => Assert.Throws<RefusedException>(() => list.Subscribe(new Recording<IReadOnlyList<ListOp<AnyRow>>>())));
        Assert.Equal((0, 0, 0), (collection.Handlers, a.Handlers, refusing.Handlers));

        refusing.Throws = false;
        using var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<AnyRow>>>());
        Assert.Equal((1, 1, 1), (collection.Handlers, a.Handlers, refusing.Handlers));
        test.Finish();
    }

    [Fact]
    public void An_item_whose_handler_cannot_be_added_as_the_collection_is_mapped_again_leaves_no_item_followed()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var refusing = new Refusing("r") { Throws = true };
        var collection = new Counted<INotifyPropertyChanged>([a]);
        var list = OahuKeyedList.FromCollection(collection, ToAnyRow);
        using var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<AnyRow>>>());

        Assert.Throws<RefusedException>(() => collection.ResetTo([a, refusing]));
        Assert.Equal((0, 0), (a.Handlers, refusing.Handlers));
        Assert.Equal(["a"], list.Items.Select(row => row.Key));

        // The next change of the collection follows them all again.
        refusing.Throws = false;
        var b = new Item("b");
        collection.Add(b);
        Assert.Equal((1, 1, 1), (a.Handlers, refusing.Handlers, b.Handlers));
        VerifyMatches(list, collection, ToAnyRow);
        test.RunPosted();
        test.Finish();
    }

    [Fact]
    public void An_add_that_disconnects_the_list_through_a_handler_before_its_own_follows_nothing()
    {
        using var test = new OahuTestLoop();
        var collection = new ObservableCollection<Item>([new("a")]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        IDisposable? subscription = null;
        collection.CollectionChanged += (_, _) => subscription!.Dispose();
        test.Run(() => subscription = list.Subscribe(new Recording<Batch>()));

        var added = new Item("b");
        test.Run(() => collection.Add(added));

        Assert.Equal(0, added.Handlers);
        Assert.Equal(0, collection[0].Handlers);
        test.Finish();
    }

    [Fact]
    public void A_read_only_observable_collection_is_followed_through_its_wrapper()
    {
        using var test = new OahuTestLoop();
        var inner = new ObservableCollection<Item>([new("a")]);
        var list = OahuKeyedList.FromCollection(new ReadOnlyObservableCollection<Item>(inner), ToRow);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            inner.Add(new("b"));
            VerifyMatches(list, inner);
            inner.Move(1, 0);
        });

        VerifyMatches(list, inner, check);
        Assert.Equal(["b", "a"], check.Rows.Select(row => row.Key));
        test.Finish();
    }

    [Fact]
    public void An_items_change_replaces_its_row_and_a_key_change_removes_and_inserts_it()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var b = new Item("b");
        var collection = new ObservableCollection<Item>([a, b]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() => b.Text = "B2");
        VerifyMatches(list, collection, check);
        test.Run(() => a.Key = "z");
        VerifyMatches(list, collection, check);
        // A change that leaves the row equal delivers nothing.
        test.Run(() => a.Raise(nameof(Item.Text)));

        Assert.Equal(
            [
                [new Op.Replace(1, new Row("b", "B2"))],
                [new Op.Remove(0), new Op.Insert(0, new Row("z", ""))],
            ],
            observer.Values.Skip(1));
        VerifyMatches(list, collection, check);
        test.Finish();
    }

    [Fact]
    public void Its_handlers_are_on_the_collection_and_its_items_only_while_it_is_observed_and_only_on_items_it_holds()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var b = new Item("b");
        var c = new Item("c");
        var collection = new ResettingCollection([a, b]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        Assert.Equal((0, 0, 0), (collection.Handlers, a.Handlers, b.Handlers));

        var first = OahuKeyedListCheck<Row>.Attach(list);
        var second = OahuKeyedListCheck<Row>.Attach(list);
        Assert.Equal((1, 1, 1), (collection.Handlers, a.Handlers, b.Handlers));

        test.Run(() => collection.Add(c));
        VerifyMatches(list, collection);
        Assert.Equal(1, c.Handlers);
        test.Run(() => collection.RemoveAt(0));
        VerifyMatches(list, collection);
        Assert.Equal(0, a.Handlers);
        test.Run(() => collection.Replace(0, a));
        VerifyMatches(list, collection);
        Assert.Equal((1, 0), (a.Handlers, b.Handlers));

        // A reset follows what the collection holds then, and nothing else.
        test.Run(() => collection.ResetTo([b]));
        Assert.Equal((1, 0, 1, 0), (collection.Handlers, a.Handlers, b.Handlers, c.Handlers));
        VerifyMatches(list, collection, first);

        first.Dispose();
        Assert.Equal((1, 1), (collection.Handlers, b.Handlers));
        second.Dispose();
        Assert.Equal((0, 0, 0, 0), (collection.Handlers, a.Handlers, b.Handlers, c.Handlers));

        // A change made while it was not observed is seen by its rows and by the next replay.
        b.Text = "B2";
        Assert.Equal([new Row("b", "B2")], list.Items);
        using var third = OahuKeyedListCheck<Row>.Attach(list);
        Assert.Equal([new Row("b", "B2")], third.Rows);
        test.Finish();
    }

    [Fact]
    public void An_item_held_twice_has_one_handler_and_its_duplicate_key_is_a_fault()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var collection = new ObservableCollection<Item>([a]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var thrown = Record.Exception(() => collection.Add(a));

        var fault = Assert.IsType<OahuFaultException>(thrown);
        Assert.Contains("left a row that is not valid", fault.Message, StringComparison.Ordinal);
        Assert.IsType<ArgumentException>(fault.InnerException);
        Assert.Equal(1, a.Handlers);
        Assert.Equal([new Row("a", "")], list.Items);

        // Removing one place leaves the item followed, and maps the collection again; removing the last removes the
        // handler that was added.
        collection.RemoveAt(1);
        Assert.Equal(1, a.Handlers);
        VerifyMatches(list, collection);
        collection.RemoveAt(0);
        Assert.Equal(0, a.Handlers);
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    [Theory]
    [InlineData("a duplicate key")]
    [InlineData("a null row")]
    [InlineData("a key with U+0000")]
    public void A_change_that_leaves_a_row_not_valid_is_a_fault_and_a_later_change_maps_the_collection_again(string broken)
    {
        using var test = new OahuTestLoop();
        var collection = new ObservableCollection<Item>([new("a"), new("b")]);
        var list = OahuKeyedList.FromCollection(collection, item => item.Key == "null" ? null! : ToRow(item));
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        var key = broken switch
        {
            "a duplicate key" => "a",
            "a null row" => "null",
            _ => "x\0",
        };

        var thrown = Record.Exception(() => collection.Insert(1, new(key)));

        Assert.IsType<OahuFaultException>(thrown);
        // The rows stay as they were before the change.
        Assert.Equal(["a", "b"], list.Items.Select(row => row.Key));

        // A later change, of any kind, maps the collection again, and the rows follow it once it is valid.
        collection.RemoveAt(1);
        VerifyMatches(list, collection);
        collection.Add(new("c"));
        VerifyMatches(list, collection);
        Assert.Null(check.FirstFault);
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    [Fact]
    public void A_collection_change_off_the_loops_thread_is_a_fault()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var b = new Item("b");
        var x = new Item("x");
        var collection = new ObservableCollection<Item>([a, b]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var thrown = OtherThread.Catch(() => collection[0] = x);

        var fault = Assert.IsType<OahuFaultException>(thrown);
        Assert.Contains("raised CollectionChanged off its loop's thread", fault.Message, StringComparison.Ordinal);
        Assert.Equal([new Row("a", ""), new Row("b", "")], list.Items);

        // The refused change left the rows behind the collection, with as many rows: the next change, here an item's,
        // maps it all again.
        b.Text = "B2";
        Assert.Equal([new Row("x", ""), new Row("b", "B2")], list.Items);
        VerifyMatches(list, collection);

        // And follows the collection's items again: the new item is heard, and the replaced one is let go.
        x.Text = "X2";
        VerifyMatches(list, collection);
        Assert.Equal((0, 1, 1), (a.Handlers, b.Handlers, x.Handlers));
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    [Fact]
    public void What_the_row_function_throws_goes_to_the_code_that_changed_the_collection_and_the_next_change_maps_it_again()
    {
        using var test = new OahuTestLoop();
        var collection = new ObservableCollection<Item>([new("a"), new("b")]);
        var throws = false;
        var list = OahuKeyedList.FromCollection(
            collection, item => throws ? throw new InvalidOperationException("boom") : ToRow(item));
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var a = collection[0];
        var c = new Item("c");
        throws = true;
        Assert.Throws<InvalidOperationException>(() => collection[0] = c);
        throws = false;
        Assert.Equal(["a", "b"], list.Items.Select(row => row.Key));

        // The rows wait, but the items are followed as the collection holds them already.
        Assert.Equal((0, 1), (a.Handlers, c.Handlers));

        // A change elsewhere, with as many rows, maps the collection again and brings in the row that threw.
        collection[1] = new("d");
        test.Run(() => { });
        VerifyMatches(list, collection, check);
        test.Finish();
    }

    [Fact]
    public void An_item_change_off_the_loops_thread_is_a_fault_even_when_its_row_stays_equal()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var list = OahuKeyedList.FromCollection(new ObservableCollection<Item>([a]), ToRow);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var thrown = OtherThread.Catch(() => a.Raise(nameof(Item.Text)));

        var fault = Assert.IsType<OahuFaultException>(thrown);
        Assert.Contains("raised PropertyChanged off its loop's thread", fault.Message, StringComparison.Ordinal);
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_change_raised_as_the_source_disconnects_changes_nothing_through_the_handler_it_removed(
        bool itemChange, bool subscribesAgain)
    {
        using var test = new OahuTestLoop();
        var item = new Item("a");
        var collection = new ObservableCollection<Item>([item]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        IDisposable? subscription = null;
        IDisposable? again = null;
        var observer = new Recording<Batch>();
        // Added before the source's own handlers, so an event calls it first, and then the handlers it had when it was
        // raised, the source's among them, though this one removed them.
        void Disconnect()
        {
            subscription!.Dispose();
            if (subscribesAgain)
                again = list.Subscribe(observer);
        }

        if (itemChange)
            item.PropertyChanged += (_, _) => Disconnect();
        else
            collection.CollectionChanged += (_, _) => Disconnect();

        test.Run(() => subscription = list.Subscribe(new Recording<Batch>()));
        test.Run(() =>
        {
            if (itemChange)
                item.Text = "A2";
            else
                collection.Add(new("b"));
        });

        Row[] expected = itemChange ? [new("a", "A2")] : [new("a", ""), new("b", "")];
        Assert.Equal(expected, list.Items);
        if (subscribesAgain)
        {
            // Connected again by the new subscription, which read the collection as it was after the change.
            Assert.Equal([[new Op.Clear(), .. expected.Select((row, index) => (Op)new Op.Insert(index, row))]], observer.Values);
            again!.Dispose();
        }

        Assert.Empty(test.TakeFailures());
        test.Finish();
    }

    [Fact]
    public void An_item_change_raised_as_the_source_disconnects_after_a_failed_change_changes_nothing()
    {
        using var test = new OahuTestLoop();
        var item = new Item("a");
        var collection = new ObservableCollection<Item>([item]);
        var throws = false;
        var list = OahuKeyedList.FromCollection(
            collection, item => throws ? throw new InvalidOperationException("boom") : ToRow(item));
        IDisposable? subscription = null;
        var disconnects = false;
        item.PropertyChanged += (_, _) =>
        {
            if (disconnects)
                subscription!.Dispose();
        };
        test.Run(() => subscription = list.Subscribe(new Recording<Batch>()));

        // A failed change leaves the connection to map the whole collection at the next one, which it would apply to a
        // source it is no longer connected to.
        throws = true;
        Assert.Throws<InvalidOperationException>(() => item.Text = "A2");
        throws = false;
        disconnects = true;
        item.Text = "A3";

        Assert.Equal([new Row("a", "A3")], list.Items);

        // Only the handler added before the list's stays: the call to the removed one followed nothing again.
        Assert.Equal(1, item.Handlers);
        test.Finish();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_move_whose_item_an_earlier_handler_edits_is_applied_once(bool keyChanges)
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var b = new Item("b");
        var c = new Item("c");
        var collection = new ObservableCollection<Item>([a, b, c]);
        // Added before the list's handler: the item's event reaches the list before the move does.
        collection.CollectionChanged += (_, _) =>
        {
            if (keyChanges)
                a.Key = "z";
            else
                a.Text = "A2";
        };
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() => collection.Move(0, 2));

        Assert.Equal(["b", "c", keyChanges ? "z" : "a"], list.Items.Select(row => row.Key));
        VerifyMatches(list, collection, check);
        test.Finish();
    }

    [Fact]
    public void A_remove_whose_reported_index_holds_another_item_maps_the_collection_again()
    {
        using var test = new OahuTestLoop();
        var collection = new RangeCollection([new("a"), new("b"), new("c")]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() => collection.RemoveRange(0, 1, reportedIndex: 1));

        Assert.Equal(["b", "c"], list.Items.Select(row => row.Key));
        VerifyMatches(list, collection, check);
        test.Finish();
    }

    [Theory]
    [InlineData("add", "remove")]
    [InlineData("add", "replace")]
    [InlineData("add", "add")]
    [InlineData("remove", "add")]
    [InlineData("replace", "remove")]
    [InlineData("move", "replace")]
    [InlineData("move", "add")]
    public void A_change_an_earlier_handler_makes_inside_the_event_is_followed_and_the_late_event_too(
        string change, string inside)
    {
        using var test = new OahuTestLoop();
        var collection = new RangeCollection([new("a"), new("b"), new("c")]);
        var changed = false;
        KeyedListSource<Row>? list = null;
        // Added before the list's handler: its change, and its event, reach the list before the event it handles.
        collection.CollectionChanged += (_, _) =>
        {
            if (changed)
                return;
            changed = true;
            switch (inside)
            {
                case "remove":
                    collection.RemoveRange(0, 1);
                    break;
                case "replace":
                    collection.ReplaceRange(0, [new("r")]);
                    break;
                default:
                    collection.AddRange(0, [new("y")]);
                    break;
            }

            // The list has not heard of the outer change yet: the rows match the collection only once it has.
        };
        list = OahuKeyedList.FromCollection(collection, ToRow);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            switch (change)
            {
                case "add":
                    collection.AddRange(1, [new("x")]);
                    break;
                case "remove":
                    collection.RemoveRange(1, 1);
                    break;
                case "replace":
                    collection.ReplaceRange(1, [new("x")]);
                    break;
                default:
                    collection.MoveRange(0, 2, 1);
                    break;
            }

            VerifyMatches(list, collection);
        });

        VerifyMatches(list, collection, check);
        Assert.All(collection, item => Assert.Equal(1, item.Handlers));
        test.Finish();
    }

    [Theory]
    [InlineData("an add of another item")]
    [InlineData("a replace whose old item is not at the index")]
    [InlineData("a move of an item that moved already")]
    [InlineData("a remove of an item at the index that is another")]
    public void An_event_with_the_right_count_and_the_wrong_items_maps_the_collection_again(string change)
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var b = new Item("b");
        var c = new Item("c");
        var x = new Item("x");
        var collection = new RangeCollection([a, b, c]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() =>
        {
            switch (change)
            {
                case "an add of another item":
                    collection.Silently.Insert(0, x);
                    collection.Raise(new(NotifyCollectionChangedAction.Add, new List<Item> { new("y") }, 0));
                    break;
                case "a replace whose old item is not at the index":
                    collection.Silently[1] = x;
                    collection.Raise(new(NotifyCollectionChangedAction.Replace, new List<Item> { x }, new List<Item> { a }, 1));
                    break;
                case "a move of an item that moved already":
                    collection.MoveRange(0, 2, 1);
                    VerifyMatches(list, collection);
                    collection.Raise(new(NotifyCollectionChangedAction.Move, new List<Item> { a }, 2, 0));
                    break;
                default:
                    collection.Silently.Remove(c);
                    collection.Raise(new(NotifyCollectionChangedAction.Remove, new List<Item> { c }, 0));
                    break;
            }

            VerifyMatches(list, collection);
        });

        VerifyMatches(list, collection, check);
        Assert.Equal(0, collection.Contains(a) ? a.Handlers - 1 : a.Handlers);
        Assert.Equal(collection.Contains(x) ? 1 : 0, x.Handlers);
        test.Finish();
    }

    [Theory]
    [InlineData("an add")]
    [InlineData("a replace")]
    [InlineData("a reset")]
    [InlineData("an item's change")]
    public void A_row_function_that_raises_an_items_change_as_it_maps_leaves_the_rows_those_of_the_collection(string change)
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var x = new Item("x");
        var collection = new ResettingCollection(change == "a replace" ? [a, new("x")] : [a]);
        var raises = false;
        // The first time it maps x, it changes a, whose event resyncs inside the mapping of the change.
        var list = OahuKeyedList.FromCollection(collection, item =>
        {
            if (raises && ReferenceEquals(item, x))
            {
                raises = false;
                a.Text = "A2";
            }

            return ToRow(item);
        });
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        if (change == "an item's change")
            test.Run(() => collection.Add(x));

        raises = true;
        test.Run(() =>
        {
            switch (change)
            {
                case "an add":
                    collection.Add(x);
                    break;
                case "a replace":
                    collection.Replace(1, x);
                    break;
                case "a reset":
                    collection.ResetTo([a, x]);
                    break;
                default:
                    x.Text = "X2";
                    break;
            }
        });

        Assert.False(raises);
        Assert.Equal(new Row("a", "A2"), list.Items[0]);
        VerifyMatches(list, collection, check);
        Assert.Equal((1, 1), (a.Handlers, x.Handlers));

        // The resync inside the mapping followed x once, and the change that gave way to it did not count it again.
        test.Run(() => collection.RemoveAt(1));
        VerifyMatches(list, collection, check);
        Assert.Equal(0, x.Handlers);
        test.Finish();
    }

    [Fact]
    public void An_item_that_raises_its_change_with_another_sender_maps_its_own_row()
    {
        using var test = new OahuTestLoop();
        var forwarding = new Forwarding("f");
        var collection = new Counted<INotifyPropertyChanged>([forwarding]);
        var list = OahuKeyedList.FromCollection(
            collection, item => new Row(((Forwarding)item).Key, ((Forwarding)item).Text));
        using var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<Row>>>());

        test.Run(() => forwarding.Text = "F2");

        Assert.Equal([new Row("f", "F2")], list.Items);
        test.Finish();
    }

    // raf:6e89fc4986: each item's handler knows its item, so a wrapper that forwards its model's event, with the model
    // as the sender, maps the wrapper's row as well as the model's.
    [Fact]
    public void A_model_and_a_wrapper_that_forwards_its_event_both_map_their_rows()
    {
        using var test = new OahuTestLoop();
        var model = new Item("m", "one");
        var wrapper = new Wrapping("w", model);
        var collection = new ObservableCollection<INotifyPropertyChanged>([model, wrapper]);
        var list = OahuKeyedList.FromCollection(collection, item => item switch
        {
            Wrapping wrapping => new Row(wrapping.Key, wrapping.Model.Text),
            _ => ToRow((Item)item),
        });
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        Assert.Equal(2, model.Handlers);

        test.Run(() => model.Text = "two");
        Assert.Equal([new Row("m", "two"), new Row("w", "two")], check.Rows);
        check.VerifyMatchesItems();

        // Each removal removes the handler that was added for that item.
        collection.Remove(wrapper);
        Assert.Equal(1, model.Handlers);
        test.Run(() => model.Text = "three");
        Assert.Equal([new Row("m", "three")], check.Rows);
        collection.Remove(model);
        Assert.Equal(0, model.Handlers);
        test.RunPosted();
        test.Finish();
    }

    // raf:68324a97c6: an item whose add accessor changes it and raises its event; the rows show what it holds after.
    [Theory]
    [InlineData("a replace")]
    [InlineData("an add")]
    [InlineData("a reset")]
    public void An_item_that_changes_as_its_handler_is_added_shows_its_text_after(string change)
    {
        using var test = new OahuTestLoop();
        var collection = new Counted<INotifyPropertyChanged>([new Item("a", "old")]);
        var list = OahuKeyedList.FromCollection(collection, item => item switch
        {
            Loading loading => new Row(loading.Key, loading.Text),
            _ => ToRow((Item)item),
        });
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        var first = new Loading("a");
        var second = new Loading("b");

        test.Run(() =>
        {
            switch (change)
            {
                case "a replace":
                    collection[0] = first;
                    break;
                case "an add":
                    collection.RemoveAt(0);
                    collection.Add(first);
                    break;
                default:
                    collection.ResetTo([first, second]);
                    break;
            }
        });

        Loading[] loaded = change == "a reset" ? [first, second] : [first];
        Assert.Equal(loaded.Select(item => new Row(item.Key, "loaded")), check.Rows);
        Assert.All(loaded, item => Assert.Equal(("loaded", 1), (item.Text, item.Handlers)));
        check.VerifyMatchesItems();

        // Each is followed once: removing it removes its one handler.
        test.Run(() =>
        {
            while (collection.Count > 0)
                collection.RemoveAt(0);
        });
        Assert.All(loaded, item => Assert.Equal(0, item.Handlers));
        test.Finish();
    }

    // raf:296ef4f384: an item that calls each handler it is given, at every add, is added once and its row read after.
    // An item that loads as it is followed when the source connects is mapped once that is over.
    [Fact]
    public void An_item_that_loads_as_the_source_connects_shows_its_text_after()
    {
        using var test = new OahuTestLoop();
        var loading = new Hooked("a")
        {
            OnAdd = (item, handler) =>
            {
                item.Text = "loaded";
                handler(item, new PropertyChangedEventArgs(nameof(Hooked.Text)));
            },
        };
        var collection = new Counted<INotifyPropertyChanged>([loading]);
        var list = OahuKeyedList.FromCollection(collection, item => HookedRow((Hooked)item));

        using (var check = OahuKeyedListCheck<Row>.Attach(list))
        {
            Assert.Equal([new Row("a", "loaded")], check.Rows);
            Assert.Equal((1, 1), (loading.Adds, loading.Handlers));
        }

        Assert.Equal((0, 0), (collection.Handlers, loading.Handlers));
        test.RunPosted();
        test.Finish();
    }

    [Fact]
    public void An_item_that_calls_each_new_handler_is_followed_with_one_add_and_shows_its_text_after()
    {
        using var test = new OahuTestLoop();
        var collection = new Counted<INotifyPropertyChanged>([]);
        var list = OahuKeyedList.FromCollection(collection, item => HookedRow((Hooked)item));
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        var replaying = new Hooked("a")
        {
            OnAdd = (item, handler) =>
            {
                item.Text = "loaded";
                handler(item, new PropertyChangedEventArgs(nameof(Hooked.Text)));
            },
        };

        test.Run(() => collection.Add(replaying));

        Assert.Equal(1, replaying.Adds);
        Assert.Equal([new Row("a", "loaded")], check.Rows);
        check.VerifyMatchesItems();
        test.Run(() => collection.RemoveAt(0));
        Assert.Equal(0, replaying.Handlers);
        test.Finish();
    }

    // An item whose add changes the collection: that change is owed, and the collection mapped once the add is over.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_collection_changed_from_inside_an_items_add_is_mapped_after_it(bool reset)
    {
        using var test = new OahuTestLoop();
        var collection = new Counted<INotifyPropertyChanged>([]);
        var list = OahuKeyedList.FromCollection(collection, item => HookedRow((Hooked)item));
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        var extra = new Hooked("b");
        var adding = new Hooked("a") { OnAdd = (item, _) => collection.Add(extra) };

        // As an add's item is followed, or as a reset follows the collection again.
        test.Run(() =>
        {
            if (reset)
                collection.ResetTo([adding]);
            else
                collection.Add(adding);
        });

        Assert.Equal([new Row("a", "pending"), new Row("b", "pending")], check.Rows);
        Assert.Equal((1, 1), (adding.Handlers, extra.Handlers));
        check.VerifyMatchesItems();
        test.Finish();
    }

    // The last subscription ends from inside an add or a remove, as a change follows or lets go items: no handler stays,
    // and a later subscription adds one set.
    [Theory]
    [InlineData("an add")]
    [InlineData("a remove")]
    [InlineData("a reset")]
    public void A_subscription_ended_from_inside_an_add_or_a_remove_leaves_no_handler(string change)
    {
        using var test = new OahuTestLoop();
        var a = new Hooked("a");
        var b = new Hooked("b");
        var collection = new Counted<INotifyPropertyChanged>([a]);
        var list = OahuKeyedList.FromCollection(collection, item => HookedRow((Hooked)item));
        IDisposable? subscription = list.Subscribe(new Recording<Batch>());
        Action<Hooked> end = item =>
        {
            item.OnAdd = null;
            item.OnRemove = null;
            subscription!.Dispose();
        };

        test.Run(() =>
        {
            switch (change)
            {
                case "an add":
                    b.OnAdd = (item, _) => end(item);
                    collection.Add(b);
                    break;
                case "a remove":
                    a.OnRemove = end;
                    collection.RemoveAt(0);
                    break;
                default:
                    b.OnAdd = (item, _) => end(item);
                    collection.ResetTo([a, b]);
                    break;
            }
        });

        Assert.Equal((0, 0, 0), (collection.Handlers, a.Handlers, b.Handlers));
        using (var check = OahuKeyedListCheck<Row>.Attach(list))
        {
            Assert.Equal(1, collection.Handlers);
            Assert.All(collection, item => Assert.Equal(1, ((Hooked)item).Handlers));
            check.VerifyMatchesItems();
        }

        Assert.Equal((0, 0, 0), (collection.Handlers, a.Handlers, b.Handlers));
        test.RunPosted();
        test.Finish();
    }

    internal static Row HookedRow(Hooked item) => new(item.Key, item.Text);

    // An item whose add accessor runs code a test gives it, after it keeps the handler.
    internal sealed class Hooked(string key) : INotifyPropertyChanged
    {
        private PropertyChangedEventHandler? _handlers;

        public string Key { get; } = key;

        public string Text { get; set; } = "pending";

        public int Handlers => _handlers?.GetInvocationList().Length ?? 0;

        public int Adds { get; private set; }

        public Action<Hooked, PropertyChangedEventHandler>? OnAdd { get; set; }

        public Action<Hooked>? OnRemove { get; set; }

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add
            {
                Adds++;
                _handlers += value;

                // Ten nested adds is a recursion: it stops there rather than overflowing the stack.
                if (Adds <= 10 && value is not null)
                    OnAdd?.Invoke(this, value);
            }
            remove
            {
                _handlers -= value;
                OnRemove?.Invoke(this);
            }
        }

        public void Raise() => _handlers?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
    }

    // An item that loads as its first handler is added: it changes its text and raises its event.
    private sealed class Loading(string key) : INotifyPropertyChanged
    {
        private PropertyChangedEventHandler? _handlers;

        public string Key { get; } = key;

        public string Text { get; private set; } = "pending";

        public int Handlers => _handlers?.GetInvocationList().Length ?? 0;

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add
            {
                _handlers += value;
                if (Text == "pending")
                {
                    Text = "loaded";
                    _handlers?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
                }
            }
            remove => _handlers -= value;
        }
    }

    // A wrapper with its own key, which forwards its event to the model it wraps.
    private sealed class Wrapping(string key, Item model) : INotifyPropertyChanged
    {
        public string Key { get; } = key;

        public Item Model { get; } = model;

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add => Model.PropertyChanged += value;
            remove => Model.PropertyChanged -= value;
        }
    }

    // The handlers' rule: a handler counts as added from before its add, so one the add kept before it threw is removed.
    [Fact]
    public void A_collection_whose_add_keeps_its_handler_and_throws_is_let_go_and_its_changes_do_nothing()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var collection = new Counted<INotifyPropertyChanged>([a]) { StoresThenThrows = true };
        var list = OahuKeyedList.FromCollection(collection, ToAnyRow);

        Assert.Throws<RefusedException>(() => list.Subscribe(new Recording<IReadOnlyList<ListOp<AnyRow>>>()));
        Assert.Equal((0, 0), (collection.Handlers, a.Handlers));

        // A handler the remove could not take does nothing either: it follows no item it is told of.
        collection.StoresThenThrows = false;
        var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<AnyRow>>>());
        var b = new Item("b");
        collection.Add(b);
        Assert.Equal((1, 1, 1), (collection.Handlers, a.Handlers, b.Handlers));
        subscription.Dispose();
        Assert.Equal((0, 0, 0), (collection.Handlers, a.Handlers, b.Handlers));
        test.RunPosted();
        test.Finish();
    }

    [Fact]
    public void A_collection_whose_remove_throws_once_keeps_a_handler_that_does_nothing()
    {
        using var test = new OahuTestLoop();
        var collection = new Counted<INotifyPropertyChanged>([new Item("a")]);
        var list = OahuKeyedList.FromCollection(collection, ToAnyRow);
        var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<AnyRow>>>());

        // The remove's failure is a fault, as any disconnect's is.
        collection.RemoveFailures = 1;
        subscription.Dispose();
        Assert.Equal(1, collection.Handlers);

        // The handler the remove left changes nothing and follows no new item.
        var b = new Item("b");
        collection.Add(b);
        Assert.Equal(0, b.Handlers);
        Assert.Equal(["a", "b"], list.Items.Select(row => row.Key));
        Assert.IsType<RefusedException>(Assert.Throws<OahuFaultException>(test.Finish).InnerException);
    }

    [Fact]
    public void An_item_whose_add_keeps_its_handler_and_throws_is_let_go_and_followed_at_the_next_change()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var refusing = new Refusing("r") { StoresThenThrows = true };
        var collection = new Counted<INotifyPropertyChanged>([a, refusing]);
        var list = OahuKeyedList.FromCollection(collection, ToAnyRow);

        Assert.Throws<RefusedException>(() => list.Subscribe(new Recording<IReadOnlyList<ListOp<AnyRow>>>()));
        Assert.Equal((0, 0, 0), (collection.Handlers, a.Handlers, refusing.Handlers));

        // As the item enters by a change, its kept handler is removed and the collection mapped again.
        refusing.StoresThenThrows = false;
        using var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<AnyRow>>>());
        var storing = new Refusing("s") { StoresThenThrows = true };
        Assert.Throws<RefusedException>(() => collection.Add(storing));
        Assert.Equal((0, 0, 0), (a.Handlers, refusing.Handlers, storing.Handlers));

        storing.StoresThenThrows = false;
        collection.Add(new Item("c"));
        Assert.Equal((1, 1, 1), (a.Handlers, refusing.Handlers, storing.Handlers));
        VerifyMatches(list, collection, ToAnyRow);
        test.RunPosted();
        test.Finish();
    }

    // A value is not followed: each event gives a new box of it, which its handler could not be found by again.
    [Fact]
    public void An_item_that_is_a_value_is_mapped_but_never_followed()
    {
        using var test = new OahuTestLoop();
        var inner = new Item("a");
        var values = new ObservableCollection<Wrapper>([new Wrapper(inner)]);
        var boxed = new ObservableCollection<INotifyPropertyChanged>([new Wrapper(inner)]);
        var list = OahuKeyedList.FromCollection(values, wrapper => new Row(wrapper.Inner.Key, wrapper.Inner.Text));
        var anyList = OahuKeyedList.FromCollection(boxed, item => new AnyRow(((Wrapper)item).Inner.Key));
        using var subscription = list.Subscribe(new Recording<Batch>());
        using var anySubscription = anyList.Subscribe(new Recording<IReadOnlyList<ListOp<AnyRow>>>());

        Assert.Equal(0, inner.Handlers);
        Assert.Equal(["a"], list.Items.Select(row => row.Key));
        Assert.Equal(["a"], anyList.Items.Select(row => row.Key));
        values.Add(new Wrapper(new Item("b")));
        values.RemoveAt(0);
        boxed.RemoveAt(0);
        Assert.Equal(0, inner.Handlers);
        Assert.Equal(["b"], list.Items.Select(row => row.Key));
        Assert.Empty(anyList.Items);
        test.RunPosted();
        test.Finish();
    }

    // A value that forwards its event to the model it wraps.
    public readonly struct Wrapper(Item inner) : INotifyPropertyChanged
    {
        public Item Inner { get; } = inner;

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add => Inner.PropertyChanged += value;
            remove => Inner.PropertyChanged -= value;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_item_whose_handler_cannot_be_removed_at_a_reset_has_one_handler_after_recovery_and_none_after_disposal(
        bool stillRefuses)
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var refusing = new Refusing("r");
        var collection = new Counted<INotifyPropertyChanged>([a, refusing]);
        var list = OahuKeyedList.FromCollection(collection, ToAnyRow);
        var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<AnyRow>>>());

        // A reset that drops the item lets it go: its refused remove is thrown, and then no item is followed.
        refusing.RemoveThrows = true;
        var b = new Item("b");
        Assert.Throws<RefusedException>(() => collection.ResetTo([a, b]));
        Assert.Equal((0, 1, 0), (a.Handlers, refusing.Handlers, b.Handlers));

        // The next change, which brings the item back, maps the collection again. The refused remove is tried again
        // first; if it still throws, the handler left on the item is kept rather than a second added.
        refusing.RemoveThrows = stillRefuses;
        collection.Add(refusing);
        VerifyMatches(list, collection, ToAnyRow);
        Assert.Equal((1, 1, 1), (a.Handlers, refusing.Handlers, b.Handlers));
        test.RunPosted();

        refusing.RemoveThrows = false;
        subscription.Dispose();
        Assert.Equal((0, 0, 0, 0), (collection.Handlers, a.Handlers, refusing.Handlers, b.Handlers));
        test.Finish();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_item_whose_handler_cannot_be_removed_as_it_leaves_is_let_go_at_the_next_change_or_at_disposal(
        bool stillRefuses)
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var refusing = new Refusing("r");
        var collection = new Counted<INotifyPropertyChanged>([a, refusing]);
        var list = OahuKeyedList.FromCollection(collection, ToAnyRow);
        var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<AnyRow>>>());

        refusing.RemoveThrows = true;
        Assert.Throws<RefusedException>(() => collection.RemoveAt(1));
        Assert.Equal((1, 1), (a.Handlers, refusing.Handlers));

        // The next change maps the collection again, and tries the refused remove again first: the item it no longer
        // holds is let go then, or, if its remove still throws, at disposal.
        refusing.RemoveThrows = stillRefuses;
        collection.Add(new Item("b"));
        VerifyMatches(list, collection, ToAnyRow);
        Assert.Equal(stillRefuses ? 1 : 0, refusing.Handlers);
        test.RunPosted();

        refusing.RemoveThrows = false;
        subscription.Dispose();
        Assert.Equal((0, 0, 0), (collection.Handlers, a.Handlers, refusing.Handlers));
        test.Finish();
    }

    [Fact]
    public void Unobserved_its_rows_map_the_collection_at_each_read()
    {
        var collection = new ObservableCollection<Item>([new("a")]);
        var list = OahuKeyedList.FromCollection(collection, ToRow);

        Assert.Equal([new Row("a", "")], list.Items);
        collection.Add(new("b"));
        collection[0].Text = "A2";

        Assert.Equal([new Row("a", "A2"), new Row("b", "")], list.Items);
        Assert.Equal(1, list.IndexOf("b"));
    }

    [Fact]
    public void A_screen_receives_the_rows_and_the_collections_changes_and_disconnects_with_it()
    {
        using var test = new OahuTestLoop();
        var collection = new ResettingCollection([new("a")]);
        var exporter = new RowsExporter(OahuKeyedList.FromCollection(collection, ToRow));
        var sink = new CountingSink();

        test.Run(() =>
        {
            exporter.Connect(sink);
            exporter.Subscribe(0);
        });
        Assert.Equal(1, sink.Messages);
        Assert.Equal(1, collection.Handlers);

        test.Run(() =>
        {
            collection.Add(new("b"));
            collection.Add(new("c"));
        });
        Assert.Equal(2, sink.Messages);

        test.Run(exporter.Dispose);
        Assert.Equal(0, collection.Handlers);
        test.Finish();
    }

    // Compares the list's rows directly with the collection, as the row function maps it now, and then, given a check,
    // the rows the check received with the list's. The check alone compares only what the list delivered with what it
    // holds, so a list whose rows disagree with its collection passes it.
    internal static void VerifyMatches<TItem, TRow>(
        KeyedListSource<TRow> list, IEnumerable<TItem> collection, Func<TItem, TRow> row, OahuKeyedListCheck<TRow>? check = null)
        where TRow : IOahuKeyed
    {
        Assert.Equal(collection.Select(row), list.Items);
        check?.VerifyMatchesItems();
    }

    internal static void VerifyMatches(
        KeyedListSource<Row> list, IEnumerable<Item> collection, OahuKeyedListCheck<Row>? check = null) =>
        VerifyMatches(list, collection, ToRow, check);

    internal static Row ToRow(Item item) => new(item.Key, item.Text);

    internal static AnyRow ToAnyRow(INotifyPropertyChanged item) =>
        new(item is Item known ? known.Key : ((Refusing)item).Key);

    public sealed record AnyRow(string Key) : IOahuKeyed;

    internal sealed class RefusedException : Exception;

    // An item whose PropertyChanged can refuse a handler.
    internal sealed class Refusing(string key) : INotifyPropertyChanged
    {
        private PropertyChangedEventHandler? _handlers;

        public string Key { get; } = key;

        public bool Throws { get; set; }

        public int Handlers => _handlers?.GetInvocationList().Length ?? 0;

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add
            {
                if (Throws)
                    throw new RefusedException();
                _handlers += value;
                if (StoresThenThrows)
                    throw new RefusedException();
            }
            remove
            {
                if (RemoveThrows)
                    throw new RefusedException();
                _handlers -= value;
            }
        }

        public bool RemoveThrows { get; set; }

        // The add keeps the handler and then throws.
        public bool StoresThenThrows { get; set; }
    }

    // An observable collection that says how many handlers it has, and can reset to other items.
    internal sealed class Counted<T>(IEnumerable<T> items) : ObservableCollection<T>(items)
    {
        public int Handlers { get; private set; }

        // Refuses to remove a handler it does not have, as an event whose accessors keep their own list can.
        public bool Strict { get; init; }

        // The add keeps the handler and then throws.
        public bool StoresThenThrows { get; set; }

        // How many removes from now on throw before they remove anything.
        public int RemoveFailures { get; set; }

        // Runs after an add keeps the handler.
        public Action? OnAdd { get; set; }

        public override event NotifyCollectionChangedEventHandler? CollectionChanged
        {
            add
            {
                base.CollectionChanged += value;
                Handlers++;
                OnAdd?.Invoke();
                if (StoresThenThrows)
                    throw new RefusedException();
            }
            remove
            {
                if (RemoveFailures > 0)
                {
                    RemoveFailures--;
                    throw new RefusedException();
                }

                if (Strict && Handlers == 0)
                    throw new InvalidOperationException("No handler to remove.");
                base.CollectionChanged -= value;
                Handlers--;
            }
        }

        public void ResetTo(IEnumerable<T> items)
        {
            Items.Clear();
            foreach (var item in items)
                Items.Add(item);
            OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
        }
    }

    public sealed record Row(string Key, string Text) : IOahuKeyed;

    // An item view model whose properties tell of their changes.
    public sealed class Item(string key, string text = "") : INotifyPropertyChanged
    {
        private string _key = key;
        private string _text = text;

        public event PropertyChangedEventHandler? PropertyChanged;

        public int Handlers => PropertyChanged?.GetInvocationList().Length ?? 0;

        public string Key
        {
            get => _key;
            set
            {
                _key = value;
                Raise(nameof(Key));
            }
        }

        public string Text
        {
            get => _text;
            set
            {
                _text = value;
                Raise(nameof(Text));
            }
        }

        public void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    // An observable collection that says how many handlers it has, and can reset to other items.
    private sealed class ResettingCollection(IEnumerable<Item> items) : ObservableCollection<Item>(items)
    {
        public int Handlers { get; private set; }

        public override event NotifyCollectionChangedEventHandler? CollectionChanged
        {
            add
            {
                base.CollectionChanged += value;
                Handlers++;
            }
            remove
            {
                base.CollectionChanged -= value;
                Handlers--;
            }
        }

        public void Replace(int index, Item item) => this[index] = item;

        public void ResetTo(IEnumerable<Item> items)
        {
            Items.Clear();
            foreach (var item in items)
                Items.Add(item);
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    // A collection of its own that raises range events, as some libraries' collections do, and can misreport them.
    private sealed class RangeCollection(IEnumerable<Item> items) : IReadOnlyList<Item>, INotifyCollectionChanged
    {
        private readonly List<Item> _items = [.. items];

        public event NotifyCollectionChangedEventHandler? CollectionChanged;

        public int Count => _items.Count;

        public Item this[int index] => _items[index];

        // Its items, to change without an event.
        public List<Item> Silently => _items;

        public IEnumerator<Item> GetEnumerator() => _items.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public void AddRange(int index, Item[] added, int? reportedIndex = null, int? reportedCount = null)
        {
            _items.InsertRange(index, added);
            Raise(new(NotifyCollectionChangedAction.Add, added.Take(reportedCount ?? added.Length).ToList(), reportedIndex ?? index));
        }

        public void RemoveRange(int index, int count, int? reportedIndex = null)
        {
            var removed = _items.GetRange(index, count);
            _items.RemoveRange(index, count);
            Raise(new(NotifyCollectionChangedAction.Remove, removed, reportedIndex ?? index));
        }

        public void ReplaceRange(int index, Item[] replacing)
        {
            var replaced = _items.GetRange(index, replacing.Length);
            for (var i = 0; i < replacing.Length; i++)
                _items[index + i] = replacing[i];
            Raise(new(NotifyCollectionChangedAction.Replace, replacing.ToList(), replaced, index));
        }

        // Moves count items from index so that the first of them is at newIndex in the list they leave.
        public void MoveRange(int index, int newIndex, int count)
        {
            var moved = _items.GetRange(index, count);
            _items.RemoveRange(index, count);
            _items.InsertRange(newIndex, moved);
            Raise(new(NotifyCollectionChangedAction.Move, moved, newIndex, index));
        }

        public void Raise(NotifyCollectionChangedEventArgs change) => CollectionChanged?.Invoke(this, change);
    }

    // An item view model that forwards its event to the model it wraps: a handler is called with the model as sender.
    private sealed class Forwarding(string key) : INotifyPropertyChanged
    {
        private readonly Model _model = new();

        public string Key { get; } = key;

        public string Text
        {
            get => _model.Text;
            set => _model.Text = value;
        }

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add => _model.PropertyChanged += value;
            remove => _model.PropertyChanged -= value;
        }

        private sealed class Model : INotifyPropertyChanged
        {
            private string _text = "";

            public event PropertyChangedEventHandler? PropertyChanged;

            public string Text
            {
                get => _text;
                set
                {
                    _text = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
                }
            }
        }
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

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using AdamE.Oahu.Testing;
using Xunit;
using Batch = System.Collections.Generic.IReadOnlyList<AdamE.Oahu.ListOp<AdamE.Oahu.AdapterSeam.Tests.Collections.CollectionListTests.Row>>;
using Item = AdamE.Oahu.AdapterSeam.Tests.Collections.CollectionListTests.Item;
using Op = AdamE.Oahu.ListOp<AdamE.Oahu.AdapterSeam.Tests.Collections.CollectionListTests.Row>;
using Row = AdamE.Oahu.AdapterSeam.Tests.Collections.CollectionListTests.Row;

namespace AdamE.Oahu.AdapterSeam.Tests.Collections;

public sealed class CollectionPropertyTests
{
    [Fact]
    public void A_null_or_empty_argument_throws_and_names_it()
    {
        var owner = new Owner();

        Assert.Equal("owner", Assert.Throws<ArgumentNullException>(
            () => OahuKeyedList.FromCollection<Item, Row>(null!, "Items", () => null, ToRow)).ParamName);
        Assert.Equal("propertyName", Assert.Throws<ArgumentNullException>(
            () => OahuKeyedList.FromCollection<Item, Row>(owner, null!, () => null, ToRow)).ParamName);
        Assert.Equal("propertyName", Assert.Throws<ArgumentException>(
            () => OahuKeyedList.FromCollection<Item, Row>(owner, "", () => null, ToRow)).ParamName);
        Assert.Equal("read", Assert.Throws<ArgumentNullException>(
            () => OahuKeyedList.FromCollection<Item, Row>(owner, "Items", null!, ToRow)).ParamName);
        Assert.Equal("row", Assert.Throws<ArgumentNullException>(
            () => OahuKeyedList.FromCollection<Item, Row>(owner, "Items", () => null, null!)).ParamName);
    }

    [Fact]
    public void A_new_collection_that_shares_keys_is_reconciled_and_the_rows_whose_keys_stay_keep_their_identity()
    {
        using var test = new OahuTestLoop();
        var owner = new Owner { Items = new Counting([new("a"), new("b"), new("c")]) };
        var list = owner.List();
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() => owner.Items = new Counting([new("c"), new("a", "A2"), new("d")]));

        VerifyMatches(list, owner, check);
        Assert.Equal([new Row("c", ""), new Row("a", "A2"), new Row("d", "")], list.Items);
        var batch = observer.Values[1];
        Assert.DoesNotContain(batch, op => op is Op.Clear);
        // a and c stay: neither is removed, and nothing but d is inserted.
        Assert.Equal(["d"], batch.OfType<Op.Insert>().Select(insert => insert.Item.Key));
        Assert.Equal([1], batch.OfType<Op.Remove>().Select(_ => 1));
        test.Finish();
    }

    [Fact]
    public void The_old_collection_and_its_items_are_let_go_and_their_later_changes_change_nothing()
    {
        using var test = new OahuTestLoop();
        var oldItem = new Item("a");
        var old = new Counting([oldItem]);
        var newItem = new Item("b");
        var replacement = new Counting([newItem]);
        var owner = new Owner { Items = old };
        var list = owner.List();
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        Assert.Equal((1, 1, 0, 0), (old.Handlers, oldItem.Handlers, replacement.Handlers, newItem.Handlers));

        test.Run(() => owner.Items = replacement);
        VerifyMatches(list, owner);
        Assert.Equal((0, 0, 1, 1), (old.Handlers, oldItem.Handlers, replacement.Handlers, newItem.Handlers));

        var batches = observer.Values.Count;
        test.Run(() =>
        {
            old.Add(new("x"));
            oldItem.Text = "A2";
        });
        Assert.Equal(batches, observer.Values.Count);
        VerifyMatches(list, owner);

        test.Run(() => replacement.Add(new("c")));
        VerifyMatches(list, owner, check);
        Assert.Equal(["b", "c"], list.Items.Select(row => row.Key));
        test.Finish();
    }

    [Fact]
    public void Null_is_an_empty_list_and_a_collection_after_it_is_followed()
    {
        using var test = new OahuTestLoop();
        var first = new Counting([new("a")]);
        var owner = new Owner { Items = first };
        var list = owner.List();
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() => owner.Items = null);
        VerifyMatches(list, owner);
        Assert.Equal(0, first.Handlers);

        var second = new Counting([new("b")]);
        test.Run(() => owner.Items = second);
        VerifyMatches(list, owner);
        test.Run(() => second.Add(new("c")));

        VerifyMatches(list, owner, check);
        Assert.Equal(["b", "c"], check.Rows.Select(row => row.Key));
        test.Finish();
    }

    [Fact]
    public void The_same_collection_assigned_again_stays_followed_once_and_changes_nothing()
    {
        using var test = new OahuTestLoop();
        var items = new Counting([new("a")]);
        var owner = new Owner { Items = items };
        var list = owner.List();
        var observer = new Recording<Batch>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var (adds, removes) = (items.Adds, items.Removes);
        test.Run(() => owner.Items = items);
        VerifyMatches(list, owner);
        test.Run(() => owner.Raise(null));
        VerifyMatches(list, owner);

        // Its handler stays: it is not removed and added again.
        Assert.Equal((adds, removes), (items.Adds, items.Removes));
        Assert.Equal(1, items.Handlers);
        Assert.Single(observer.Values);
        test.Run(() => items.Add(new("b")));
        VerifyMatches(list, owner, check);
        test.Finish();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void An_event_with_no_property_name_reads_the_property_again(string? name)
    {
        using var test = new OahuTestLoop();
        var owner = new Owner { Items = new Counting([new("a")]) };
        var list = owner.List();
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        owner.SetSilently(new Counting([new("b")]));
        test.Run(() => owner.Raise(name));

        VerifyMatches(list, owner, check);
        Assert.Equal(["b"], check.Rows.Select(row => row.Key));
        test.Finish();
    }

    [Fact]
    public void An_event_for_another_property_reads_nothing()
    {
        using var test = new OahuTestLoop();
        var owner = new Owner { Items = new Counting([new("a")]) };
        var list = owner.List();
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        var reads = owner.Reads;

        test.Run(() => owner.Raise("Title"));
        Assert.Null(OtherThread.Catch(() => owner.Raise("Title")));

        Assert.Equal(reads, owner.Reads);
        test.Finish();
    }

    [Fact]
    public void Replaced_while_it_is_not_observed_its_rows_and_its_next_replay_are_the_new_collections()
    {
        using var test = new OahuTestLoop();
        var old = new Counting([new("a")]);
        var owner = new Owner { Items = old };
        var list = owner.List();
        OahuKeyedListCheck<Row>.Attach(list).Dispose();

        owner.Items = new Counting([new("b")]);

        Assert.Equal(0, old.Handlers);
        Assert.Equal([new Row("b", "")], list.Items);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        Assert.Equal([new Row("b", "")], check.Rows);
        test.Finish();
    }

    [Fact]
    public void A_collection_that_does_not_notify_is_a_snapshot_until_the_property_is_set_again()
    {
        using var test = new OahuTestLoop();
        var item = new Item("a");
        var loaded = new List<Item> { item };
        var owner = new Owner { Items = loaded };
        var list = owner.List();
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        // Its items are followed.
        test.Run(() => item.Text = "A2");
        VerifyMatches(list, owner);

        // A change to the list itself is not seen until the property is set again.
        loaded.Add(new("b"));
        test.Run(() => { });
        Assert.Equal([new Row("a", "A2")], list.Items);
        test.Run(() => owner.Items = loaded.ToList());

        VerifyMatches(list, owner, check);
        Assert.Equal(["a", "b"], check.Rows.Select(row => row.Key));
        test.Finish();
    }

    [Fact]
    public void A_new_collection_with_a_row_that_is_not_valid_is_a_fault_and_a_valid_one_after_it_is_followed()
    {
        using var test = new OahuTestLoop();
        var owner = new Owner { Items = new Counting([new("a")]) };
        var list = owner.List();
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var thrown = Record.Exception(() => owner.Items = new Counting([new("b"), new("b")]));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.Equal(["a"], list.Items.Select(row => row.Key));

        owner.Items = new Counting([new("c")]);
        VerifyMatches(list, owner);
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    [Fact]
    public void The_property_set_off_the_loops_thread_is_a_fault_that_changes_nothing()
    {
        using var test = new OahuTestLoop();
        var old = new Counting([new("a")]);
        var owner = new Owner { Items = old };
        var list = owner.List();
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var thrown = OtherThread.Catch(() => owner.Items = new Counting([new("b")]));

        var fault = Assert.IsType<OahuFaultException>(thrown);
        Assert.Contains("raised PropertyChanged off its loop's thread", fault.Message, StringComparison.Ordinal);
        Assert.Equal(["a"], list.Items.Select(row => row.Key));
        Assert.Equal(1, old.Handlers);
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    [Fact]
    public void Its_handler_on_the_owner_is_there_only_while_it_is_observed()
    {
        using var test = new OahuTestLoop();
        var owner = new Owner { Items = new Counting([new("a")]) };
        var list = owner.List();
        Assert.Equal(0, owner.Handlers);

        var check = OahuKeyedListCheck<Row>.Attach(list);
        Assert.Equal(1, owner.Handlers);
        check.Dispose();

        Assert.Equal(0, owner.Handlers);
        Assert.Equal(0, ((Counting)owner.Items!).Handlers);
        test.Finish();
    }

    [Fact]
    public void The_property_set_as_the_list_disconnects_changes_nothing_through_the_handler_it_removed()
    {
        using var test = new OahuTestLoop();
        var owner = new Owner { Items = new Counting([new("a")]) };
        var list = owner.List();
        IDisposable? subscription = null;
        // Added before the list's own handler, so the event calls it first, and then the list's, which it removed.
        owner.PropertyChanged += (_, _) => subscription!.Dispose();
        test.Run(() => subscription = list.Subscribe(new Recording<Batch>()));

        var replacing = new Counting([new("b")]);
        test.Run(() => owner.Items = replacing);

        Assert.Equal(0, replacing.Handlers);
        Assert.Equal(1, owner.Handlers);
        Assert.Equal([new Row("b", "")], list.Items);
        test.Finish();
    }

    [Fact]
    public void What_the_row_function_throws_as_a_new_collection_is_mapped_goes_to_the_raiser_as_itself_and_its_items_are_followed()
    {
        using var test = new OahuTestLoop();
        var old = new Counting([new("a")]);
        var owner = new Owner { Items = old };
        var notValid = new ArgumentException("bad item");
        var throws = false;
        var list = OahuKeyedList.FromCollection(owner, nameof(Owner.Items), () => owner.Items, item =>
            throws ? throw notValid : ToRow(item));
        using var subscription = list.Subscribe(new Recording<Batch>());

        var x = new Item("x");
        var replacing = new Counting([x]);
        throws = true;
        Assert.Same(notValid, Record.Exception(() => owner.Items = replacing));
        throws = false;

        Assert.Empty(test.TakeFailures());
        Assert.Equal([new Row("a", "")], list.Items);
        Assert.Equal((0, 1, 1), (old.Handlers, replacing.Handlers, x.Handlers));

        // The next change of the new collection maps it again.
        replacing.Add(new("y"));
        VerifyMatches(list, owner);
        test.RunPosted();
        test.Finish();
    }

    // The handlers' rule for the owner's handler: one its add kept before it threw is removed, and does nothing.
    [Fact]
    public void An_owner_whose_add_keeps_its_handler_and_throws_is_let_go_with_its_collection()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var items = new Counting([a]);
        var owner = new Guarded { Items = items, StoresThenThrows = true };
        var list = owner.List();

        Assert.Throws<CollectionListTests.RefusedException>(() => list.Subscribe(new Recording<Batch>()));
        Assert.Equal((0, 0, 0), (owner.Handlers, items.Handlers, a.Handlers));
        test.RunPosted();
        test.Finish();
    }

    [Fact]
    public void An_owner_whose_remove_throws_keeps_a_handler_that_does_nothing()
    {
        using var test = new OahuTestLoop();
        var owner = new Guarded { Items = new Counting([new Item("a")]) };
        var list = owner.List();
        var subscription = list.Subscribe(new Recording<Batch>());

        // The remove's failure is a fault, as any disconnect's is.
        owner.RemoveThrows = true;
        subscription.Dispose();
        Assert.Equal(1, owner.Handlers);

        // The handler left reads nothing and connects no collection.
        var replacing = new Counting([new Item("b")]);
        owner.Items = replacing;
        owner.Raise();
        Assert.Equal(0, replacing.Handlers);
        Assert.IsType<CollectionListTests.RefusedException>(Assert.Throws<OahuFaultException>(test.Finish).InnerException);
    }

    // raf:44f7bdcdf0: the old collection's remove throws as it is replaced; the remove is tried again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_old_collection_whose_remove_throws_once_is_let_go_at_the_next_event_or_at_disposal(bool nextEvent)
    {
        using var test = new OahuTestLoop();
        var old = new CollectionListTests.Counted<INotifyPropertyChanged>([new Item("o")]) { RemoveFailures = 1 };
        var owner = new AnyOwner { Items = old };
        var list = owner.List();
        var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<CollectionListTests.AnyRow>>>());

        var replacing = new CollectionListTests.Counted<INotifyPropertyChanged>([new Item("a")]);
        Assert.Throws<CollectionListTests.RefusedException>(() => owner.Items = replacing);
        Assert.Equal(1, old.Handlers);

        if (nextEvent)
        {
            owner.Raise(nameof(AnyOwner.Items));
            Assert.Equal((0, 1), (old.Handlers, replacing.Handlers));
            Assert.Equal(["a"], list.Items.Select(row => row.Key));
        }

        subscription.Dispose();
        Assert.Equal((0, 0), (old.Handlers, replacing.Handlers));
        test.RunPosted();
        test.Finish();
    }

    // raf:ff037ae3f1: a new collection's item that loads as it is followed is owed until the rows are the new
    // collection's, then read.
    [Fact]
    public void A_new_collection_whose_last_item_loads_as_it_is_followed_shows_it_loaded()
    {
        using var test = new OahuTestLoop();
        var owner = new AnyOwner { Items = new CollectionListTests.Counted<INotifyPropertyChanged>([new Item("a")]) };
        var list = OahuKeyedList.FromCollection(owner, nameof(AnyOwner.Items), () => owner.Items, item => item switch
        {
            CollectionListTests.Hooked hooked => CollectionListTests.HookedRow(hooked),
            _ => ToRow((Item)item),
        });
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        var x = new CollectionListTests.Hooked("x");
        var y = new CollectionListTests.Hooked("y")
        {
            OnAdd = (item, handler) =>
            {
                item.Text = "loaded";
                handler(item, new PropertyChangedEventArgs(nameof(CollectionListTests.Hooked.Text)));
            },
        };

        test.Run(() => owner.Items = new CollectionListTests.Counted<INotifyPropertyChanged>([x, y]));

        Assert.Equal([new Row("x", "pending"), new Row("y", "loaded")], check.Rows);
        Assert.Equal((1, 1, 1, 1), (x.Handlers, y.Handlers, x.Adds, y.Adds));
        check.VerifyMatchesItems();
        test.Finish();
    }

    // Until the rows are the collection's, at its first mapping, an item's event is owed: here the property gave
    // another collection as the source connected than its read before, and the owner's add raises an item's event.
    [Fact]
    public void An_items_event_before_the_rows_are_its_collections_is_owed_until_they_are()
    {
        using var test = new OahuTestLoop();
        var x = new CollectionListTests.Hooked("x");
        var y = new CollectionListTests.Hooked("y");
        var owner = new Hooking
        {
            Reads = [new List<INotifyPropertyChanged> { new Item("a") }, new List<INotifyPropertyChanged> { x, y }],
            OnAdd = _ =>
            {
                y.Text = "loaded";
                y.Raise();
            },
        };
        var list = OahuKeyedList.FromCollection(owner, "Items", owner.Read, item => item switch
        {
            CollectionListTests.Hooked hooked => CollectionListTests.HookedRow(hooked),
            _ => ToRow((Item)item),
        });

        using var check = OahuKeyedListCheck<Row>.Attach(list);

        Assert.Equal([new Row("x", "pending"), new Row("y", "loaded")], check.Rows);
        check.VerifyMatchesItems();
        test.Finish();
    }

    // raf:cffd85ac3a: an item's add sets the property to another collection while the list switches to its own; the
    // switch ends, the property is read again, and the collection it gives now is followed, the other let go.
    [Fact]
    public void A_property_set_again_from_inside_an_items_add_as_the_list_switches_follows_the_last_collection()
    {
        using var test = new OahuTestLoop();
        var owner = new AnyOwner { Items = new CollectionListTests.Counted<INotifyPropertyChanged>([new Item("a")]) };
        var list = OahuKeyedList.FromCollection(owner, nameof(AnyOwner.Items), () => owner.Items, HookedOrItem);
        var subscription = list.Subscribe(new Recording<Batch>());
        var c = new CollectionListTests.Hooked("c");
        var last = new CollectionListTests.Counted<INotifyPropertyChanged>([c]);
        var b = new CollectionListTests.Hooked("b") { OnAdd = (_, _) => owner.Items = last };
        var first = new CollectionListTests.Counted<INotifyPropertyChanged>([b]);

        test.Run(() => owner.Items = first);

        Assert.Equal([new Row("c", "pending")], list.Items);
        Assert.Equal((0, 0, 1, 1), (first.Handlers, b.Handlers, last.Handlers, c.Handlers));
        subscription.Dispose();
        Assert.Equal((0, 0, 0, 0, 0), (owner.Handlers, first.Handlers, b.Handlers, last.Handlers, c.Handlers));
        test.RunPosted();
        test.Finish();
    }

    // raf:ef0c348bee: an item's add sets the property to another collection as the list connects, at the first
    // subscription or a later one: the owner's handler is on first, so the event is owed, and the last collection followed.
    [Fact]
    public void A_property_set_from_inside_an_items_add_as_the_list_connects_follows_the_last_collection()
    {
        using var test = new OahuTestLoop();
        var owner = new AnyOwner();
        var c = new CollectionListTests.Hooked("c");
        var last = new CollectionListTests.Counted<INotifyPropertyChanged>([c]);
        var b = new CollectionListTests.Hooked("b") { OnAdd = (_, _) => owner.Items = last };
        var first = new CollectionListTests.Counted<INotifyPropertyChanged>([b]);
        var list = OahuKeyedList.FromCollection(owner, nameof(AnyOwner.Items), () => owner.Items, HookedOrItem);

        for (var subscription = 0; subscription < 2; subscription++)
        {
            owner.Items = first;
            using (var check = OahuKeyedListCheck<Row>.Attach(list))
            {
                Assert.Equal([new Row("c", "pending")], check.Rows);
                Assert.Equal((1, 0, 0, 1, 1), (owner.Handlers, first.Handlers, b.Handlers, last.Handlers, c.Handlers));
            }

            Assert.Equal((0, 0, 0, 0, 0), (owner.Handlers, first.Handlers, b.Handlers, last.Handlers, c.Handlers));
        }

        test.RunPosted();
        test.Finish();
    }

    // The collection changed from inside an item's add as the list connects, at the first subscription and a later one,
    // over the collection itself or over a property that holds it: the change is owed, and the collection mapped after.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_collection_changed_from_inside_an_items_add_as_the_list_connects_is_mapped_after_it(bool property)
    {
        using var test = new OahuTestLoop();
        var b = new CollectionListTests.Hooked("b");
        var collection = new CollectionListTests.Counted<INotifyPropertyChanged>([b]);
        var owner = new AnyOwner { Items = collection };
        var list = property
            ? OahuKeyedList.FromCollection(owner, nameof(AnyOwner.Items), () => owner.Items, HookedOrItem)
            : OahuKeyedList.FromCollection(collection, HookedOrItem);

        for (var subscription = 0; subscription < 2; subscription++)
        {
            var extra = new CollectionListTests.Hooked("e" + subscription);
            b.OnAdd = (item, _) =>
            {
                item.OnAdd = null;
                collection.Add(extra);
            };

            using (var check = OahuKeyedListCheck<Row>.Attach(list))
            {
                check.VerifyMatchesItems();
                Assert.Equal(collection.Select(item => HookedOrItem(item)), check.Rows);
                Assert.Equal(1, collection.Handlers);
                Assert.All(collection, item => Assert.Equal(1, ((CollectionListTests.Hooked)item).Handlers));
            }

            Assert.Equal((0, 0), (owner.Handlers, collection.Handlers));
            Assert.All(collection, item => Assert.Equal(0, ((CollectionListTests.Hooked)item).Handlers));
        }

        test.RunPosted();
        test.Finish();
    }

    // raf:8d44d6737d, raf:66d96f3cd8: the last subscription ends from inside an add as the list switches to a new
    // collection, or as it switches again for an owed owner's event: the incoming connection is let go with its
    // handlers, nothing is mapped, and a later subscription adds one set.
    [Theory]
    [InlineData("an item's add")]
    [InlineData("the collection's add")]
    [InlineData("a second switch")]
    public void A_subscription_ended_from_inside_an_add_as_the_list_switches_leaves_no_handler(string where)
    {
        using var test = new OahuTestLoop();
        var owner = new AnyOwner { Items = new CollectionListTests.Counted<INotifyPropertyChanged>([]) };
        var list = OahuKeyedList.FromCollection(owner, nameof(AnyOwner.Items), () => owner.Items, HookedOrItem);
        IDisposable? subscription = list.Subscribe(new Recording<Batch>());
        var b = new CollectionListTests.Hooked("b");
        var c = new CollectionListTests.Hooked("c");
        var incoming = new CollectionListTests.Counted<INotifyPropertyChanged>([b, c]);
        var set = incoming;
        void End(CollectionListTests.Hooked item, PropertyChangedEventHandler _)
        {
            item.OnAdd = null;
            subscription!.Dispose();
        }

        switch (where)
        {
            case "an item's add":
                b.OnAdd = End;
                break;
            case "the collection's add":
                incoming.OnAdd = () =>
                {
                    incoming.OnAdd = null;
                    subscription!.Dispose();
                };
                break;
            default:
                var a = new CollectionListTests.Hooked("a")
                {
                    OnAdd = (item, _) =>
                    {
                        item.OnAdd = null;
                        owner.Items = incoming;
                    },
                };
                set = new CollectionListTests.Counted<INotifyPropertyChanged>([a]);
                c.OnAdd = End;
                break;
        }

        test.Run(() => owner.Items = set);

        Assert.Equal((0, 0, 0, 0, 0), (owner.Handlers, set.Handlers, incoming.Handlers, b.Handlers, c.Handlers));
        using (var check = OahuKeyedListCheck<Row>.Attach(list))
        {
            Assert.Equal((1, 1, 1, 1), (owner.Handlers, incoming.Handlers, b.Handlers, c.Handlers));
            Assert.Equal([new Row("b", "pending"), new Row("c", "pending")], check.Rows);
        }

        Assert.Equal((0, 0, 0, 0, 0), (owner.Handlers, set.Handlers, incoming.Handlers, b.Handlers, c.Handlers));
        test.RunPosted();
        test.Finish();
    }

    // raf:13716207ee: the owner's event for the same collection, raised from an item's add or remove as a change of the
    // collection lets it go or follows it, is owed; the collection is then mapped again, and the change gives way.
    [Theory]
    [InlineData("a remove")]
    [InlineData("a replace")]
    [InlineData("a reset")]
    public void The_owners_event_raised_as_a_change_adds_or_removes_a_handler_maps_the_collection_after_it(string change)
    {
        using var test = new OahuTestLoop();
        var owner = new AnyOwner();
        var a = new CollectionListTests.Hooked("a");
        var b = new CollectionListTests.Hooked("b");
        var c = new CollectionListTests.Hooked("c");
        var collection = new CollectionListTests.Counted<INotifyPropertyChanged>([a, b, c]);
        owner.Items = collection;
        var list = OahuKeyedList.FromCollection(owner, nameof(AnyOwner.Items), () => owner.Items, HookedOrItem);
        var subscription = list.Subscribe(new Recording<Batch>());
        var d = new CollectionListTests.Hooked("d")
        {
            OnAdd = (item, _) =>
            {
                item.Text = "loaded";
                owner.Raise(nameof(AnyOwner.Items));
            },
        };
        b.OnRemove = _ => owner.Raise(change == "a remove" ? null! : nameof(AnyOwner.Items));

        test.Run(() =>
        {
            switch (change)
            {
                case "a remove":
                    collection.RemoveAt(1);
                    break;
                case "a replace":
                    collection[1] = d;
                    break;
                default:
                    collection.ResetTo([a, c, d]);
                    break;
            }
        });

        CollectionListTests.VerifyMatches(list, collection, HookedOrItem);
        Assert.Equal(0, b.Handlers);
        subscription.Dispose();
        Assert.Equal((0, 0, 0, 0, 0), (collection.Handlers, a.Handlers, b.Handlers, c.Handlers, d.Handlers));
        test.RunPosted();
        test.Finish();
    }

    // The owner's event raised from its own add, as the list connects, is answered once the handlers are on.
    [Fact]
    public void The_owners_event_raised_from_its_own_add_as_the_list_connects_follows_the_collection_it_gives()
    {
        using var test = new OahuTestLoop();
        var b = new CollectionListTests.Hooked("b");
        var c = new CollectionListTests.Hooked("c");
        var owner = new Hooking
        {
            Reads =
            [
                new List<INotifyPropertyChanged> { new Item("a") },
                new List<INotifyPropertyChanged> { b },
                new List<INotifyPropertyChanged> { c },
            ],
        };
        owner.OnAddHandler = handler => handler(owner, new PropertyChangedEventArgs("Items"));
        var list = OahuKeyedList.FromCollection(owner, "Items", owner.Read, HookedOrItem);

        using (var check = OahuKeyedListCheck<Row>.Attach(list))
        {
            Assert.Equal([new Row("c", "pending")], check.Rows);
            Assert.Equal((0, 1), (b.Handlers, c.Handlers));
        }

        Assert.Equal((0, 0, 0), (owner.Handlers, b.Handlers, c.Handlers));
        test.RunPosted();
        test.Finish();
    }

    private static Row HookedOrItem(INotifyPropertyChanged item) => item switch
    {
        CollectionListTests.Hooked hooked => CollectionListTests.HookedRow(hooked),
        _ => ToRow((Item)item),
    };

    // An owner whose property gives each collection of Reads in turn, and whose add runs code a test gives it.
    private sealed class Hooking : INotifyPropertyChanged
    {
        private int _reads;

        public required IReadOnlyList<INotifyPropertyChanged>[] Reads { get; init; }

        public Action<PropertyChangedEventHandler>? OnAdd { get; init; }

        public int Handlers { get; private set; }

        // Set after the owner is made, for code that refers to it.
        public Action<PropertyChangedEventHandler>? OnAddHandler { get; set; }

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add
            {
                Handlers++;
                if (value is not null)
                    (OnAdd ?? OnAddHandler)?.Invoke(value);
            }
            remove => Handlers--;
        }

        public IReadOnlyList<INotifyPropertyChanged> Read() => Reads[Math.Min(_reads++, Reads.Length - 1)];
    }

    // raf:c770d173f9: a remove that throws every time goes to the setter once; the next event connects the new
    // collection, and the remove is tried once more at disconnect, where it is a fault.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_old_collection_whose_remove_always_throws_does_not_stop_the_new_one_being_followed(bool item)
    {
        using var test = new OahuTestLoop();
        var refusing = new CollectionListTests.Refusing("r");
        var old = new CollectionListTests.Counted<INotifyPropertyChanged>([refusing]);
        var owner = new AnyOwner { Items = old };
        var list = owner.List();
        var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<CollectionListTests.AnyRow>>>());
        if (item)
            refusing.RemoveThrows = true;
        else
            old.RemoveFailures = int.MaxValue;

        var a = new Item("a");
        var replacing = new CollectionListTests.Counted<INotifyPropertyChanged>([a]);
        Assert.Throws<CollectionListTests.RefusedException>(() => owner.Items = replacing);
        Assert.Equal(["r"], list.Items.Select(row => row.Key));

        owner.Raise(nameof(AnyOwner.Items));
        Assert.Equal((1, 1), (replacing.Handlers, a.Handlers));
        Assert.Equal(["a"], list.Items.Select(row => row.Key));
        replacing.Add(new Item("b"));
        Assert.Equal(["a", "b"], list.Items.Select(row => row.Key));

        var attempts = old.RemoveFailures;
        subscription.Dispose();
        Assert.Equal((0, 0), (replacing.Handlers, a.Handlers));
        if (!item)
            Assert.Equal(attempts - 1, old.RemoveFailures);
        Assert.IsType<CollectionListTests.RefusedException>(Assert.Throws<OahuFaultException>(test.Finish).InnerException);
    }

    // raf:445c05d0e9: a new collection whose add keeps the handler and throws is let go, and changes nothing after.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_new_collection_whose_add_keeps_its_handler_and_throws_changes_no_rows_after(bool removeThrows)
    {
        using var test = new OahuTestLoop();
        var owner = new AnyOwner { Items = new CollectionListTests.Counted<INotifyPropertyChanged>([new Item("o")]) };
        var list = owner.List();
        using var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<CollectionListTests.AnyRow>>>());

        var failing = new CollectionListTests.Counted<INotifyPropertyChanged>([new Item("f")])
        {
            StoresThenThrows = true,
            RemoveFailures = removeThrows ? 1 : 0,
        };
        Assert.Throws<CollectionListTests.RefusedException>(() => owner.Items = failing);
        Assert.Equal(removeThrows ? 1 : 0, failing.Handlers);

        failing.StoresThenThrows = false;
        var valid = new CollectionListTests.Counted<INotifyPropertyChanged>([new Item("c")]);
        owner.Items = valid;
        Assert.Equal(["c"], list.Items.Select(row => row.Key));

        // A handler left on the failed collection does nothing: the rows stay those of the valid one.
        var d = new Item("d");
        failing.Add(d);
        Assert.Equal(["c"], list.Items.Select(row => row.Key));
        Assert.Equal(0, d.Handlers);
        test.RunPosted();
        test.Finish();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_new_collection_whose_item_refuses_its_handler_is_let_go_and_tried_again_at_the_next_event(bool strict)
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var refusing = new CollectionListTests.Refusing("r") { Throws = true };
        var old = new CollectionListTests.Counted<INotifyPropertyChanged>([new Item("o")]) { Strict = strict };
        var owner = new AnyOwner { Items = old };
        var list = owner.List();
        using var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<CollectionListTests.AnyRow>>>());

        var replacing = new CollectionListTests.Counted<INotifyPropertyChanged>([a, refusing]);
        Assert.Throws<CollectionListTests.RefusedException>(() => owner.Items = replacing);

        Assert.Equal((0, 0, 0, 0), (old.Handlers, replacing.Handlers, a.Handlers, refusing.Handlers));
        Assert.Equal(["o"], list.Items.Select(row => row.Key));

        // The old collection's handler was removed once, when it was let go: trying again does not remove it again.
        refusing.Throws = false;
        owner.Raise(nameof(AnyOwner.Items));
        Assert.Equal(0, old.Handlers);
        Assert.Equal((1, 1, 1), (replacing.Handlers, a.Handlers, refusing.Handlers));
        Assert.Equal(["a", "r"], list.Items.Select(row => row.Key));
        test.RunPosted();
        test.Finish();
    }

    [Fact]
    public void A_collection_whose_item_refuses_its_handler_as_it_connects_leaves_nothing_connected()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var refusing = new CollectionListTests.Refusing("r") { Throws = true };
        var items = new CollectionListTests.Counted<INotifyPropertyChanged>([a, refusing]);
        var owner = new AnyOwner { Items = items };
        var list = owner.List();

        Assert.Throws<CollectionListTests.RefusedException>(
            () => list.Subscribe(new Recording<IReadOnlyList<ListOp<CollectionListTests.AnyRow>>>()));

        Assert.Equal((0, 0, 0, 0), (owner.Handlers, items.Handlers, a.Handlers, refusing.Handlers));
        test.Finish();
    }

    [Fact]
    public void An_item_change_of_a_collection_that_does_not_notify_does_not_show_an_item_added_in_place()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var loaded = new List<Item> { a };
        var owner = new Owner { Items = loaded };
        var list = owner.List();
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        loaded.Add(new("b"));
        test.Run(() => a.Text = "A2");

        Assert.Equal([new Row("a", "A2")], list.Items);
        check.VerifyMatchesItems();
        test.Finish();
    }

    [Fact]
    public void The_same_collection_that_does_not_notify_raised_again_is_copied_again_and_its_new_items_are_followed()
    {
        using var test = new OahuTestLoop();
        var b = new Item("b");
        var loaded = new List<Item> { new("a") };
        var owner = new Owner { Items = loaded };
        var list = owner.List();
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        loaded.Add(b);
        test.Run(() => owner.Raise(nameof(Owner.Items)));
        VerifyMatches(list, owner);
        test.Run(() => b.Text = "B2");

        Assert.Equal(new Row("b", "B2"), list.Items[1]);
        Assert.Equal(1, b.Handlers);
        VerifyMatches(list, owner, check);
        test.Finish();
    }

    [Fact]
    public void An_item_removed_in_place_from_a_collection_that_does_not_notify_is_followed_until_the_property_is_raised()
    {
        using var test = new OahuTestLoop();
        var b = new Item("b");
        var loaded = new List<Item> { new("a"), b };
        var owner = new Owner { Items = loaded };
        var list = owner.List();
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        // Removed in place: still in the copy, so still followed and mapped from it.
        loaded.Remove(b);
        test.Run(() => b.Text = "B2");
        Assert.Equal([new Row("a", ""), new Row("b", "B2")], list.Items);
        Assert.Equal(1, b.Handlers);

        // Raised with the same collection: copied again, and the removed item let go.
        test.Run(() => owner.Raise(nameof(Owner.Items)));
        VerifyMatches(list, owner);
        Assert.Equal(0, b.Handlers);
        VerifyMatches(list, owner, check);
        test.Finish();
    }

    [Fact]
    public void A_collection_replaced_from_inside_its_own_change_changes_nothing_through_the_old_connection()
    {
        using var test = new OahuTestLoop();
        var old = new Counting([new("a")]);
        var owner = new Owner { Items = old };
        var list = owner.List();
        var replacing = new Counting([new("b")]);
        // Added before the list's own handler: it replaces the property as the old collection tells of an append.
        old.CollectionChanged += (_, _) => owner.Items = replacing;
        using var subscription = list.Subscribe(new Recording<Batch>());

        var c = new Item("c");
        test.Run(() => old.Add(c));

        VerifyMatches(list, owner);
        Assert.Equal(0, c.Handlers);
        Assert.Equal((1, 1), (old.Handlers, replacing.Handlers));
        test.Finish();
    }

    [Fact]
    public void An_owner_that_refuses_its_handler_as_the_list_connects_leaves_nothing_on_the_collection_or_its_items()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var items = new Counting([a]);
        var owner = new Guarded { Items = items, AddThrows = true };
        var list = owner.List();

        Assert.Throws<CollectionListTests.RefusedException>(() => list.Subscribe(new Recording<Batch>()));

        Assert.Equal((0, 0), (items.Handlers, a.Handlers));
        test.Finish();
    }

    [Fact]
    public void An_owner_whose_handler_cannot_be_removed_still_lets_go_of_the_collection_and_its_items()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var items = new Counting([a]);
        var owner = new Guarded { Items = items };
        var list = owner.List();
        var subscription = list.Subscribe(new Recording<Batch>());

        owner.RemoveThrows = true;
        subscription.Dispose();

        Assert.Equal((0, 0), (items.Handlers, a.Handlers));

        // What the remove threw is a fault of the loop, as for any disposal of a connection that throws.
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    [Fact]
    public void An_item_whose_handler_cannot_be_removed_does_not_keep_the_others_followed()
    {
        using var test = new OahuTestLoop();
        var refusing = new CollectionListTests.Refusing("r");
        var b = new Item("b");
        var items = new CollectionListTests.Counted<INotifyPropertyChanged>([refusing, b]);
        var owner = new AnyOwner { Items = items };
        var list = owner.List();
        var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<CollectionListTests.AnyRow>>>());

        refusing.RemoveThrows = true;
        subscription.Dispose();

        Assert.Equal((0, 0, 0), (owner.Handlers, items.Handlers, b.Handlers));
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    [Fact]
    public void A_move_after_an_earlier_handler_raised_the_owner_for_the_same_collection_is_applied_once()
    {
        using var test = new OahuTestLoop();
        var items = new Counting([new("a"), new("b"), new("c")]);
        var owner = new Owner { Items = items };
        // Added before the list's handler: the owner's event resyncs the rows before the move reaches the list.
        items.CollectionChanged += (_, _) => owner.Raise(nameof(Owner.Items));
        var list = owner.List();
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() => items.Move(0, 2));

        Assert.Equal(["b", "c", "a"], list.Items.Select(row => row.Key));
        VerifyMatches(list, owner, check);
        test.Finish();
    }

    [Fact]
    public void A_replace_after_an_earlier_handler_raised_the_owner_follows_the_new_item_once()
    {
        using var test = new OahuTestLoop();
        var a = new Item("a");
        var b = new Item("b");
        var items = new Counting([a]);
        var owner = new Owner { Items = items };
        // Added before the list's handler, and raises the owner's event on a Replace only.
        items.CollectionChanged += (_, change) =>
        {
            if (change.Action == NotifyCollectionChangedAction.Replace)
                owner.Raise(nameof(Owner.Items));
        };
        var list = owner.List();
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        test.Run(() => items[0] = b);
        VerifyMatches(list, owner, check);
        Assert.Equal((0, 1), (a.Handlers, b.Handlers));

        test.Run(() => items.RemoveAt(0));
        VerifyMatches(list, owner, check);
        Assert.Empty(list.Items);
        Assert.Equal(0, b.Handlers);
        test.Finish();
    }

    [Theory]
    [InlineData("an add")]
    [InlineData("an item's change")]
    [InlineData("the property raised with the same collection")]
    public void A_collection_replaced_by_the_row_function_as_it_maps_changes_nothing_through_the_old_connection(
        string change)
    {
        using var test = new OahuTestLoop();
        var x = new Item("x");
        var old = new Counting(change == "an add" ? [new("a")] : [new("a"), x]);
        var replacing = new Counting([new("r")]);
        var owner = new Owner { Items = old };
        var armed = false;
        // Not a row function that only reads: mapping x replaces the property, which disposes the old connection.
        var list = OahuKeyedList.FromCollection(owner, nameof(Owner.Items), () => owner.Items, item =>
        {
            if (armed && ReferenceEquals(item, x))
            {
                armed = false;
                owner.Items = replacing;
            }

            return ToRow(item);
        });
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        armed = true;
        test.Run(() =>
        {
            switch (change)
            {
                case "an add":
                    old.Add(x);
                    break;
                case "an item's change":
                    x.Text = "X2";
                    break;
                default:
                    owner.Raise(nameof(Owner.Items));
                    break;
            }
        });

        Assert.False(armed);
        Assert.Equal(["r"], list.Items.Select(row => row.Key));
        VerifyMatches(list, owner, check);
        Assert.Equal((0, 0, 1), (x.Handlers, old.Handlers, replacing.Handlers));
        test.Finish();
    }

    private static void VerifyMatches(KeyedListSource<Row> list, Owner owner, OahuKeyedListCheck<Row>? check = null) =>
        CollectionListTests.VerifyMatches(list, owner.Items ?? [], check);

    private static Row ToRow(Item item) => new(item.Key, item.Text);

    // A view model whose PropertyChanged can refuse to add or remove a handler.
    private sealed class Guarded : INotifyPropertyChanged
    {
        private PropertyChangedEventHandler? _handlers;

        public IReadOnlyList<Item>? Items { get; set; }

        public bool AddThrows { get; set; }

        public bool RemoveThrows { get; set; }

        // The add keeps the handler and then throws.
        public bool StoresThenThrows { get; set; }

        public int Handlers => _handlers?.GetInvocationList().Length ?? 0;

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add
            {
                if (AddThrows)
                    throw new CollectionListTests.RefusedException();
                _handlers += value;
                if (StoresThenThrows)
                    throw new CollectionListTests.RefusedException();
            }
            remove
            {
                if (RemoveThrows)
                    throw new CollectionListTests.RefusedException();
                _handlers -= value;
            }
        }

        public KeyedListSource<Row> List() => OahuKeyedList.FromCollection(this, nameof(Items), () => Items, ToRow);

        public void Raise() => _handlers?.Invoke(this, new PropertyChangedEventArgs(nameof(Items)));
    }

    // A view model whose Items property holds items of any kind that tells of its changes.
    private sealed class AnyOwner : INotifyPropertyChanged
    {
        private IReadOnlyList<INotifyPropertyChanged>? _items;

        public event PropertyChangedEventHandler? PropertyChanged;

        public int Handlers => PropertyChanged?.GetInvocationList().Length ?? 0;

        public IReadOnlyList<INotifyPropertyChanged>? Items
        {
            get => _items;
            set
            {
                _items = value;
                Raise(nameof(Items));
            }
        }

        public KeyedListSource<CollectionListTests.AnyRow> List() =>
            OahuKeyedList.FromCollection(this, nameof(Items), () => _items, CollectionListTests.ToAnyRow);

        public void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    // A view model whose Items property it replaces whole.
    private sealed class Owner : INotifyPropertyChanged
    {
        private IReadOnlyList<Item>? _items;

        public event PropertyChangedEventHandler? PropertyChanged;

        public int Handlers => PropertyChanged?.GetInvocationList().Length ?? 0;

        public int Reads { get; private set; }

        public IReadOnlyList<Item>? Items
        {
            get => _items;
            set
            {
                _items = value;
                Raise(nameof(Items));
            }
        }

        public KeyedListSource<Row> List() => OahuKeyedList.FromCollection(this, nameof(Items), Read, ToRow);

        public void SetSilently(IReadOnlyList<Item>? items) => _items = items;

        public void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        private IReadOnlyList<Item>? Read()
        {
            Reads++;
            return _items;
        }
    }

    // An observable collection that says how many handlers it has.
    private sealed class Counting(IEnumerable<Item> items) : ObservableCollection<Item>(items)
    {
        public int Handlers => Adds - Removes;

        public int Adds { get; private set; }

        public int Removes { get; private set; }

        public override event NotifyCollectionChangedEventHandler? CollectionChanged
        {
            add
            {
                base.CollectionChanged += value;
                Adds++;
            }
            remove
            {
                base.CollectionChanged -= value;
                Removes++;
            }
        }
    }
}

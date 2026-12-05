using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AdamE.Oahu.Tests.Loop;
using Xunit;
using Batch = System.Collections.Generic.IReadOnlyList<AdamE.Oahu.ListOp<AdamE.Oahu.Tests.Sources.KeyedListSourceTests.Row>>;
using Op = AdamE.Oahu.ListOp<AdamE.Oahu.Tests.Sources.KeyedListSourceTests.Row>;

namespace AdamE.Oahu.Tests.Sources;

public sealed class KeyedListSourceTests
{
    private static readonly Row A = new("a", "A");
    private static readonly Row B = new("b", "B");
    private static readonly Row C = new("c", "C");
    private static readonly Row D = new("d", "D");

    [Fact]
    public void A_new_observer_of_an_empty_list_receives_one_clear()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var observer = new RecordingObserver<Batch>();

        using var subscription = source.Subscribe(observer);

        Assert.Equal([new Op.Clear()], Assert.Single(observer.Values));
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_new_observer_receives_the_rows_as_a_clear_and_an_insert_of_each()
    {
        using var host = new LoopHarness();
        var source = Filled(A, B, C);
        var observer = new RecordingObserver<Batch>();

        using var subscription = source.Subscribe(observer);

        Assert.Equal(
            [new Op.Clear(), new Op.Insert(0, A), new Op.Insert(1, B), new Op.Insert(2, C)],
            Assert.Single(observer.Values));
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_batch_changes_Items_at_once_and_reaches_observers_in_a_later_turn()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);

        source.Apply([new Op.Insert(0, A), new Op.Insert(1, B)]);

        Assert.Equal([A, B], source.Items);
        Assert.Single(observer.Values);
        host.Dispatcher.RunPosted();
        Assert.Equal(2, observer.Values.Count);
        Assert.Equal([new Op.Insert(0, A), new Op.Insert(1, B)], observer.Values[1]);
        Assert.Equal(0, observer.Completions);
        Assert.Equal(0, observer.Errors);
    }

    [Fact]
    public void Several_batches_before_a_turn_arrive_as_one_batch_in_order()
    {
        using var host = new LoopHarness();
        var source = Filled(A, B, C);
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        var done = A with { Text = "Done" };

        source.Apply([new Op.Replace(0, done)]);
        source.Apply([new Op.Move(2, 0)]);
        source.Apply([new Op.Insert(3, D)]);

        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal([new Op.Replace(0, done), new Op.Move(2, 0), new Op.Insert(3, D)], observer.Values[1]);
        Assert.Equal([C, done, B, D], source.Items);
        Assert.Equal(source.Items, Held(observer));
    }

    [Fact]
    public void A_move_removes_the_row_then_inserts_it_at_its_new_index()
    {
        var later = Filled(A, B, C, D);
        var earlier = Filled(A, B, C, D);

        later.Apply([new Op.Move(0, 2)]);
        earlier.Apply([new Op.Move(2, 0)]);

        Assert.Equal([B, C, A, D], later.Items);
        Assert.Equal([C, A, B, D], earlier.Items);
    }

    [Fact]
    public void A_list_that_Items_returned_never_changes()
    {
        var source = Filled(A, B);
        var before = source.Items;

        source.Apply([new Op.Remove(0), new Op.Insert(1, C)]);

        Assert.Equal([A, B], before);
        Assert.Equal([B, C], source.Items);
    }

    [Fact]
    public void Changing_the_batch_after_it_was_applied_changes_nothing_delivered()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        var batch = new List<Op> { new Op.Insert(0, A) };

        source.Apply(batch);
        batch[0] = new Op.Insert(0, B);
        host.Dispatcher.RunPosted();

        Assert.Equal([new Op.Insert(0, A)], observer.Values[1]);
    }

    [Fact]
    public void Apply_copies_an_immutable_array_backed_by_caller_owned_storage()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        Op[] operations = [new Op.Insert(0, A)];

        source.Apply(ImmutableCollectionsMarshal.AsImmutableArray(operations));
        operations[0] = new Op.Insert(0, B);
        host.Dispatcher.RunPosted();

        var delivered = observer.Values[1];
        Assert.Equal([new Op.Insert(0, A)], delivered);
        Assert.Equal(source.Items, Held(observer));
        operations[0] = new Op.Clear();
        Assert.Equal([new Op.Insert(0, A)], delivered);
    }

    [Fact]
    public void A_batch_with_no_operations_changes_and_queues_nothing()
    {
        using var host = new LoopHarness();
        var source = Filled(A);
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        var before = source.Items;

        source.Apply([]);

        Assert.Same(before, source.Items);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_move_to_its_own_index_and_a_replace_with_an_equal_row_are_still_delivered()
    {
        using var host = new LoopHarness();
        var source = Filled(A, B);
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);

        source.Apply([new Op.Move(1, 1), new Op.Replace(0, new Row("a", "A"))]);
        host.Dispatcher.RunPosted();

        Assert.Equal([new Op.Move(1, 1), new Op.Replace(0, A)], observer.Values[1]);
    }

    [Fact]
    public void A_key_can_be_used_again_once_its_row_is_removed_also_in_the_same_batch()
    {
        var source = Filled(A, B);
        var again = new Row("a", "Again");

        source.Apply([new Op.Remove(0), new Op.Insert(1, again)]);
        source.Apply([new Op.Clear(), new Op.Insert(0, B), new Op.Insert(0, A)]);

        Assert.Equal([A, B], source.Items);
    }

    public static TheoryData<string, Op?[]> InvalidBatches() => new()
    {
        { "insert before the start", [new Op.Insert(-1, C)] },
        { "insert past the end", [new Op.Insert(3, C)] },
        { "insert of a key the list has", [new Op.Insert(0, new Row("b", "Other"))] },
        { "insert of a key an earlier operation inserted", [new Op.Insert(0, C), new Op.Insert(0, C)] },
        { "insert of a null row", [new Op.Insert(0, null!)] },
        { "insert of a row with a null key", [new Op.Insert(0, new Row(null!, "No key"))] },
        { "insert of a key with U+0000", [new Op.Insert(0, new Row("k\0", "Nul"))] },
        { "insert of a key with a lone surrogate", [new Op.Insert(0, new Row("k\uD800", "Lone"))] },
        { "remove at the count", [new Op.Remove(2)] },
        { "remove before the start", [new Op.Remove(-1)] },
        { "move from the count", [new Op.Move(2, 0)] },
        { "move to the count", [new Op.Move(0, 2)] },
        { "replace at the count", [new Op.Replace(2, A)] },
        { "replace that changes the key", [new Op.Replace(0, B)] },
        { "replace with a null row", [new Op.Replace(0, null!)] },
        { "a null operation", [null] },
        { "a valid operation before one that is not", [new Op.Insert(2, C), new Op.Remove(3)] },
        { "an index valid only before an earlier operation", [new Op.Clear(), new Op.Remove(0)] },
    };

    [Theory]
    [MemberData(nameof(InvalidBatches))]
    public void A_batch_that_is_not_valid_throws_to_the_caller_and_changes_and_queues_nothing(string what, Op?[] batch)
    {
        using var host = new LoopHarness();
        var source = Filled(A, B);
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        var before = source.Items;

        var thrown = Assert.Throws<ArgumentException>(() => source.Apply(batch!));

        Assert.True(thrown.ParamName == "batch", what);
        Assert.Same(before, source.Items);
        Assert.Equal(0, source.IndexOf("a"));
        Assert.Equal(-1, source.IndexOf("c"));
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false, "the index -1 is not from 0 to 1")]
    [InlineData(true, "the index is -1, and the list has no rows")]
    public void A_negative_index_is_written_the_same_whatever_the_culture_of_the_thread(bool empty, string expected)
    {
        using var host = new LoopHarness();
        var source = empty ? new KeyedListSource<Row>() : Filled(A, B);

        // A negative number is written with the sign of a culture, and the culture is the app's.
        var thrown = Hosting.UnreadableCulture.Run(() => source.Apply([new Op.Remove(-1)]));

        Assert.Equal(
            $"The operation at position 0 of the batch is not valid: {expected}. Nothing was changed. (Parameter 'batch')",
            Assert.IsType<ArgumentException>(thrown).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_operation_overflow_preserves_rows_and_previously_queued_operations(bool reconcile)
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        source.Apply([new Op.Insert(0, A)]);
        var before = source.Items;

        // Simulate the full queue for its overflow guard without allocating billions of operations.
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var pending = typeof(KeyedListSource<Row>).GetField("_pending", fields)!.GetValue(source);
        var lastEnd = typeof(PendingListOperations<Op>).GetField("_lastEnd", fields)!;
        lastEnd.SetValue(pending, int.MaxValue);
        try
        {
            Assert.Throws<OverflowException>(() =>
            {
                if (reconcile)
                    source.Reconcile([A, B]);
                else
                    source.Apply([new Op.Insert(1, B)]);
            });
            Assert.Equal(int.MaxValue, source.PendingCount);
        }
        finally
        {
            lastEnd.SetValue(pending, 1);
        }

        Assert.Same(before, source.Items);
        Assert.Equal(-1, source.IndexOf("b"));
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal([new Op.Insert(0, A)], observer.Values[1]);

        source.Apply([new Op.Insert(1, B)]);
        host.Dispatcher.RunPosted();
        Assert.Equal([new Op.Insert(1, B)], observer.Values[2]);
        Assert.Equal([A, B], source.Items);
    }

    [Fact]
    public void Pending_operation_overflow_does_not_spend_the_turn_allowance()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        var operations = Enumerable.Repeat<Op>(new Op.Clear(), 1_000_000).ToArray();
        operations[^1] = new Op.Insert(0, C);

        host.Loop.Enqueue(new LoggingEntry("apply", [], () =>
        {
            // Simulate the full storage boundary, then restore the one operation pending before the turn.
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            var pending = typeof(KeyedListSource<Row>).GetField("_pending", fields)!.GetValue(source);
            var lastEnd = typeof(PendingListOperations<Op>).GetField("_lastEnd", fields)!;
            lastEnd.SetValue(pending, int.MaxValue);
            try
            {
                Assert.Throws<OverflowException>(() => source.Apply([new Op.Insert(1, B)]));
            }
            finally
            {
                lastEnd.SetValue(pending, 1);
            }

            source.Apply(operations);
        }));
        source.Apply([new Op.Insert(0, A)]);
        host.Dispatcher.RunPosted();

        Assert.Empty(host.Sink.Faults);
        Assert.Equal([C], source.Items);
        Assert.Equal(2, observer.Values.Count);
        var delivered = observer.Values[1];
        Assert.Equal(operations.Length + 1, delivered.Count);
        Assert.Equal(new Op.Insert(0, A), delivered[0]);
        Assert.Same(operations[^1], delivered[^1]);
    }

    [Fact]
    public void A_refused_key_shows_its_code_units_in_the_source_error()
    {
        var source = new KeyedListSource<Row>();

        var error = Assert.Throws<ArgumentException>(() =>
            source.Apply([new Op.Insert(0, new Row("ab\u3164\uFE0F\0", "Invalid key"))]));

        Assert.Contains("the row's key \"ab\\u3164\\uFE0F\\u0000\" has U+0000 or a lone surrogate at index 4",
            error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_null_batch_throws()
    {
        var source = new KeyedListSource<Row>();

        Assert.Throws<ArgumentNullException>(() => source.Apply(null!));
    }

    [Fact]
    public void IndexOf_gives_the_index_of_the_row_with_the_key_or_minus_one()
    {
        var source = Filled(A, B, C);

        source.Apply([new Op.Move(0, 2)]);

        Assert.Equal(2, source.IndexOf("a"));
        Assert.Equal(0, source.IndexOf("b"));
        Assert.Equal(-1, source.IndexOf("A"));
        Assert.Throws<ArgumentNullException>(() => source.IndexOf(null!));
    }

    [Fact]
    public void An_observer_that_subscribes_before_the_turn_receives_pending_operations_only_in_its_rows()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var early = new RecordingObserver<Batch>();
        using var earlySubscription = source.Subscribe(early);
        source.Apply([new Op.Insert(0, A)]);
        var late = new RecordingObserver<Batch>();

        using var lateSubscription = source.Subscribe(late);
        source.Apply([new Op.Insert(1, B)]);
        host.Dispatcher.RunPosted();

        Assert.Equal([new Op.Insert(0, A), new Op.Insert(1, B)], early.Values[1]);
        Assert.Equal([new Op.Clear(), new Op.Insert(0, A)], late.Values[0]);
        Assert.Equal([new Op.Insert(1, B)], late.Values[1]);
        Assert.Equal([A, B], Held(early));
        Assert.Equal([A, B], Held(late));
    }

    [Fact]
    public void A_batch_applied_by_an_observer_during_a_delivery_reaches_each_observer_once_in_the_same_turn()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var second = new RecordingObserver<Batch>();
        var first = new RecordingObserver<Batch>(then: batch =>
        {
            if (batch is [Op.Insert { Item.Key: "a" }])
                source.Apply([new Op.Insert(1, B)]);
        });
        using var firstSubscription = source.Subscribe(first);
        using var secondSubscription = source.Subscribe(second);

        source.Apply([new Op.Insert(0, A)]);
        host.Dispatcher.RunPosted();

        // The observer that applied it had its batch already, so it receives another, later in the turn. The one
        // after it had received nothing yet, so it receives both operations as one batch.
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(3, first.Values.Count);
        Assert.Equal([new Op.Insert(0, A)], first.Values[1]);
        Assert.Equal([new Op.Insert(1, B)], first.Values[2]);
        Assert.Equal(2, second.Values.Count);
        Assert.Equal([new Op.Insert(0, A), new Op.Insert(1, B)], second.Values[1]);
        Assert.Equal([A, B], Held(first));
        Assert.Equal([A, B], Held(second));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_batch_of_more_than_a_million_operations_queued_outside_delivery_is_delivered_in_full(bool post)
    {
        using var host = new LoopHarness();
        var source = Filled(A);
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        var batch = Enumerable.Repeat<Op>(new Op.Clear(), 1_000_001).ToArray();
        batch[^1] = new Op.Insert(0, B);

        if (post)
            OtherThread.Run(() => host.Loop.Post(() => source.Apply(batch)));
        else
            source.Apply(batch);
        host.Dispatcher.RunPosted();

        Assert.Equal(2, observer.Values.Count);
        var delivered = observer.Values[1];
        Assert.Equal(batch.Length, delivered.Count);
        Assert.Same(batch[0], delivered[0]);
        Assert.Same(batch[^1], delivered[^1]);
        Assert.Equal([B], source.Items);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_turn_can_queue_one_million_keyed_list_operations_and_the_next_turn_has_a_fresh_allowance()
    {
        using var host = new LoopHarness();
        var first = new KeyedListSource<Row>();
        var second = new KeyedListSource<Row>();
        var firstObserver = new RecordingObserver<Batch>();
        var secondObserver = new RecordingObserver<Batch>();
        using var firstSubscription = first.Subscribe(firstObserver);
        using var secondSubscription = second.Subscribe(secondObserver);
        var clears = Enumerable.Repeat<Op>(new Op.Clear(), 999_999).ToArray();
        var trigger = new StateSource<int>(0);
        using var triggerSubscription = trigger.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value == 1)
            {
                first.Apply(clears);
                second.Reconcile([A]);
            }
            else if (value == 2)
            {
                second.Apply([new Op.Remove(0)]);
            }
        }));

        trigger.Set(1);
        host.Dispatcher.RunPosted();

        Assert.Equal(clears.Length, firstObserver.Values[1].Count);
        Assert.Equal([new Op.Insert(0, A)], secondObserver.Values[1]);

        trigger.Set(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([new Op.Remove(0)], secondObserver.Values[2]);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Operations_queued_during_a_posted_replay_count_in_the_following_drain()
    {
        using var host = new LoopHarness();
        var first = new KeyedListSource<Row>();
        var second = new KeyedListSource<Row>();
        var firstObserver = new RecordingObserver<Batch>();
        var secondObserver = new RecordingObserver<Batch>();
        using var firstSubscription = first.Subscribe(firstObserver);
        using var secondSubscription = second.Subscribe(secondObserver);
        var clears = Enumerable.Repeat<Op>(new Op.Clear(), 999_999).ToArray();
        var trigger = new StateSource<int>(0);
        using var triggerSubscription = trigger.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value == 1)
                second.Apply([new Op.Remove(0)]);
        }));

        host.Loop.Post(() =>
        {
            using var replay = trigger.Subscribe(new RecordingObserver<int>(then: _ =>
            {
                using var nested = second.Subscribe(new RecordingObserver<Batch>(then: _ =>
                    first.Apply([new Op.Clear()])));
                first.Apply(clears);
            }));

            second.Apply([new Op.Insert(0, B)]);
            trigger.Set(1);
        });
        host.Dispatcher.RunNext();

        Assert.Equal(1_000_000, firstObserver.Values[1].Count);
        Assert.Equal([new Op.Insert(0, B)], secondObserver.Values[1]);
        Assert.Equal(2, secondObserver.Values.Count);
        Assert.Empty(second.Items);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("1,000,000 keyed-list operations", fault.Message);
        Assert.Same(fault, host.Sink.TakeEnd());
    }

    [Fact]
    public void Feedback_that_exceeds_the_shared_operation_limit_commits_the_rows_and_stops_delivery()
    {
        using var host = new LoopHarness();
        var source = Filled(A);
        var other = new KeyedListSource<Row>();
        var otherObserver = new RecordingObserver<Batch>();
        using var otherSubscription = other.Subscribe(otherObserver);
        var clears = Enumerable.Repeat<Op>(new Op.Clear(), 999_997).ToArray();
        using var first = source.Subscribe(new RecordingObserver<Batch>(then: batch =>
        {
            if (batch is [Op.Clear])
            {
                other.Apply(clears);
                source.Apply(batch);
            }
        }));
        using var second = source.Subscribe(new RecordingObserver<Batch>(then: batch =>
        {
            // The first observer's echo is already in this batch. These three operations would put the
            // turn one over the limit. The insert makes the overflowing batch's change to Items visible.
            if (batch is [Op.Clear, Op.Clear])
                source.Apply([.. batch, new Op.Insert(0, B)]);
        }));
        var last = new RecordingObserver<Batch>();
        using var lastSubscription = source.Subscribe(last);

        source.Apply([new Op.Clear()]);
        host.Dispatcher.RunNext();

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("1,000,000 keyed-list operations", fault.Message);
        Assert.Equal([B], source.Items);
        Assert.Single(last.Values);
        Assert.Single(otherObserver.Values);
        Assert.Equal(0, source.PendingCount);
        Assert.Equal(0, other.PendingCount);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Same(fault, host.Sink.TakeEnd());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Exceeding_the_operation_limit_in_another_source_stops_its_observers_and_in_turn_replay(bool useEvents)
    {
        using var host = new LoopHarness();
        var list = Filled(A);
        using var listSubscription = list.Subscribe(new CountingObserver<Batch>());
        var replayRows = Filled([.. Enumerable.Range(0, 4096).Select(i => new Row($"row{i}", ""))]);
        var duringTurn = new RecordingObserver<Batch>();
        IDisposable? duringSubscription = null;
        long subscribeBytes = -1;
        var pendingAfterOverflow = -1;
        var state = new StateSource<int>(0);
        var events = new EventSource<int>();
        IObservable<int> trigger = useEvents ? events : state;
        using var first = trigger.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value == 1)
            {
                list.Apply(Enumerable.Repeat<Op>(new Op.Clear(), 1_000_001).ToArray());
                pendingAfterOverflow = list.PendingCount;
                var before = GC.GetAllocatedBytesForCurrentThread();
                duringSubscription = replayRows.Subscribe(duringTurn);
                subscribeBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }));
        var last = new RecordingObserver<int>();
        using var lastSubscription = trigger.Subscribe(last);

        if (useEvents)
            events.Publish(1);
        else
            state.Set(1);
        host.Dispatcher.RunNext();

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("1,000,000 keyed-list operations", fault.Message);
        Assert.DoesNotContain(1, last.Values);
        Assert.Empty(duringTurn.Values);
        // The subscription can allocate, but even the replay's array of references alone would exceed this bound.
        Assert.InRange(subscribeBytes, 0, (replayRows.Items.Count * IntPtr.Size) - 1);
        Assert.Equal(1, replayRows.ObserverCount);
        duringSubscription!.Dispose();
        Assert.Equal(0, replayRows.ObserverCount);
        Assert.Equal(0, pendingAfterOverflow);
        Assert.Empty(list.Items);
        var afterTurn = new RecordingObserver<Batch>();
        using var afterSubscription = list.Subscribe(afterTurn);
        Assert.Equal([new Op.Clear()], Assert.Single(afterTurn.Values));
    }

    [Fact]
    public void Observers_owed_the_same_operations_share_one_batch()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var first = new RecordingObserver<Batch>();
        var second = new RecordingObserver<Batch>();
        using var firstSubscription = source.Subscribe(first);
        using var secondSubscription = source.Subscribe(second);

        source.Apply([new Op.Insert(0, A)]);
        host.Dispatcher.RunPosted();

        Assert.Same(first.Values[1], second.Values[1]);
    }

    [Theory]
    [InlineData(255, 1)]   // The final slot in a full page.
    [InlineData(3, 1)]     // One slot with earlier and later rows in the same page.
    [InlineData(0, 260)]   // A full first page and a partial last page with a later row.
    [InlineData(255, 261)] // Two partial boundary pages with a full page between them.
    public void A_retained_batch_releases_rows_from_operations_outside_its_range(int replacedRows, int clears)
    {
        var (batch, rows) = RetainClearBatch(replacedRows, clears);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.DoesNotContain(rows, row => row.IsAlive);
        Assert.Equal(Enumerable.Repeat<Op>(new Op.Clear(), clears), batch);
    }

    [Fact]
    public void Overlapping_batches_keep_their_operations_without_copying_a_long_prefix_for_each_observer()
    {
        using var host = new LoopHarness();
        var source = Filled(A);
        var prefix = Enumerable.Repeat<Op>(new Op.Move(0, 0), 8_192).ToArray();
        var edits = Enumerable.Range(0, 32).Select(i => (Op)new Op.Replace(0, A with { Text = $"Edit {i}" })).ToArray();
        var observers = new List<RecordingObserver<Batch>>();
        foreach (var edit in edits)
        {
            var observer = new RecordingObserver<Batch>(then: batch =>
            {
                if (batch[0] is Op.Move)
                    source.Apply([edit]);
            });
            source.Subscribe(observer);
            observers.Add(observer);
        }

        source.Apply(prefix);
        var late = new RecordingObserver<Batch>();
        using var lateSubscription = source.Subscribe(late);
        var before = GC.GetAllocatedBytesForCurrentThread();
        host.Dispatcher.RunPosted();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Allow room for queue growth, the callback edits and runtime bookkeeping. Copying the prefix for every
        // editing observer alone would cost 32 times its size.
        Assert.True(allocated < 8L * prefix.Length * IntPtr.Size, $"The delivery turn allocated {allocated} bytes.");
        Assert.Equal(0, source.PendingCount);

        // Check the retained batches only after a later turn has reused the source's queue.
        source.Apply([new Op.Clear()]);
        host.Dispatcher.RunPosted();
        for (var i = 0; i < observers.Count; i++)
        {
            var batches = observers[i].Values;
            Assert.Equal(4, batches.Count);
            Assert.Equal(prefix.Concat(edits.Take(i)), batches[1]);
            Assert.Equal(edits.Skip(i), batches[2]);
            Assert.Equal(i == 0 ? prefix[^1] : edits[i - 1], batches[1][^1]);
            Assert.Equal(edits[i], batches[2][0]);
            Assert.Equal(edits[^1], batches[2][^1]);
            Assert.Equal([new Op.Clear()], batches[3]);
        }

        Assert.Equal(3, late.Values.Count);
        Assert.Equal(edits, late.Values[1]);
        Assert.Equal([new Op.Clear()], late.Values[2]);
    }

    [Fact]
    public void When_the_last_observer_leaves_what_was_pending_is_not_delivered_to_a_later_one()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var subscription = source.Subscribe(new RecordingObserver<Batch>());
        source.Apply([new Op.Insert(0, A)]);

        subscription.Dispose();
        var late = new RecordingObserver<Batch>();
        using var lateSubscription = source.Subscribe(late);
        host.Dispatcher.RunPosted();

        Assert.Equal([new Op.Clear(), new Op.Insert(0, A)], Assert.Single(late.Values));
    }

    [Fact]
    public void A_batch_applied_by_an_observer_during_its_replay_reaches_it_in_the_next_turn()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var observer = new RecordingObserver<Batch>(then: batch =>
        {
            if (batch is [Op.Clear])
                source.Apply([new Op.Insert(0, A)]);
        });

        using var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.Equal([A], Held(observer));
    }

    [Fact]
    public void Disposing_a_subscription_stops_delivery_to_it()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var observer = new RecordingObserver<Batch>();
        var other = new RecordingObserver<Batch>();
        var subscription = source.Subscribe(observer);
        using var otherSubscription = source.Subscribe(other);

        source.Apply([new Op.Insert(0, A)]);
        subscription.Dispose();
        subscription.Dispose();
        host.Dispatcher.RunPosted();

        Assert.Single(observer.Values);
        Assert.Equal(2, other.Values.Count);
    }

    [Fact]
    public void An_observer_that_disposes_another_during_a_delivery_stops_delivery_to_it_at_once()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        IDisposable? secondSubscription = null;
        using var first = source.Subscribe(new RecordingObserver<Batch>(then: batch =>
        {
            if (batch is [Op.Insert])
                secondSubscription!.Dispose();
        }));
        var second = new RecordingObserver<Batch>();
        secondSubscription = source.Subscribe(second);
        var third = new RecordingObserver<Batch>();
        using var thirdSubscription = source.Subscribe(third);

        source.Apply([new Op.Insert(0, A)]);
        host.Dispatcher.RunPosted();
        source.Apply([new Op.Insert(1, B)]);
        host.Dispatcher.RunPosted();

        Assert.Single(second.Values);
        Assert.Equal([A, B], Held(third));
    }

    [Fact]
    public void An_observer_subscribed_during_a_delivery_receives_the_rows_and_nothing_from_that_delivery()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var late = new RecordingObserver<Batch>();
        IDisposable? lateSubscription = null;
        using var first = source.Subscribe(new RecordingObserver<Batch>(then: batch =>
        {
            if (batch is [Op.Insert { Item.Key: "a" }])
                lateSubscription = source.Subscribe(late);
        }));

        source.Apply([new Op.Insert(0, A)]);
        host.Dispatcher.RunPosted();
        Assert.Equal([new Op.Clear(), new Op.Insert(0, A)], Assert.Single(late.Values));

        source.Apply([new Op.Insert(1, B)]);
        host.Dispatcher.RunPosted();
        Assert.Equal([A, B], Held(late));
        lateSubscription!.Dispose();
    }

    [Fact]
    public void The_last_observer_can_dispose_itself_and_subscribe_another_in_its_callback()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var next = new RecordingObserver<Batch>();
        IDisposable? subscription = null;
        IDisposable? nextSubscription = null;
        var only = new RecordingObserver<Batch>(then: batch =>
        {
            if (batch is [Op.Insert { Item.Key: "a" }])
            {
                source.Apply([new Op.Insert(1, B)]);
                subscription!.Dispose();
                nextSubscription = source.Subscribe(next);
                source.Apply([new Op.Insert(2, C)]);
            }
        });
        subscription = source.Subscribe(only);

        source.Apply([new Op.Insert(0, A)]);
        host.Dispatcher.RunPosted();

        // The new observer has A and B in its rows, and receives C once.
        Assert.Equal(2, only.Values.Count);
        Assert.Equal([new Op.Clear(), new Op.Insert(0, A), new Op.Insert(1, B)], next.Values[0]);
        Assert.Equal([new Op.Insert(2, C)], next.Values[1]);
        Assert.Equal(2, next.Values.Count);
        Assert.Equal(source.Items, Held(next));
        nextSubscription!.Dispose();
    }

    [Fact]
    public void A_nested_run_loop_during_Subscribe_on_a_faulted_loop_meets_nothing_and_the_observer_is_subscribed()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var fault = new InvalidOperationException("Elsewhere.");
        host.Loop.RaiseFault(fault);
        var modal = new RecordingObserver<Batch>(then: _ => host.Dispatcher.RunPosted());

        using var subscription = source.Subscribe(modal);

        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.Same(fault, host.Sink.TakeEnd());
        Assert.Single(modal.Values);
        Assert.Equal(1, source.ObserverCount);
    }

    [Fact]
    public void A_source_with_no_observers_queues_nothing_and_a_later_observer_receives_the_rows()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();

        source.Apply([new Op.Insert(0, A)]);

        Assert.Equal(0, host.Dispatcher.PostedCount);
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        host.Loop.Drain();
        Assert.Equal([new Op.Clear(), new Op.Insert(0, A)], Assert.Single(observer.Values));
    }

    [Fact]
    public void An_observer_that_throws_is_a_fault_and_the_others_still_receive_the_batch()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var fault = new InvalidOperationException("No.");
        using var first = source.Subscribe(new RecordingObserver<Batch>(then: batch =>
        {
            if (batch is [Op.Insert])
                throw fault;
        }));
        var second = new RecordingObserver<Batch>();
        using var secondSubscription = source.Subscribe(second);

        source.Apply([new Op.Insert(0, A)]);
        var escaped = Record.Exception(host.Dispatcher.RunNext);

        Assert.Null(escaped);
        Assert.Equal([fault], host.Sink.Faults);
        Assert.Equal([A], Held(second));
    }

    [Fact]
    public void A_batch_off_the_loops_thread_is_a_fault_whatever_it_holds_and_changes_nothing()
    {
        using var host = new LoopHarness();
        var source = Filled(A);
        using var subscription = source.Subscribe(new RecordingObserver<Batch>());

        var change = OtherThread.Catch(() => source.Apply([new Op.Insert(1, B)]));
        var empty = OtherThread.Catch(() => source.Apply([]));
        var invalid = OtherThread.Catch(() => source.Apply([new Op.Remove(7)]));

        Assert.IsType<OahuFaultException>(change);
        Assert.IsType<OahuFaultException>(empty);
        Assert.IsType<OahuFaultException>(invalid);
        Assert.Equal(3, host.Sink.Faults.Count);
        Assert.Equal([A], source.Items);
    }

    [Fact]
    public void The_first_nonempty_valid_batch_on_a_thread_with_a_loop_binds_the_source()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();

        source.Apply([]);
        Assert.Null(OtherThread.Catch(() => source.Apply([new Op.Insert(0, A)])));
        source.Apply([new Op.Insert(1, B)]);
        var thrown = OtherThread.Catch(() => source.Apply([new Op.Insert(2, C)]));

        // The empty batch bound nothing, so the batch on the thread with no loop was applied; the next one bound.
        Assert.IsType<OahuFaultException>(thrown);
        Assert.Equal([A, B], source.Items);
    }

    [Fact]
    public void Clearing_an_empty_list_binds_it_to_the_current_loop()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();

        source.Apply([new Op.Clear()]);
        var thrown = OtherThread.Catch(() => source.Apply([new Op.Insert(0, A)]));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.Single(host.Sink.Faults);
        Assert.Empty(source.Items);
    }

    [Fact]
    public void A_batch_that_is_not_valid_binds_nothing()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();

        Assert.Throws<ArgumentException>(() => source.Apply([new Op.Remove(0)]));
        var thrown = OtherThread.Catch(() => source.Apply([new Op.Insert(0, A)]));

        // Still unbound, so the batch on the thread with no loop was applied.
        Assert.Null(thrown);
        Assert.Equal([A], source.Items);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Operations_are_kept_only_until_every_observer_has_received_them()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var subscription = source.Subscribe(new RecordingObserver<Batch>());

        source.Apply([new Op.Insert(0, A), new Op.Insert(1, B)]);
        Assert.Equal(2, source.PendingCount);
        host.Dispatcher.RunPosted();
        Assert.Equal(0, source.PendingCount);

        source.Apply([new Op.Insert(2, C)]);
        subscription.Dispose();
        Assert.Equal(0, source.PendingCount);
    }

    [Fact]
    public void Operations_an_observer_keeps_applying_in_one_turn_do_not_pile_up()
    {
        using var host = new LoopHarness();
        var source = Filled(A);
        var most = 0;
        var passes = 0;
        using var subscription = source.Subscribe(new RecordingObserver<Batch>(then: batch =>
        {
            most = Math.Max(most, source.PendingCount);
            if (batch is [Op.Replace] && ++passes < 20)
                source.Apply([new Op.Replace(0, A with { Text = "Pass " + passes })]);
        }));

        source.Apply([new Op.Replace(0, A with { Text = "First" })]);
        host.Dispatcher.RunPosted();

        Assert.Equal(20, passes);
        Assert.Equal(1, most);
        Assert.Equal(0, source.PendingCount);
    }

    [Fact]
    public void When_an_observer_leaves_what_only_it_was_owed_is_not_kept()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var first = source.Subscribe(new RecordingObserver<Batch>());
        source.Apply([new Op.Insert(0, A), new Op.Clear()]);
        using var second = source.Subscribe(new RecordingObserver<Batch>());
        Assert.Equal(2, source.PendingCount);

        first.Dispose();

        Assert.Equal(0, source.PendingCount);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(456)]
    public void Trimming_a_partial_page_releases_its_discarded_rows_before_delivery(int rowCount)
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var early = source.Subscribe(new CountingObserver<Batch>());
        var rows = InsertRows(source, rowCount);
        var late = new CountingObserver<Batch>();
        using var subscription = source.Subscribe(late);
        source.Apply([new Op.Clear()]);
        early.Dispose();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.DoesNotContain(rows, row => row.IsAlive);
        Assert.Equal(1, source.PendingCount);
        Assert.Equal(1, late.Count);
        host.Dispatcher.RunPosted();
        Assert.Equal(2, late.Count);
    }

    [Theory]
    [InlineData(213)] // Two boundary pages with no middle page.
    [InlineData(613)] // Two boundary pages and one middle page.
    public void Trimming_the_queue_and_appending_operations_preserve_both_observers_batches(int operationCount)
    {
        using var host = new LoopHarness();
        var source = Filled(A);
        var remaining = -1;
        IDisposable? earlySubscription = null;
        var early = new RecordingObserver<Batch>(then: batch =>
        {
            if (batch[0] is Op.Move)
            {
                earlySubscription!.Dispose();
                remaining = source.PendingCount;
            }
        });
        earlySubscription = source.Subscribe(early);
        // The discarded prefix ends partway through a page, and the remaining batch spans a page boundary.
        var prefix = Enumerable.Repeat<Op>(new Op.Move(0, 0), 301).ToArray();
        source.Apply(prefix);
        var expected = Enumerable.Range(0, operationCount)
            .Select(i => (Op)new Op.Replace(0, A with { Text = $"Row {i}" })).ToArray();
        var appended = Enumerable.Repeat<Op>(new Op.Move(0, 0), 400).ToArray();
        var late = new RecordingObserver<Batch>(then: batch =>
        {
            if (batch[0] is Op.Replace)
                source.Apply(appended);
        });
        using var lateSubscription = source.Subscribe(late);
        source.Apply(expected);

        host.Dispatcher.RunPosted();

        Assert.Equal(expected.Length, remaining);
        Assert.Equal(prefix.Concat(expected), early.Values[1]);
        Assert.Equal(3, late.Values.Count);
        Assert.Equal(appended, late.Values[2]);
        var retained = late.Values[1];
        Assert.Equal(expected.Length, retained.Count);
        Assert.Equal(expected, retained);
        Assert.Equal(expected, retained.ToArray());
        Assert.Equal(expected, retained.ToList());
        Assert.Equal(expected[^1], retained.Last());
        const int firstPageLength = 211;
        Assert.Equal(expected[firstPageLength], retained.ElementAt(firstPageLength));
        for (var i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], retained[i]);
        var negative = Assert.Throws<ArgumentOutOfRangeException>("index", () => retained[-1]);
        Assert.Equal(-1, negative.ActualValue);
        var pastEnd = Assert.Throws<ArgumentOutOfRangeException>("index", () => retained[retained.Count]);
        Assert.Equal(retained.Count, pastEnd.ActualValue);

        var list = Assert.IsAssignableFrom<IList<Op>>(retained);
        Assert.Equal(expected[^1], list[^1]);
        Assert.Equal(0, list.IndexOf(expected[0]));
        Assert.Equal(firstPageLength, list.IndexOf(expected[firstPageLength]));
        Assert.Equal(expected.Length - 1, list.IndexOf(expected[^1]));
        Assert.Equal(-1, list.IndexOf(new Op.Clear()));
        var earlyList = Assert.IsAssignableFrom<IList<Op>>(early.Values[1]);
        Assert.Equal(0, earlyList.IndexOf(new Op.Move(0, 0)));
        Assert.True(list.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => list[0] = new Op.Clear());
        Assert.Throws<NotSupportedException>(() => list.Insert(0, new Op.Clear()));
        Assert.Throws<NotSupportedException>(() => list.RemoveAt(0));
        Assert.Throws<NotSupportedException>(() => list.Add(new Op.Clear()));
        Assert.Throws<NotSupportedException>(() => list.Remove(expected[0]));
        Assert.Throws<NotSupportedException>(list.Clear);

        var sentinel = new Op.Clear();
        var destination = Enumerable.Repeat<Op>(sentinel, expected.Length + 2).ToArray();
        Assert.Throws<ArgumentNullException>(() => list.CopyTo(null!, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => list.CopyTo(destination, -1));
        Assert.Throws<ArgumentException>(() => list.CopyTo(destination, 3));
        Assert.All(destination, item => Assert.Same(sentinel, item));
        list.CopyTo(destination, 1);
        Assert.Equal(expected.Prepend(sentinel).Append(sentinel), destination);
    }

    [Fact]
    public void A_bound_source_with_no_observers_queues_and_keeps_nothing()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        source.Subscribe(new RecordingObserver<Batch>()).Dispose();

        source.Apply([new Op.Insert(0, A)]);

        Assert.Equal([A], source.Items);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(0, source.PendingCount);
    }

    [Fact]
    public void Keys_compare_ordinally()
    {
        var source = new KeyedListSource<Row>();
        var upper = new Row("A", "Upper");

        source.Apply([new Op.Insert(0, A), new Op.Insert(1, upper)]);

        Assert.Equal([A, upper], source.Items);
        Assert.Equal(1, source.IndexOf("A"));
    }

    [Fact]
    public void A_subscription_disposed_during_a_delivery_leaves_the_source_when_the_delivery_ends()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        IDisposable? second = null;
        using var first = source.Subscribe(new RecordingObserver<Batch>(then: batch =>
        {
            if (batch is [Op.Insert])
                second!.Dispose();
        }));
        second = source.Subscribe(new RecordingObserver<Batch>());
        var third = source.Subscribe(new RecordingObserver<Batch>());

        source.Apply([new Op.Insert(0, A)]);
        host.Dispatcher.RunPosted();
        Assert.Equal(2, source.SubscriptionCount);

        third.Dispose();
        Assert.Equal(1, source.SubscriptionCount);
    }

    [Theory]
    [InlineData(StateSourceLoopTests.LoopEnd.Stopped)]
    [InlineData(StateSourceLoopTests.LoopEnd.Faulted)]
    [InlineData(StateSourceLoopTests.LoopEnd.Disposed)]
    public void A_dropped_delivery_releases_its_operations_while_the_source_is_still_observed(StateSourceLoopTests.LoopEnd end)
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        if (end == StateSourceLoopTests.LoopEnd.Stopped)
            host.Dispatcher.Mode = PostMode.Refuses;
        source.Apply([new Op.Insert(0, A)]);
        if (end == StateSourceLoopTests.LoopEnd.Faulted)
            host.Loop.RaiseFault(new InvalidOperationException("Elsewhere."));
        if (end == StateSourceLoopTests.LoopEnd.Disposed)
            host.Dispose();

        Assert.Equal(0, source.PendingCount);
        source.Apply([new Op.Remove(0)]);
        Assert.Empty(source.Items);
        Assert.Equal(0, source.PendingCount);
        Assert.Equal([new Op.Clear()], Assert.Single(observer.Values));
    }

    [Theory]
    [InlineData(StateSourceLoopTests.LoopEnd.Stopped)]
    [InlineData(StateSourceLoopTests.LoopEnd.Faulted)]
    [InlineData(StateSourceLoopTests.LoopEnd.Disposed)]
    public void A_change_after_the_loop_ends_on_another_thread_releases_the_pending_batch(StateSourceLoopTests.LoopEnd end)
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        source.Apply([new Op.Insert(0, A)]);

        OtherThread.Run(() =>
        {
            switch (end)
            {
                case StateSourceLoopTests.LoopEnd.Stopped:
                    host.Dispatcher.Mode = PostMode.Refuses;
                    host.Loop.Post(() => Assert.Fail("The dispatcher refused this post."));
                    break;
                case StateSourceLoopTests.LoopEnd.Faulted:
                    Assert.Throws<OahuFaultException>(() => source.Apply([new Op.Clear()]));
                    break;
                case StateSourceLoopTests.LoopEnd.Disposed:
                    host.Dispose();
                    break;
            }
        });

        // The worker cannot touch the queue. The posted turn need never run for the owner to release it.
        Assert.Equal(1, host.Loop.QueuedCount);
        Assert.Equal(1, source.PendingCount);
        source.Apply([new Op.Clear()]);

        Assert.Empty(source.Items);
        Assert.Equal(0, source.PendingCount);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal([new Op.Clear()], Assert.Single(observer.Values));
    }

    [Fact]
    public void Disposing_the_loop_inside_a_delivery_drops_only_the_later_entry()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var first = new RecordingObserver<Batch>(then: batch =>
        {
            if (batch is [Op.Insert])
            {
                source.Apply([new Op.Insert(1, B)]);
                host.Dispose();
            }
        });
        using var firstSubscription = source.Subscribe(first);
        var second = new RecordingObserver<Batch>();
        using var secondSubscription = source.Subscribe(second);

        source.Apply([new Op.Insert(0, A)]);
        host.Dispatcher.RunNext();

        Assert.Equal(2, first.Values.Count);
        Assert.Equal([new Op.Insert(0, A)], first.Values[1]);
        Assert.Equal(2, second.Values.Count);
        Assert.Equal([new Op.Insert(0, A), new Op.Insert(1, B)], second.Values[1]);
        Assert.Equal(0, source.PendingCount);
    }

    [Fact]
    public void A_subscribe_on_a_thread_with_no_loop_throws_and_subscribes_nothing()
    {
        var source = new KeyedListSource<Row>();
        var observer = new RecordingObserver<Batch>();

        var thrown = OtherThread.Catch(() => source.Subscribe(observer));

        Assert.IsType<InvalidOperationException>(thrown);
        Assert.Empty(observer.Values);
    }

    [Fact]
    public void A_subscribe_or_a_dispose_off_the_loops_thread_is_a_fault()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var observer = new RecordingObserver<Batch>();
        var subscription = source.Subscribe(observer);

        var subscribed = OtherThread.Catch(() => source.Subscribe(new RecordingObserver<Batch>()));
        var disposed = OtherThread.Catch(subscription.Dispose);

        Assert.IsType<OahuFaultException>(subscribed);
        Assert.IsType<OahuFaultException>(disposed);
        Assert.Equal(2, host.Sink.Faults.Count);

        // Nothing was subscribed, and nothing disposed.
        Assert.Equal(1, source.ObserverCount);
    }

    [Fact]
    public void After_the_loop_stops_a_batch_changes_Items_and_nothing_is_delivered_or_thrown()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        var observer = new RecordingObserver<Batch>();
        var subscription = source.Subscribe(observer);
        host.Dispatcher.Mode = PostMode.Refuses;

        source.Apply([new Op.Insert(0, A)]);

        Assert.True(host.Loop.IsStopped);
        host.Dispatcher.Mode = PostMode.Queues;
        source.Apply([new Op.Insert(1, B)]);
        Assert.Equal([A, B], source.Items);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        host.Loop.Drain();
        Assert.Single(observer.Values);

        var late = new RecordingObserver<Batch>();
        using var lateSubscription = source.Subscribe(late);
        Assert.Equal([A, B], Held(late));
        subscription.Dispose();
        Assert.Empty(host.Sink.Faults);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] InsertRows(KeyedListSource<Row> source, int count)
    {
        var inserts = Enumerable.Range(0, count).Select(i => new Op.Insert(i, new Row($"row {i}", "Value"))).ToArray();
        source.Apply(inserts);
        return inserts.Select(insert => new WeakReference(insert.Item)).ToArray();
    }

    // Only the delivered batch may keep any of these rows alive after this method returns.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Batch Batch, WeakReference[] Rows) RetainClearBatch(int replacedRows, int clears)
    {
        using var host = new LoopHarness();
        var source = Filled(A);
        var early = source.Subscribe(new RecordingObserver<Batch>());
        var replacements = Enumerable.Range(0, replacedRows).Select(i => A with { Text = $"Replacement {i}" }).ToArray();
        source.Apply([.. replacements.Select(row => new Op.Replace(0, row))]);

        var inserted = new Row("next", "After the clear batch");
        var late = new RecordingObserver<Batch>(then: batch =>
        {
            if (batch[^1] is Op.Clear)
                source.Apply([new Op.Insert(0, inserted)]);
        });
        using var subscription = source.Subscribe(late);
        // Apply the last clear separately so growing the last page can leave capacity for the later insert.
        source.Apply(Enumerable.Repeat<Op>(new Op.Clear(), clears - 1).ToArray());
        source.Apply([new Op.Clear()]);
        early.Dispose();
        host.Dispatcher.RunPosted();

        Assert.Equal([new Op.Insert(0, inserted)], late.Values[2]);
        return (late.Values[1], replacements.Append(inserted).Select(row => new WeakReference(row)).ToArray());
    }

    private static KeyedListSource<Row> Filled(params Row[] rows)
    {
        var source = new KeyedListSource<Row>();
        source.Apply([.. rows.Select((row, index) => (Op)new Op.Insert(index, row))]);
        return source;
    }

    // What an observer holds: every batch it received, applied in order to an empty list.
    private static List<Row> Held(RecordingObserver<Batch> observer)
    {
        var rows = new List<Row>();
        foreach (var operation in observer.Values.SelectMany(batch => batch))
        {
            switch (operation)
            {
                case Op.Insert(var index, var row):
                    rows.Insert(index, row);
                    break;
                case Op.Remove(var index):
                    rows.RemoveAt(index);
                    break;
                case Op.Move(var from, var to):
                    var moved = rows[from];
                    rows.RemoveAt(from);
                    rows.Insert(to, moved);
                    break;
                case Op.Replace(var index, var row):
                    rows[index] = row;
                    break;
                case Op.Clear:
                    rows.Clear();
                    break;
            }
        }

        return rows;
    }

    public sealed record Row(string Key, string Text) : IOahuKeyed;
}

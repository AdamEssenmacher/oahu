using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

/// <summary>An event source that holds what is published before its first observer.</summary>
public sealed class EventSourceHoldTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void The_capacity_is_at_least_one(int hold)
    {
        Assert.Throws<ArgumentOutOfRangeException>("hold", () => new EventSource<int>(hold));
    }

    [Fact]
    public void A_source_that_holds_nothing_delivers_nothing_published_before_a_subscribe()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        source.Publish(1);
        var observer = new RecordingObserver<int>();

        using var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.Empty(observer.Values);
        Assert.Equal(0, source.HeldCount);
    }

    [Fact]
    public void The_first_observer_receives_what_was_held_in_order_once_the_release_has_run_and_not_before()
    {
        using var host = new LoopHarness();
        var source = new EventSource<string>(hold: 3);
        source.Publish("a");
        source.Publish("b");
        Assert.Equal(2, source.HeldCount);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        var observer = new RecordingObserver<string>();

        using var subscription = source.Subscribe(observer);

        // Not during the subscribe, and not in a drain, such as the one made before a native call returns.
        Assert.Empty(observer.Values);
        Assert.Equal(0, source.HeldCount);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Loop.Drain();
        Assert.Empty(observer.Values);

        // The release is what was posted. Its run delivers the held occurrences.
        host.Dispatcher.RunNext();
        Assert.Equal(["a", "b"], observer.Values);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Only_the_newest_occurrences_are_held_up_to_the_capacity()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 2);
        for (var i = 1; i <= 5; i++)
            source.Publish(i);
        Assert.Equal(2, source.HeldCount);
        var observer = new RecordingObserver<int>();

        using var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.Equal([4, 5], observer.Values);
    }

    [Fact]
    public void The_held_occurrences_go_to_the_first_observer_only()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 4);
        source.Publish(1);
        var first = new RecordingObserver<int>();
        var second = new RecordingObserver<int>();
        var third = new RecordingObserver<int>();

        // The second subscribes while the source waits for its release, the third once it has run.
        using var a = source.Subscribe(first);
        using var b = source.Subscribe(second);
        host.Dispatcher.RunPosted();
        using var c = source.Subscribe(third);
        host.Dispatcher.RunPosted();

        Assert.Equal([1], first.Values);
        Assert.Empty(second.Values);
        Assert.Empty(third.Values);
    }

    [Fact]
    public void What_is_published_while_the_source_waits_waits_too_and_follows_the_held_occurrences()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 1);
        source.Publish(1);
        var first = new RecordingObserver<int>();
        var second = new RecordingObserver<int>();
        using var a = source.Subscribe(first);

        // More than the capacity: it does not apply to what is published while the source waits.
        source.Publish(2);
        using var b = source.Subscribe(second);
        source.Publish(3);
        source.Publish(4);

        // Nothing is queued for a turn, and a drain delivers nothing: all of it waits for the release.
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Loop.Drain();
        Assert.Empty(first.Values);
        Assert.Empty(second.Values);

        host.Dispatcher.RunPosted();

        // Each occurrence goes to each observer subscribed when it was published.
        Assert.Equal([1, 2, 3, 4], first.Values);
        Assert.Equal([3, 4], second.Values);
    }

    [Fact]
    public void An_occurrence_an_observer_publishes_in_a_turn_while_the_source_waits_is_not_delivered_in_that_turn()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var holding = new EventSource<int>(hold: 1);
        var other = new EventSource<int>();
        holding.Publish(1);
        using var a = holding.Subscribe(new RecordingObserver<int>("holding", log));
        using var b = other.Subscribe(new RecordingObserver<int>("other", log, value => holding.Publish(value * 10)));

        // The turn for the other source runs first, before the release.
        other.Publish(2);
        host.Loop.Drain();
        Assert.Equal(["other:2"], log);

        host.Dispatcher.RunPosted();
        Assert.Equal(["other:2", "holding:1", "holding:20"], log);
    }

    [Fact]
    public void After_the_release_the_source_delivers_as_any_other()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 2);
        source.Publish(1);
        var observer = new RecordingObserver<int>();
        var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();

        source.Publish(2);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Loop.Drain();
        Assert.Equal([1, 2], observer.Values);

        // And it holds nothing more: what is published with no observer is gone.
        subscription.Dispose();
        source.Publish(3);
        Assert.Equal(0, source.HeldCount);
        var later = new RecordingObserver<int>();
        using var again = source.Subscribe(later);
        host.Dispatcher.RunPosted();
        Assert.Empty(later.Values);
    }

    [Fact]
    public void With_nothing_held_at_the_first_subscribe_there_is_no_waiting()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 2);
        var observer = new RecordingObserver<int>();

        using var subscription = source.Subscribe(observer);
        Assert.Equal(0, host.Dispatcher.PostedCount);

        // The next occurrence is delivered as any other source's is: a drain is enough.
        source.Publish(1);
        host.Loop.Drain();
        Assert.Equal([1], observer.Values);
    }

    [Fact]
    public void If_the_first_observer_leaves_before_the_release_the_held_occurrences_reach_no_one()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 2);
        source.Publish(1);
        var first = new RecordingObserver<int>();
        var second = new RecordingObserver<int>();

        source.Subscribe(first).Dispose();
        using var b = source.Subscribe(second);
        source.Publish(2);
        host.Dispatcher.RunPosted();

        // The release still ran: what was published while the source waited is delivered, and holding has ended.
        Assert.Empty(first.Values);
        Assert.Equal([2], second.Values);
        source.Publish(3);
        host.Loop.Drain();
        Assert.Equal([2, 3], second.Values);
    }

    [Fact]
    public void A_publish_on_a_thread_with_no_loop_before_the_source_is_bound_is_held()
    {
        var source = new EventSource<int>(hold: 2);
        OtherThread.Run(() => source.Publish(1));
        source.Publish(2);
        Assert.Equal(2, source.HeldCount);

        using var host = new LoopHarness();
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.Equal([1, 2], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_publish_on_a_thread_that_has_a_loop_binds_the_source_and_is_held()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 2);
        source.Publish(1);

        // Bound now: a publish on another thread is a fault, and holds nothing.
        var thrown = OtherThread.Catch(() => source.Publish(2));
        Assert.IsType<OahuFaultException>(thrown);
        Assert.Equal(1, source.HeldCount);
        Assert.Single(host.Sink.Faults);
    }

    [Fact]
    public void A_subscribe_on_a_thread_with_no_loop_throws_and_leaves_the_source_holding()
    {
        var source = new EventSource<int>(hold: 2);
        source.Publish(1);

        var thrown = Assert.Throws<InvalidOperationException>(() => source.Subscribe(new RecordingObserver<int>()));
        Assert.IsNotType<OahuFaultException>(thrown);
        Assert.Equal(1, source.HeldCount);

        // The next subscribe is the first that succeeds, and receives what was held.
        using var host = new LoopHarness();
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();
        Assert.Equal([1], observer.Values);
    }

    private const int ShortBurst = 3;

    // A short burst can finish before the subscribe binds the source: then there is no fault, the loop is live when
    // the subscribe takes what is held, and every occurrence must be delivered. A long one is still publishing when
    // the subscribe binds the source.
    [Theory]
    [InlineData(ShortBurst)]
    [InlineData(100_000)]
    public void A_publish_that_races_the_first_subscribe_is_held_for_it_or_is_a_fault_and_is_never_lost(int burst)
    {
        const int Iterations = 2_000;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var token = stop.Token;
        using var start = new Barrier(2);
        using var finish = new Barrier(2);
        EventSource<int>? shared = null;

        // For each iteration: how many publishes the worker made without a fault. The capacity is larger than that
        // could be, so nothing is dropped for room.
        var published = new int[Iterations];
        var publisher = new Thread(() =>
        {
            try
            {
                for (var i = 0; i < Iterations; i++)
                {
                    start.SignalAndWait(token);
                    var source = shared!;
                    for (var value = 1; value <= burst; value++)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            source.Publish(value);
                        }
                        catch (OahuFaultException)
                        {
                            break;
                        }

                        published[i] = value;
                    }

                    finish.SignalAndWait(token);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (BarrierPostPhaseException)
            {
            }
        })
        {
            IsBackground = true,
        };
        publisher.Start();

        var withoutFault = 0;
        try
        {
            for (var i = 0; i < Iterations; i++)
            {
                using var host = new LoopHarness();
                var source = new EventSource<int>(hold: 200_000);
                var observer = new RecordingObserver<int>();
                shared = source;
                start.SignalAndWait(token);

                // Every other time a short burst gets a head start, so that it often finishes first.
                if (burst == ShortBurst && i % 2 == 1)
                    Thread.Sleep(1);

                using var subscription = source.Subscribe(observer);
                finish.SignalAndWait(token);

                // Every publish that returned without a fault was held before the subscribe took what was held: none
                // was lost between the two.
                var taken = source.PendingCount;
                Assert.Equal(0, source.HeldCount);
                if (host.Sink.Faults.Count == 0)
                {
                    // No publish found the source bound, so the loop was live when the subscribe took what was held.
                    // All of it must have been taken, and the release delivers it.
                    withoutFault++;
                    Assert.Equal(burst, published[i]);
                    Assert.Equal(burst, taken);
                    host.Dispatcher.RunPosted();
                    Assert.Equal(Enumerable.Range(1, burst), observer.Values);
                    continue;
                }

                // The fault that ended the worker's publishing ends the loop too, so what was taken is counted here
                // and not delivered. That fault can also come first: the worker's next publish finds the source bound
                // before the subscribe has looked at what is held, and the subscribe then finds its loop ended and
                // drops all of it, as the rule for a loop that has ended says.
                Assert.True(
                    taken == published[i] || taken == 0,
                    $"{published[i]} occurrences were held and {taken} were taken.");
            }
        }
        finally
        {
            stop.Cancel();
            publisher.Join();
        }

        // Without this the short burst would prove nothing about a live loop.
        if (burst == ShortBurst)
            Assert.True(withoutFault > 0, "No short burst finished before its subscribe.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void If_the_loop_ends_before_the_release_the_source_drops_what_it_held(bool publishAfter)
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 2);
        source.Publish(1);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);
        source.Publish(2);

        // The loop stops taking work: its thread refuses the next thing posted.
        host.Dispatcher.Mode = PostMode.Refuses;
        host.Loop.Post(() => { });
        Assert.True(host.Loop.IsStopped);
        if (publishAfter)
        {
            // A publish finds the loop ended, and the source lets go of what it kept.
            source.Publish(3);
            Assert.Equal(0, source.PendingCount);
        }

        // The release, posted before, does not run on a loop that has ended, and nothing is delivered.
        host.Dispatcher.Mode = PostMode.Queues;
        host.Dispatcher.RunPosted();
        Assert.Empty(observer.Values);
        Assert.Empty(host.Sink.Faults);

        // A later subscribe succeeds and receives nothing, as for any source on such a loop.
        var later = new RecordingObserver<int>();
        using var again = source.Subscribe(later);
        source.Publish(4);
        Assert.Empty(later.Values);
        host.Dispose();
    }

    [Fact]
    public void If_the_loop_ends_while_the_source_holds_a_later_subscribe_receives_nothing()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 2);
        source.Publish(1);
        host.Dispatcher.Mode = PostMode.Refuses;
        host.Loop.Post(() => { });
        Assert.True(host.Loop.IsStopped);
        host.Dispatcher.Mode = PostMode.Queues;

        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(0, source.HeldCount);
        Assert.Equal(0, source.PendingCount);
        Assert.Empty(observer.Values);
        host.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void When_the_loop_ends_a_source_that_outlives_it_lets_go_of_what_it_holds_without_being_used_again(
        bool publishedWithNoLoop)
    {
        using var host = new LoopHarness();

        // Bound by a publish and still holding.
        var holding = new EventSource<object>(hold: 2);
        holding.Publish(new object());

        // Waiting for its release, with one occurrence taken from what was held and one published since. What was held
        // was published on this thread, which bound the source, or on a thread with no loop, before it was bound.
        var waiting = new EventSource<object>(hold: 2);
        if (publishedWithNoLoop)
            OtherThread.Run(() => waiting.Publish(new object()));
        else
            waiting.Publish(new object());
        using var subscription = waiting.Subscribe(new RecordingObserver<object>());
        waiting.Publish(new object());
        Assert.Equal(1, holding.HeldCount);
        Assert.Equal(2, waiting.PendingCount);

        // The loop's owner ends the loop. Nothing uses either source afterwards.
        host.Dispose();

        Assert.Equal(0, holding.HeldCount);
        Assert.Equal(0, waiting.PendingCount);
    }

    /// <summary>How the loop's thread comes to find that another thread ended its loop.</summary>
    public enum Finding
    {
        AnotherSourceIsUsed,
        TheLoopIsDrained,
        ATurnPostedBeforeRuns,
        WorkPostedBeforeRuns,
        AnotherLoopIsCreated,
        TheOwnerDisposesIt,
    }

    [Theory]
    [InlineData(Finding.AnotherSourceIsUsed)]
    [InlineData(Finding.TheLoopIsDrained)]
    [InlineData(Finding.ATurnPostedBeforeRuns)]
    [InlineData(Finding.WorkPostedBeforeRuns)]
    [InlineData(Finding.AnotherLoopIsCreated)]
    [InlineData(Finding.TheOwnerDisposesIt)]
    public void After_another_thread_ends_the_loop_a_source_lets_go_of_what_it_holds_where_the_loops_thread_finds_out(
        Finding finding)
    {
        using var host = new LoopHarness();
        var other = new StateSource<int>(0);
        using var otherSubscription = other.Subscribe(new RecordingObserver<int>());
        var holding = new EventSource<object>(hold: 2);
        holding.Publish(new object());
        var waiting = new EventSource<object>(hold: 2);
        waiting.Publish(new object());

        // The first thing posted is a turn in one case, and the waiting source's release in the others.
        if (finding == Finding.ATurnPostedBeforeRuns)
            other.Set(1);
        using var subscription = waiting.Subscribe(new RecordingObserver<object>());
        waiting.Publish(new object());

        // The other thread cannot touch what the loop's thread holds.
        OtherThread.Run(host.Dispose);
        Assert.Equal(1, holding.HeldCount);
        Assert.Equal(2, waiting.PendingCount);

        LoopHarness? next = null;
        try
        {
            switch (finding)
            {
                case Finding.AnotherSourceIsUsed:
                    other.Set(1);
                    break;
                case Finding.TheLoopIsDrained:
                    host.Loop.Drain();
                    break;
                case Finding.ATurnPostedBeforeRuns:
                case Finding.WorkPostedBeforeRuns:
                    host.Dispatcher.RunNext();
                    break;
                case Finding.AnotherLoopIsCreated:
                    next = new LoopHarness();
                    break;
                case Finding.TheOwnerDisposesIt:
                    host.Dispose();
                    break;
            }

            // Neither source was used again.
            Assert.Equal(0, holding.HeldCount);
            Assert.Equal(0, waiting.PendingCount);
            Assert.Equal(0, host.Loop.QueuedCount);
            Assert.Empty(host.Sink.Faults);
        }
        finally
        {
            next?.Dispose();
        }
    }

    [Fact]
    public void A_nested_drain_drops_held_and_queued_work_when_a_worker_has_disposed_the_loop()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var entry = new CountingEntry();
        var heldAfterDrain = -1;
        var queuedAfterDrain = -1;

        host.Loop.Post(() =>
        {
            host.Loop.Enqueue(entry);
            OtherThread.Run(host.Dispose);
            host.Loop.Drain();
            heldAfterDrain = holding.HeldCount;
            queuedAfterDrain = host.Loop.QueuedCount;
        });
        host.Dispatcher.RunNext();

        Assert.Equal(0, heldAfterDrain);
        Assert.Equal(0, queuedAfterDrain);
        Assert.Equal(0, entry.Runs);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void The_end_of_the_app_has_a_source_let_go_of_what_it_holds()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<object>(hold: 2);
        holding.Publish(new object());

        // A fault raised on another thread posts the end of the app, and nothing else is posted or queued.
        OtherThread.Run(() => host.Loop.RaiseFault(new InvalidOperationException("Elsewhere.")));
        Assert.Equal(1, holding.HeldCount);
        Assert.Equal(1, host.Dispatcher.PostedCount);

        Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext);

        Assert.Equal(0, holding.HeldCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_source_whose_release_is_refused_lets_go_of_what_it_took_for_its_first_observer(
        bool publishedWithNoLoop)
    {
        using var host = new LoopHarness();
        var source = new EventSource<object>(hold: 2);
        if (publishedWithNoLoop)
            OtherThread.Run(() => source.Publish(new object()));
        else
            source.Publish(new object());
        host.Dispatcher.Mode = PostMode.Refuses;

        using var subscription = source.Subscribe(new RecordingObserver<object>());

        // The refusal stopped the loop inside the subscribe, and the loop's owner finished ending it there.
        Assert.True(host.Loop.IsStopped);
        Assert.Equal(0, source.PendingCount);
        Assert.Equal(0, source.HeldCount);
        host.Dispose();
    }

    [Fact]
    public void A_source_whose_holding_ended_is_no_longer_dropped_at_the_loops_end()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 2);
        source.Publish(1);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();
        Assert.Equal([1], observer.Values);

        // Queued for a turn that never runs, as any source's pending delivery is. The loop drops that entry itself.
        source.Publish(2);
        Assert.Equal(1, source.PendingCount);
        host.Dispose();
        Assert.Equal(0, source.PendingCount);
    }

    [Fact]
    public void An_occurrence_published_from_inside_the_posting_of_the_release_reaches_the_first_observer()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 2);
        source.Publish(1);
        var observer = new RecordingObserver<int>();

        // The host's dispatcher runs other work before it takes the release, and that work publishes.
        var publishes = true;
        host.Dispatcher.BeforePost = () =>
        {
            if (publishes)
            {
                publishes = false;
                source.Publish(2);
            }
        };
        using var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.Equal([1, 2], observer.Values);
    }

    [Fact]
    public void A_thread_that_refuses_the_release_stops_the_loop_and_the_subscribe_does_not_fail()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 2);
        source.Publish(1);
        host.Dispatcher.Mode = PostMode.Refuses;
        var observer = new RecordingObserver<int>();

        using var subscription = source.Subscribe(observer);

        Assert.True(host.Loop.IsStopped);
        Assert.Empty(host.Sink.Faults);
        Assert.Empty(observer.Values);
        host.Dispose();
    }

    [Fact]
    public void The_release_does_not_run_inside_a_run_of_the_loop()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var holding = new EventSource<int>(hold: 1);
        var other = new EventSource<int>();
        holding.Publish(1);
        using var a = holding.Subscribe(new RecordingObserver<int>("holding", log));

        // An observer of another source pumps the thread's run loop during a turn, as a modal dialog does. The
        // release is reached there, inside the turn, and must wait for the turn to end.
        using var b = other.Subscribe(new RecordingObserver<int>("other", log, _ =>
        {
            host.Dispatcher.RunPosted();
            log.Add("pumped");
        }));
        other.Publish(2);
        host.Loop.Drain();
        Assert.Equal(["other:2", "pumped"], log);

        // Posted again when that run ended.
        host.Dispatcher.RunPosted();
        Assert.Equal(["other:2", "pumped", "holding:1"], log);
    }

    [Fact]
    public void Holding_a_reference_type_and_null_occurrences_works()
    {
        using var host = new LoopHarness();
        var source = new EventSource<string?>(hold: 2);
        source.Publish(null);
        source.Publish("a");
        var observer = new RecordingObserver<string?>();

        using var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.Equal([null, "a"], observer.Values);
    }
}

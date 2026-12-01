using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

/// <summary>How an event source binds to its loop, the thread rules it keeps, and how it follows its loop.</summary>
public sealed class EventSourceLoopTests
{
    [Fact]
    public void Subscribe_needs_an_observer_and_binds_nothing_without_one()
    {
        var source = new EventSource<int>();
        LoopHarness? there = null;
        OtherThread.Run(() =>
        {
            there = new LoopHarness();
            Assert.Throws<ArgumentNullException>("observer", () => source.Subscribe(null!));
        });

        try
        {
            using var host = new LoopHarness();
            using var subscription = source.Subscribe(new RecordingObserver<int>());
            Assert.Empty(host.Sink.Faults);
            Assert.Empty(there!.Sink.Faults);
        }
        finally
        {
            there!.Dispose();
        }
    }

    [Fact]
    public void Subscribe_on_a_thread_with_no_loop_throws_and_subscribes_and_binds_nothing()
    {
        var source = new EventSource<int>();
        var observer = new RecordingObserver<int>();

        var thrown = OtherThread.Catch(() => source.Subscribe(observer));

        var caught = Assert.IsType<InvalidOperationException>(thrown);
        Assert.Contains("has no Oahu loop", caught.Message);

        // Still unbound: the first subscribe on a thread with a loop binds it.
        using var host = new LoopHarness();
        using var subscription = source.Subscribe(observer);
        source.Publish(1);
        host.Dispatcher.RunPosted();
        Assert.Equal([1], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_publish_on_a_thread_with_no_loop_before_binding_is_dropped_and_leaves_the_source_unbound()
    {
        var source = new EventSource<int>();

        OtherThread.Run(() => source.Publish(1));

        using var host = new LoopHarness();
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();
        Assert.Empty(observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_source_binds_at_its_first_subscribe_and_never_to_another_loop()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        using var subscription = source.Subscribe(new RecordingObserver<int>());
        LoopHarness? there = null;
        Exception? thrown = null;

        OtherThread.Run(() =>
        {
            there = new LoopHarness();
            thrown = Record.Exception(() => source.Publish(1));
        });

        try
        {
            var caught = Assert.IsType<OahuFaultException>(thrown);
            Assert.Contains("published to off its loop's thread", caught.Message);
            Assert.Equal(caught.Message, Assert.Single(host.Sink.Faults).Message);
            Assert.Empty(there!.Sink.Faults);
            Assert.Equal(0, there.Dispatcher.PostedCount);
        }
        finally
        {
            there!.Dispose();
        }
    }

    [Fact]
    public void A_source_binds_at_its_first_publish_on_a_thread_with_a_loop()
    {
        var source = new EventSource<int>();
        LoopHarness? there = null;
        OtherThread.Run(() =>
        {
            there = new LoopHarness();
            source.Publish(1);
        });

        try
        {
            using var host = new LoopHarness();

            var thrown = Record.Exception(() => source.Subscribe(new RecordingObserver<int>()));

            var caught = Assert.IsType<OahuFaultException>(thrown);
            Assert.Contains("subscribed to off its loop's thread", caught.Message);
            Assert.Single(there!.Sink.Faults);
            Assert.Empty(host.Sink.Faults);
        }
        finally
        {
            there!.Dispose();
        }
    }

    [Fact]
    public void Publishing_subscribing_or_disposing_off_the_loops_thread_is_a_fault_and_does_nothing()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var observer = new RecordingObserver<int>();
        var subscription = source.Subscribe(observer);
        var stranger = new RecordingObserver<int>();
        Exception? published = null, subscribed = null, disposed = null;
        var trigger = new StateSource<int>(0);
        using var triggerSubscription = trigger.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value != 1)
                return;
            published = OtherThread.Catch(() => source.Publish(2));
            subscribed = OtherThread.Catch(() => source.Subscribe(stranger));
            disposed = OtherThread.Catch(subscription.Dispose);
        }));

        // In one turn: the trigger's observer breaks the rules from another thread, which faults the loop; the turn
        // then finishes what is queued, and the source's delivery that follows reaches the observer still subscribed,
        // with only the occurrence published on the loop's thread, and not the stranger.
        trigger.Set(1);
        source.Publish(1);
        host.Dispatcher.RunNext();

        Assert.Contains("published to off its loop's thread", Assert.IsType<OahuFaultException>(published).Message);
        Assert.Contains("subscribed to off its loop's thread", Assert.IsType<OahuFaultException>(subscribed).Message);
        Assert.Contains("disposed off its loop's thread", Assert.IsType<OahuFaultException>(disposed).Message);
        Assert.Equal(3, host.Sink.Faults.Count);
        Assert.Equal([1], observer.Values);
        Assert.Empty(stranger.Values);
        subscription.Dispose();
    }

    [Theory]
    [InlineData(StateSourceLoopTests.LoopEnd.Stopped)]
    [InlineData(StateSourceLoopTests.LoopEnd.Faulted)]
    [InlineData(StateSourceLoopTests.LoopEnd.Disposed)]
    public void An_occurrence_published_after_the_loop_ended_is_not_kept(StateSourceLoopTests.LoopEnd end)
    {
        var host = new LoopHarness();
        try
        {
            var source = new EventSource<object>();
            using var subscription = source.Subscribe(new RecordingObserver<object>());
            WeakReference occurrence;
            switch (end)
            {
                case StateSourceLoopTests.LoopEnd.Stopped:
                    host.Dispatcher.Mode = PostMode.Refuses;
                    source.Publish(new object());
                    Assert.True(host.Loop.IsStopped);
                    occurrence = PublishNew(source);
                    break;
                case StateSourceLoopTests.LoopEnd.Faulted:
                    host.Loop.RaiseFault(new InvalidOperationException("Elsewhere."));
                    occurrence = PublishNew(source);
                    break;
                default:
                    host.Dispose();
                    occurrence = PublishNew(source);
                    break;
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            Assert.False(occurrence.IsAlive);
            GC.KeepAlive(source);
        }
        finally
        {
            host.Dispose();
        }
    }

    [Theory]
    [InlineData(StateSourceLoopTests.LoopEnd.Stopped)]
    [InlineData(StateSourceLoopTests.LoopEnd.Faulted)]
    [InlineData(StateSourceLoopTests.LoopEnd.Disposed)]
    public void A_dropped_delivery_releases_its_occurrence_while_the_source_is_still_observed(StateSourceLoopTests.LoopEnd end)
    {
        using var host = new LoopHarness();
        var source = new EventSource<object>();
        var observer = new RecordingObserver<object>();
        using var subscription = source.Subscribe(observer);
        if (end == StateSourceLoopTests.LoopEnd.Stopped)
            host.Dispatcher.Mode = PostMode.Refuses;
        var occurrence = PublishNew(source);
        if (end == StateSourceLoopTests.LoopEnd.Faulted)
            host.Loop.RaiseFault(new InvalidOperationException("Elsewhere."));
        if (end == StateSourceLoopTests.LoopEnd.Disposed)
            host.Dispose();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(occurrence.IsAlive);
        Assert.Empty(observer.Values);
        GC.KeepAlive(source);
    }

    [Fact]
    public void A_publish_without_observers_after_off_thread_disposal_releases_the_pending_occurrence()
    {
        using var host = new LoopHarness();
        var source = new EventSource<object>();
        var observer = new RecordingObserver<object>();
        var subscription = source.Subscribe(observer);
        var occurrence = PublishNew(source);
        subscription.Dispose();

        OtherThread.Run(host.Dispose);
        Assert.Equal(1, host.Loop.QueuedCount);
        source.Publish(new object());

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(occurrence.IsAlive);
        Assert.Empty(observer.Values);
        Assert.Equal(0, host.Loop.QueuedCount);
        GC.KeepAlive(source);
    }

    [Fact]
    public void Disposing_the_loop_inside_a_delivery_drops_only_the_later_occurrences()
    {
        using var host = new LoopHarness();
        var source = new EventSource<object>();
        var first = new object();
        var second = new object();
        WeakReference? later = null;
        var observer = new RecordingObserver<object>(then: value =>
        {
            if (value == first)
            {
                later = PublishNew(source);
                host.Dispose();
            }
        });
        using var subscription = source.Subscribe(observer);
        source.Publish(first);
        source.Publish(second);
        host.Dispatcher.RunNext();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.Equal([first, second], observer.Values);
        Assert.False(later!.IsAlive);
        GC.KeepAlive(source);
    }

    [Fact]
    public void An_occurrence_queued_before_a_fault_in_the_same_turn_is_still_delivered()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var state = new StateSource<int>(0);
        var events = new EventSource<int>();
        var fault = new InvalidOperationException("The observer broke.");
        using var throws = state.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value == 1)
                throw fault;
        }));
        using var publishes = state.Subscribe(new RecordingObserver<int>(then: value =>
        {
            // The loop has faulted by now: this publish is dropped, and what was pending is not.
            if (value == 1)
                events.Publish(2);
        }));
        using var subscription = events.Subscribe(new RecordingObserver<int>("events", log));
        host.Dispatcher.RunPosted();

        state.Set(1);
        events.Publish(1);
        host.Dispatcher.RunNext();

        Assert.Equal(["events:1"], log);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void An_occurrence_published_in_a_delivery_before_an_observer_faults_in_it_is_still_delivered()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var source = new EventSource<int>();
        var fault = new InvalidOperationException("The observer broke.");
        using var publishes = source.Subscribe(new RecordingObserver<int>("first", log, value =>
        {
            if (value == 1)
                source.Publish(2);
        }));
        using var throws = source.Subscribe(new RecordingObserver<int>("second", log, value =>
        {
            if (value == 1)
                throw fault;
        }));

        source.Publish(1);
        host.Dispatcher.RunNext();

        Assert.Equal(["first:1", "second:1", "first:2", "second:2"], log);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void A_publish_when_the_only_observer_has_disposed_in_its_callback_queues_nothing()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        IDisposable? subscription = null;
        var queued = -1;
        subscription = source.Subscribe(new RecordingObserver<int>(then: _ =>
        {
            subscription!.Dispose();
            source.Publish(2);
            queued = host.Loop.QueuedCount;
        }));

        source.Publish(1);
        host.Dispatcher.RunPosted();

        Assert.Equal(0, queued);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference PublishNew(EventSource<object> source)
    {
        var occurrence = new object();
        source.Publish(occurrence);
        return new WeakReference(occurrence);
    }

    [Fact]
    public void Disposing_a_subscription_again_off_the_loops_thread_is_still_a_fault()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var subscription = source.Subscribe(new RecordingObserver<int>());
        subscription.Dispose();

        var thrown = OtherThread.Catch(subscription.Dispose);

        var caught = Assert.IsType<OahuFaultException>(thrown);
        Assert.Contains("disposed off its loop's thread", caught.Message);
        Assert.Equal(caught.Message, Assert.Single(host.Sink.Faults).Message);

        // Again on the loop's thread, it does nothing.
        subscription.Dispose();
        Assert.Single(host.Sink.Faults);
    }

    [Theory]
    [InlineData(StateSourceLoopTests.LoopEnd.Stopped)]
    [InlineData(StateSourceLoopTests.LoopEnd.Faulted)]
    [InlineData(StateSourceLoopTests.LoopEnd.Disposed)]
    public void After_the_loop_ends_a_publish_does_nothing_and_a_subscribe_succeeds_and_receives_nothing(
        StateSourceLoopTests.LoopEnd end)
    {
        var host = new LoopHarness();
        try
        {
            var source = new EventSource<int>();
            var observer = new RecordingObserver<int>();
            using var subscription = source.Subscribe(observer);
            switch (end)
            {
                case StateSourceLoopTests.LoopEnd.Stopped:
                    host.Dispatcher.Mode = PostMode.Refuses;
                    source.Publish(0);
                    Assert.True(host.Loop.IsStopped);
                    host.Dispatcher.Mode = PostMode.Queues;
                    break;
                case StateSourceLoopTests.LoopEnd.Faulted:
                    host.Loop.RaiseFault(new InvalidOperationException("Elsewhere."));
                    break;
                case StateSourceLoopTests.LoopEnd.Disposed:
                    host.Dispose();
                    break;
            }

            var faults = host.Sink.Faults.Count;
            var posted = host.Dispatcher.PostedCount;

            var late = new RecordingObserver<int>();
            using var lateSubscription = source.Subscribe(late);
            source.Publish(1);

            Assert.Equal(posted, host.Dispatcher.PostedCount);
            Assert.Equal(faults, host.Sink.Faults.Count);
            Assert.Empty(observer.Values);
            Assert.Empty(late.Values);

            // On another thread they are still faults.
            Assert.IsType<OahuFaultException>(OtherThread.Catch(() => source.Publish(2)));
            Assert.IsType<OahuFaultException>(OtherThread.Catch(() => source.Subscribe(late)));
            Assert.Equal(faults + 2, host.Sink.Faults.Count);
        }
        finally
        {
            host.Dispose();
        }
    }
}

using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

public sealed class EventSourceTests
{
    private readonly List<string> _log = [];

    [Fact]
    public void An_occurrence_reaches_observers_in_a_later_turn_never_during_Publish()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        source.Publish(1);

        Assert.Empty(observer.Values);
        host.Dispatcher.RunPosted();
        Assert.Equal([1], observer.Values);
        Assert.Equal(0, observer.Completions);
        Assert.Equal(0, observer.Errors);
    }

    [Fact]
    public void Each_observer_receives_each_occurrence_once_in_the_order_published()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        using var a = source.Subscribe(new RecordingObserver<int>("a", _log));
        using var b = source.Subscribe(new RecordingObserver<int>("b", _log));

        source.Publish(1);
        source.Publish(2);
        host.Dispatcher.RunPosted();
        source.Publish(3);
        host.Dispatcher.RunPosted();

        Assert.Equal(["a:1", "b:1", "a:2", "b:2", "a:3", "b:3"], _log);
    }

    [Fact]
    public void An_observer_subscribed_between_two_publishes_receives_only_the_second()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var early = new RecordingObserver<int>();
        var late = new RecordingObserver<int>();
        using var earlySubscription = source.Subscribe(early);

        source.Publish(1);
        using var lateSubscription = source.Subscribe(late);
        source.Publish(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([1, 2], early.Values);
        Assert.Equal([2], late.Values);
    }

    [Theory]
    [InlineData(128)]
    [InlineData(256)]
    public void Queued_occurrences_skip_the_remaining_observers_after_the_first_late_subscription(int count)
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var early = new RecordingObserver<int>();
        source.Subscribe(early);
        for (var i = 0; i < count; i++)
            source.Publish(i);

        var late = new RecordingObserver<int>[count];
        for (var i = 0; i < count; i++)
        {
            late[i] = new RecordingObserver<int>();
            source.Subscribe(late[i]);
        }

        host.Dispatcher.RunPosted();

        Assert.Equal(Enumerable.Range(0, count), early.Values);
        Assert.All(late, observer => Assert.Empty(observer.Values));
        // Each occurrence inspects the early observer, then stops at the first late one.
        Assert.Equal(2L * count, source.EligibilityChecks);

        source.Publish(count);
        host.Dispatcher.RunPosted();

        Assert.Equal(Enumerable.Range(0, count + 1), early.Values);
        Assert.All(late, observer => Assert.Equal([count], observer.Values));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_batch_stops_inspecting_observers_that_disposed_themselves_on_its_first_occurrence(bool keepOne)
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        const int count = 256;
        var calls = 0;
        for (var i = 0; i < count; i++)
        {
            IDisposable? own = null;
            own = source.Subscribe(new RecordingObserver<int>(then: _ =>
            {
                calls++;
                own!.Dispose();
            }));
        }

        var survivor = new RecordingObserver<int>();
        using var subscription = keepOne ? source.Subscribe(survivor) : null;
        for (var i = 0; i < count; i++)
            source.Publish(i);
        host.Dispatcher.RunPosted();

        Assert.Equal(count, calls);
        Assert.Equal(Enumerable.Range(0, keepOne ? count : 0), survivor.Values);
        Assert.Equal(keepOne ? 2L * count : count, source.EligibilityChecks);
        Assert.Equal(0, source.PendingCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Removing_one_late_subscription_per_occurrence_visits_only_that_node(bool fromEnd)
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        const int count = 1024;
        var late = new IDisposable[count];
        var early = new RecordingObserver<int>(then: i => late[fromEnd ? count - 1 - i : i].Dispose());
        using var subscription = source.Subscribe(early);
        for (var i = 0; i < count; i++)
            source.Publish(i);

        var observer = new CountingObserver<int>();
        for (var i = 0; i < count; i++)
            late[i] = source.Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.Equal(Enumerable.Range(0, count), early.Values);
        Assert.Equal(0, observer.Count);
        Assert.Equal(1, source.ObserverCount);
        // One direct unlink per occurrence. The delivery sees the early observer and at most one late one.
        Assert.Equal(count, source.RemovalChecks);
        Assert.InRange(source.EligibilityChecks + source.RemovalChecks, 2L * count, 3L * count);
    }

    [Fact]
    public void Unlinking_the_next_two_observers_preserves_the_order_of_the_remaining_observers()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        IDisposable? next = null, after = null;
        using var first = source.Subscribe(new RecordingObserver<int>("first", _log, _ =>
        {
            next!.Dispose();
            after!.Dispose();
        }));
        next = source.Subscribe(new RecordingObserver<int>("next", _log));
        after = source.Subscribe(new RecordingObserver<int>("after", _log));
        using var last = source.Subscribe(new RecordingObserver<int>("last", _log));

        source.Publish(1);
        source.Publish(2);
        host.Dispatcher.RunPosted();

        Assert.Equal(["first:1", "last:1", "first:2", "last:2"], _log);
    }

    [Fact]
    public void Unlinking_during_a_callback_keeps_the_late_subscription_and_its_reentrant_publish()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var late = new RecordingObserver<int>();
        IDisposable? first = null;
        first = source.Subscribe(new RecordingObserver<int>(then: _ =>
        {
            first!.Dispose();
            source.Subscribe(late);
            source.Publish(3);
        }));

        source.Publish(1);
        source.Publish(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([3], late.Values);
        Assert.Equal(0, source.PendingCount);
    }

    [Fact]
    public void An_observer_subscribed_during_a_delivery_receives_only_what_is_published_after_it_subscribed()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var late = new RecordingObserver<int>();
        IDisposable? lateSubscription = null;
        using var subscription = source.Subscribe(
            new RecordingObserver<int>(then: _ => lateSubscription ??= source.Subscribe(late)));

        // 2 is still pending when the first observer, receiving 1, subscribes the late one.
        source.Publish(1);
        source.Publish(2);
        host.Dispatcher.RunPosted();

        Assert.NotNull(lateSubscription);
        Assert.Empty(late.Values);

        source.Publish(3);
        host.Dispatcher.RunPosted();

        Assert.Equal([3], late.Values);
        lateSubscription.Dispose();
    }

    [Fact]
    public void Equal_occurrences_are_two_deliveries()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        source.Publish(5);
        source.Publish(5);
        host.Dispatcher.RunPosted();
        source.Publish(5);
        host.Dispatcher.RunPosted();

        Assert.Equal([5, 5, 5], observer.Values);
    }

    [Fact]
    public void Each_OahuUnit_occurrence_is_delivered()
    {
        using var host = new LoopHarness();
        var source = new EventSource<OahuUnit>();
        var observer = new RecordingObserver<OahuUnit>();
        using var subscription = source.Subscribe(observer);

        source.Publish(OahuUnit.Value);
        source.Publish(OahuUnit.Value);
        host.Dispatcher.RunPosted();

        Assert.Equal([OahuUnit.Value, OahuUnit.Value], observer.Values);
    }

    [Fact]
    public void A_publish_with_no_observers_goes_to_no_one_and_queues_nothing()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();

        source.Publish(1);
        Assert.Equal(0, host.Dispatcher.PostedCount);

        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();
        Assert.Empty(observer.Values);
    }

    [Fact]
    public void A_publish_from_an_observer_is_delivered_later_in_the_same_turn_after_the_entries_already_queued()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var other = new StateSource<int>(0);
        using var first = source.Subscribe(new RecordingObserver<int>("first", _log, value =>
        {
            if (value == 1)
                source.Publish(2);
        }));
        using var second = source.Subscribe(new RecordingObserver<int>("second", _log));
        using var otherSubscription = other.Subscribe(new RecordingObserver<int>("other", _log));
        _log.Clear();

        source.Publish(1);
        other.Set(1);
        host.Dispatcher.RunNext();

        Assert.Equal(["first:1", "second:1", "other:1", "first:2", "second:2"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_publish_from_an_observer_to_a_source_already_queued_is_delivered_at_that_sources_place()
    {
        using var host = new LoopHarness();
        var a = new EventSource<int>();
        var b = new EventSource<int>();
        var c = new EventSource<int>();
        using var aSubscription = a.Subscribe(new RecordingObserver<int>("a", _log, _ => b.Publish(2)));
        using var bSubscription = b.Subscribe(new RecordingObserver<int>("b", _log));
        using var cSubscription = c.Subscribe(new RecordingObserver<int>("c", _log));

        a.Publish(1);
        b.Publish(1);
        c.Publish(1);
        host.Dispatcher.RunNext();

        Assert.Equal(["a:1", "b:1", "b:2", "c:1"], _log);
    }

    [Fact]
    public void A_subscription_disposed_between_publish_and_turn_receives_nothing_and_disposing_again_does_nothing()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var observer = new RecordingObserver<int>();
        var subscription = source.Subscribe(observer);
        using var other = source.Subscribe(new RecordingObserver<int>());

        source.Publish(1);
        subscription.Dispose();
        subscription.Dispose();
        host.Dispatcher.RunPosted();

        Assert.Empty(observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Disposing_a_subscription_twice_leaves_the_other_observers_subscribed()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var subscription = source.Subscribe(new RecordingObserver<int>());
        var other = new RecordingObserver<int>();
        using var otherSubscription = source.Subscribe(other);

        subscription.Dispose();
        subscription.Dispose();
        source.Publish(1);
        host.Dispatcher.RunPosted();

        Assert.Equal([1], other.Values);
    }

    [Fact]
    public void An_observer_that_disposes_its_own_subscription_during_its_callback_receives_nothing_more()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        IDisposable? own = null;
        own = source.Subscribe(new RecordingObserver<int>("own", _log, _ => own!.Dispose()));
        using var other = source.Subscribe(new RecordingObserver<int>("other", _log));

        source.Publish(1);
        source.Publish(2);
        host.Dispatcher.RunPosted();

        Assert.Equal(["own:1", "other:1", "other:2"], _log);
    }

    [Fact]
    public void A_subscription_disposed_during_a_delivery_is_not_held_by_the_source_after_it()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();

        var subscription = SubscribeDisposingInCallback(source, host);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(subscription.IsAlive);
        GC.KeepAlive(source);
    }

    [Fact]
    public void A_throwing_observer_stops_delivery_to_the_remaining_observers()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var fault = new InvalidOperationException("The observer broke.");
        using var first = source.Subscribe(new RecordingObserver<int>("first", _log, _ => throw fault));
        using var second = source.Subscribe(new RecordingObserver<int>("second", _log));

        source.Publish(1);
        var escaped = Record.Exception(host.Dispatcher.RunNext);

        Assert.Null(escaped);
        Assert.Equal(["first:1"], _log);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.True(host.Loop.IsFaulted);
    }

    [Fact]
    public void A_throwing_observer_stops_before_an_observer_that_would_pump_the_dispatcher()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var fault = new InvalidOperationException("The observer broke.");
        using var first = source.Subscribe(new RecordingObserver<int>("throws", _log, _ => throw fault));
        using var second = source.Subscribe(new RecordingObserver<int>("modal", _log, _ => host.Dispatcher.RunPosted()));
        using var third = source.Subscribe(new RecordingObserver<int>("after", _log));

        source.Publish(1);
        host.Dispatcher.RunNext();

        Assert.Same(fault, host.Sink.TakeEnd());
        Assert.Equal(["throws:1"], _log);
        Assert.False(host.Loop.IsTurnRunning);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference SubscribeDisposingInCallback(EventSource<int> source, LoopHarness host)
    {
        IDisposable? own = null;
        own = source.Subscribe(new RecordingObserver<int>(then: _ => own!.Dispose()));
        source.Publish(1);
        host.Dispatcher.RunPosted();
        return new WeakReference(own);
    }

    [Fact]
    public void A_publish_and_its_delivery_in_steady_state_allocate_nothing()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var observer = new CountingObserver<int>();
        using var first = source.Subscribe(observer);
        using var second = source.Subscribe(new CountingObserver<int>());
        var published = 0;

        var allocated = Allocations.Smallest(() =>
        {
            source.Publish(1);
            source.Publish(1);
            published += 2;
            host.Dispatcher.RunPosted();
        });

        Assert.Equal(0, allocated);
        Assert.Equal(published, observer.Count);
    }
}

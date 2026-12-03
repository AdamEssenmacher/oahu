using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

public sealed class StateSourceTests
{
    private readonly List<string> _log = [];

    [Fact]
    public void A_new_observer_receives_the_current_value_during_Subscribe()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(7);
        var observer = new RecordingObserver<int>();

        using var subscription = source.Subscribe(observer);

        Assert.Equal([7], observer.Values);
        Assert.Equal(7, source.Current);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_set_changes_Current_at_once_and_reaches_observers_in_a_later_turn()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        source.Set(1);

        Assert.Equal(1, source.Current);
        Assert.Equal([0], observer.Values);
        host.Dispatcher.RunPosted();
        Assert.Equal([0, 1], observer.Values);
        Assert.Equal(0, observer.Completions);
        Assert.Equal(0, observer.Errors);
    }

    [Fact]
    public void A_drained_turn_delivers_too()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        source.Set(1);
        host.Loop.Drain();

        Assert.Equal([0, 1], observer.Values);
    }

    [Fact]
    public void Several_sets_between_turns_deliver_only_the_last()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        source.Set(1);
        source.Set(2);
        source.Set(3);

        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal([0, 3], observer.Values);
    }

    [Fact]
    public void A_change_and_its_reversal_before_a_turn_deliver_nothing()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        source.Set(1);
        source.Set(0);
        host.Dispatcher.RunPosted();

        Assert.Equal([0], observer.Values);
    }

    [Fact]
    public void Setting_a_value_equal_to_Current_changes_nothing_and_queues_nothing()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(5);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        source.Set(5);

        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(5, source.Current);
        Assert.Equal([5], observer.Values);
    }

    [Fact]
    public void A_source_with_no_observers_queues_nothing()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);

        source.Set(1);

        Assert.Equal(1, source.Current);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void Each_observer_receives_a_value_only_when_it_differs_from_the_last_one_it_received()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var early = new RecordingObserver<int>();
        var late = new RecordingObserver<int>();
        using var earlySubscription = source.Subscribe(early);

        source.Set(1);
        using var lateSubscription = source.Subscribe(late);
        host.Dispatcher.RunPosted();

        Assert.Equal([0, 1], early.Values);
        Assert.Equal([1], late.Values);
    }

    [Fact]
    public void Sources_deliver_in_the_order_they_first_changed_since_the_last_turn()
    {
        using var host = new LoopHarness();
        var a = new StateSource<int>(0);
        var b = new StateSource<int>(0);
        using var aSubscription = a.Subscribe(new RecordingObserver<int>("a", _log));
        using var bSubscription = b.Subscribe(new RecordingObserver<int>("b", _log));
        _log.Clear();

        b.Set(1);
        a.Set(1);
        b.Set(2);
        host.Dispatcher.RunPosted();
        a.Set(2);
        b.Set(3);
        host.Dispatcher.RunPosted();

        Assert.Equal(["b:2", "a:1", "a:2", "b:3"], _log);
    }

    [Fact]
    public void A_change_made_while_a_source_has_no_observers_does_not_count_towards_the_order()
    {
        using var host = new LoopHarness();
        var a = new StateSource<int>(0);
        var b = new StateSource<int>(0);
        using var bSubscription = b.Subscribe(new RecordingObserver<int>("b", _log));
        _log.Clear();

        // a changes first, but with no observers; its first change that counts comes after b's.
        a.Set(1);
        b.Set(1);
        using var aSubscription = a.Subscribe(new RecordingObserver<int>("a", _log));
        a.Set(2);
        host.Dispatcher.RunPosted();

        Assert.Equal(["a:1", "b:1", "a:2"], _log);
    }

    [Fact]
    public void A_set_after_the_last_observer_detaches_during_delivery_does_not_reserve_a_queue_position()
    {
        using var host = new LoopHarness();
        var a = new StateSource<int>(0);
        var b = new StateSource<int>(0);
        IDisposable? original = null;
        IDisposable? replacement = null;
        using var bSubscription = b.Subscribe(new RecordingObserver<int>("b", _log));
        original = a.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value == 1)
            {
                original!.Dispose();
                a.Set(2);
                b.Set(1);
                replacement = a.Subscribe(new RecordingObserver<int>("a", _log));
                a.Set(3);
            }
        }));
        _log.Clear();

        a.Set(1);
        host.Dispatcher.RunPosted();

        Assert.Equal(["a:2", "b:1", "a:3"], _log);
        replacement!.Dispose();
    }

    [Fact]
    public void Disposing_a_subscription_before_the_turn_stops_delivery_to_it()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        var subscription = source.Subscribe(observer);

        source.Set(1);
        subscription.Dispose();
        host.Dispatcher.RunPosted();
        source.Set(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([0], observer.Values);
    }

    [Fact]
    public void Disposing_a_subscription_again_does_nothing()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        var subscription = source.Subscribe(observer);
        using var other = source.Subscribe(new RecordingObserver<int>());

        subscription.Dispose();
        subscription.Dispose();
        source.Set(1);
        host.Dispatcher.RunPosted();

        Assert.Equal([0], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_observer_that_disposes_another_during_a_turn_stops_delivery_to_it_at_once()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        IDisposable? second = null;
        using var first = source.Subscribe(new RecordingObserver<int>("first", _log, value =>
        {
            if (value == 1)
                second!.Dispose();
        }));
        var secondObserver = new RecordingObserver<int>("second", _log);
        second = source.Subscribe(secondObserver);
        using var third = source.Subscribe(new RecordingObserver<int>("third", _log));
        _log.Clear();

        source.Set(1);
        host.Dispatcher.RunPosted();
        source.Set(2);
        host.Dispatcher.RunPosted();

        Assert.Equal(["first:1", "third:1", "first:2", "third:2"], _log);
        Assert.Equal([0], secondObserver.Values);
    }

    [Fact]
    public void An_observer_that_disposes_its_own_subscription_during_its_callback_receives_nothing_more()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        IDisposable? own = null;
        var observer = new RecordingObserver<int>("own", _log, value =>
        {
            if (value == 1)
            {
                own!.Dispose();
                source.Set(2);
            }
        });
        own = source.Subscribe(observer);
        using var other = source.Subscribe(new RecordingObserver<int>("other", _log));
        _log.Clear();

        source.Set(1);
        host.Dispatcher.RunPosted();

        Assert.Equal(["own:1", "other:1", "other:2"], _log);
        Assert.Equal([0, 1], observer.Values);
    }

    [Fact]
    public void A_set_from_an_observer_is_delivered_later_in_the_same_turn_and_each_observer_sees_the_values_in_order()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var other = new StateSource<int>(0);
        using var first = source.Subscribe(new RecordingObserver<int>("first", _log, value =>
        {
            if (value == 1)
                source.Set(2);
        }));
        using var second = source.Subscribe(new RecordingObserver<int>("second", _log));
        using var otherSubscription = other.Subscribe(new RecordingObserver<int>("other", _log));
        _log.Clear();

        source.Set(1);
        other.Set(1);
        host.Dispatcher.RunNext();

        // The second observer still receives 1, the value the delivery started with; then both receive 2, after the
        // entry already queued.
        Assert.Equal(["first:1", "second:1", "other:1", "first:2", "second:2"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_change_and_its_reversal_from_an_observer_deliver_nothing_more()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        using var first = source.Subscribe(new RecordingObserver<int>("first", _log, value =>
        {
            if (value == 1)
            {
                source.Set(2);
                source.Set(1);
            }
        }));
        using var second = source.Subscribe(new RecordingObserver<int>("second", _log));
        _log.Clear();

        source.Set(1);
        host.Dispatcher.RunPosted();

        Assert.Equal(["first:1", "second:1"], _log);
    }

    [Fact]
    public void An_observer_subscribed_during_a_delivery_receives_the_current_value_and_nothing_older()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var late = new RecordingObserver<int>("late", _log);
        IDisposable? lateSubscription = null;
        using var first = source.Subscribe(new RecordingObserver<int>("first", _log, value =>
        {
            if (value == 1)
            {
                source.Set(2);
                lateSubscription = source.Subscribe(late);
            }
        }));
        using var second = source.Subscribe(new RecordingObserver<int>("second", _log));
        _log.Clear();

        source.Set(1);
        host.Dispatcher.RunPosted();

        Assert.Equal(["first:1", "late:2", "second:1", "first:2", "second:2"], _log);
        Assert.Equal([2], late.Values);
        lateSubscription!.Dispose();
    }

    [Fact]
    public void An_observer_that_throws_is_a_fault_for_each_observer_and_the_others_still_receive_the_value()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var firstFault = new InvalidOperationException("First.");
        var thirdFault = new InvalidOperationException("Third.");
        using var first = source.Subscribe(new RecordingObserver<int>("first", _log, value =>
        {
            if (value == 1)
                throw firstFault;
        }));
        var secondObserver = new RecordingObserver<int>("second", _log);
        using var second = source.Subscribe(secondObserver);
        using var third = source.Subscribe(new RecordingObserver<int>("third", _log, value =>
        {
            if (value == 1)
                throw thirdFault;
        }));
        _log.Clear();

        source.Set(1);
        var escaped = Record.Exception(host.Dispatcher.RunNext);

        Assert.Null(escaped);
        Assert.Equal(["first:1", "second:1", "third:1"], _log);
        Assert.Equal([firstFault, thirdFault], host.Sink.Faults);
        Assert.True(host.Loop.IsFaulted);
        Assert.Same(firstFault, Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext).InnerException);
    }

    [Fact]
    public void One_exception_instance_thrown_by_two_observers_is_reported_once()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var fault = new InvalidOperationException("Cached.");
        using var first = source.Subscribe(new RecordingObserver<int>("first", _log, value =>
        {
            if (value == 1)
                throw fault;
        }));
        using var second = source.Subscribe(new RecordingObserver<int>("second", _log, value =>
        {
            if (value == 1)
                throw fault;
        }));
        using var third = source.Subscribe(new RecordingObserver<int>("third", _log));
        _log.Clear();

        source.Set(1);
        host.Dispatcher.RunNext();

        Assert.Equal(["first:1", "second:1", "third:1"], _log);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void An_observer_that_lets_this_loops_own_thread_check_go_adds_no_second_report()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var other = new StateSource<int>(0);
        using var otherSubscription = other.Subscribe(new RecordingObserver<int>());
        Exception? thrownToObserver = null;
        using var first = source.Subscribe(new RecordingObserver<int>("first", _log, value =>
        {
            if (value != 1)
                return;
            thrownToObserver = OtherThread.Catch(() => other.Set(1));
            throw thrownToObserver!;
        }));
        using var second = source.Subscribe(new RecordingObserver<int>("second", _log));
        _log.Clear();

        source.Set(1);
        host.Dispatcher.RunNext();

        // The thread check reported its fault when it threw; the observer letting it go reports nothing more.
        Assert.IsType<OahuFaultException>(thrownToObserver);
        Assert.Equal(["first:1", "second:1"], _log);
        var fault = Assert.Single(host.Sink.Faults);
        Assert.NotSame(thrownToObserver, fault);
        Assert.Equal(thrownToObserver!.Message, fault.Message);
    }

    [Fact]
    public void A_subscription_disposed_during_the_delivery_comparison_receives_no_callback()
    {
        using var host = new LoopHarness();
        Action? comparing = null;
        var first = new Compared(0, () => comparing?.Invoke());
        var next = new Compared(1, () => { });
        var source = new StateSource<Compared>(first);
        var observer = new RecordingObserver<Compared>();
        using var subscription = source.Subscribe(observer);
        var other = new RecordingObserver<Compared>();
        using var otherSubscription = source.Subscribe(other);

        source.Set(next);
        comparing = subscription.Dispose;
        host.Dispatcher.RunPosted();

        Assert.Single(observer.Values);
        Assert.Same(next, other.Values[1]);
        Assert.Empty(host.Sink.Faults);
    }

    internal sealed record Compared(int Value, Action Comparing)
    {
        public bool Equals(Compared? other)
        {
            Comparing();
            return other is not null && Value == other.Value;
        }

        public override int GetHashCode() => Value;
    }

    [Fact]
    public void A_values_Equals_that_throws_in_a_delivery_is_a_fault_for_that_observer_and_the_others_still_receive_the_value()
    {
        using var host = new LoopHarness();
        var fuse = new Fuse();
        var source = new StateSource<Fragile>(new Fragile(0, fuse));
        var observers = new[]
        {
            new RecordingObserver<Fragile>("first", _log),
            new RecordingObserver<Fragile>("second", _log),
            new RecordingObserver<Fragile>("third", _log),
        };
        var subscriptions = observers.Select(source.Subscribe).ToList();
        _log.Clear();

        // The set compares once, then the delivery once for each observer: the second observer's comparison throws.
        fuse.ThrowOnCall(3);
        source.Set(new Fragile(1, fuse));
        var escaped = Record.Exception(host.Dispatcher.RunNext);

        Assert.Null(escaped);
        Assert.Equal(["first:1", "third:1"], _log);
        Assert.Same(fuse.Thrown, Assert.Single(host.Sink.Faults));

        // The loop is faulted and delivers nothing more. Running the source's delivery by hand, as a loop that lived on
        // would, shows the second observer's last value is still 0: a set back to 0 reaches the others and not it, and
        // the next change reaches everyone.
        _log.Clear();
        source.Set(new Fragile(0, fuse));
        ((IOahuLoopEntry)source).Run();
        Assert.Equal(["first:0", "third:0"], _log);

        _log.Clear();
        source.Set(new Fragile(2, fuse));
        ((IOahuLoopEntry)source).Run();
        Assert.Equal(["first:2", "second:2", "third:2"], _log);
        subscriptions.ForEach(subscription => subscription.Dispose());
    }

    [Fact]
    public void A_values_Equals_that_throws_in_Set_goes_to_the_caller_and_changes_and_queues_nothing()
    {
        using var host = new LoopHarness();
        var fuse = new Fuse();
        var initial = new Fragile(0, fuse);
        var source = new StateSource<Fragile>(initial);
        var observer = new RecordingObserver<Fragile>();
        using var subscription = source.Subscribe(observer);

        fuse.ThrowOnCall(1);
        var thrown = Record.Exception(() => source.Set(new Fragile(1, fuse)));

        Assert.Same(fuse.Thrown, thrown);
        Assert.Same(initial, source.Current);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
        Assert.False(host.Loop.IsFaulted);

        source.Set(new Fragile(2, fuse));
        host.Dispatcher.RunPosted();
        Assert.Equal([0, 2], observer.Values.Select(value => value.N));
    }

    [Fact]
    public void A_set_made_by_an_observer_during_its_replay_reaches_it_in_the_next_turn()
    {
        using var host = new LoopHarness();
        StateSource<int> source = null!;
        var observer = new RecordingObserver<int>(then: value =>
        {
            if (value == 1)
                source.Set(2);
        });
        source = new StateSource<int>(1);

        // The subscription is in place before the replay, so the set made during it is queued for this observer.
        using var subscription = source.Subscribe(observer);
        Assert.Equal([1], observer.Values);

        host.Dispatcher.RunPosted();
        Assert.Equal([1, 2], observer.Values);
    }

    [Fact]
    public void The_set_that_binds_a_source_compares_the_value_once()
    {
        using var host = new LoopHarness();
        var fuse = new Fuse();
        var source = new StateSource<Fragile>(new Fragile(0, fuse));

        // A second comparison in this set would throw after the source had bound, leaving it bound and unchanged.
        fuse.ThrowOnCall(2);
        source.Set(new Fragile(1, fuse));

        Assert.Null(fuse.Thrown);
        Assert.Equal(1, source.Current.N);
    }

    [Fact]
    public void A_values_Equals_that_throws_in_Set_before_binding_goes_to_the_caller_and_changes_and_binds_nothing()
    {
        var fuse = new Fuse();
        var initial = new Fragile(0, fuse);
        var source = new StateSource<Fragile>(initial);

        // On a thread with no loop.
        fuse.ThrowOnCall(1);
        var thrown = OtherThread.Catch(() => source.Set(new Fragile(1, fuse)));
        Assert.Same(fuse.Thrown, thrown);
        Assert.Same(initial, source.Current);

        // On a thread with a loop: it does not bind, so another thread's loop can still bind the source.
        using (var host = new LoopHarness())
        {
            fuse.ThrowOnCall(1);
            thrown = Record.Exception(() => source.Set(new Fragile(1, fuse)));
            Assert.Same(fuse.Thrown, thrown);
            Assert.Same(initial, source.Current);
            Assert.Equal(0, host.Dispatcher.PostedCount);
            Assert.Empty(host.Sink.Faults);
        }

        var observer = new RecordingObserver<Fragile>();
        IReadOnlyList<Exception>? faultsThere = null;
        OtherThread.Run(() =>
        {
            using var there = new LoopHarness();
            source.Subscribe(observer).Dispose();
            faultsThere = there.Sink.Faults;
        });
        Assert.Same(initial, Assert.Single(observer.Values));
        Assert.Empty(faultsThere!);
    }

    [Fact]
    public void An_observer_that_throws_during_Subscribe_is_a_fault_and_is_not_thrown_to_the_subscriber()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var fault = new InvalidOperationException("The observer broke.");

        var subscription = source.Subscribe(new RecordingObserver<int>(then: _ => throw fault));

        Assert.NotNull(subscription);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.True(host.Loop.IsFaulted);
        subscription.Dispose();
    }

    [Fact]
    public void The_end_of_the_app_run_by_a_nested_run_loop_in_an_observer_goes_out_of_the_turn()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var fault = new InvalidOperationException("The observer broke.");
        using var first = source.Subscribe(new RecordingObserver<int>("throws", _log, value =>
        {
            if (value == 1)
                throw fault;
        }));
        using var second = source.Subscribe(new RecordingObserver<int>("modal", _log, value =>
        {
            if (value == 1)
                host.Dispatcher.RunPosted();
        }));
        using var third = source.Subscribe(new RecordingObserver<int>("after", _log));
        _log.Clear();

        source.Set(1);
        var end = Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext);

        Assert.Same(fault, end.InnerException);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.Equal(["throws:1", "modal:1"], _log);
        Assert.False(host.Loop.IsTurnRunning);
    }

    [Fact]
    public void A_fault_exception_from_another_loop_in_an_observer_is_a_fault_here_and_the_others_still_receive_the_value()
    {
        using var host = new LoopHarness();
        using var elsewhere = new ForeignLoop();
        var source = new StateSource<int>(0);
        Exception? thrownToObserver = null;
        using var first = source.Subscribe(new RecordingObserver<int>("first", _log, value =>
        {
            if (value != 1)
                return;
            thrownToObserver = Record.Exception(() => elsewhere.Source.Set(1));
            throw thrownToObserver!;
        }));
        using var second = source.Subscribe(new RecordingObserver<int>("second", _log));
        _log.Clear();

        source.Set(1);
        var escaped = Record.Exception(host.Dispatcher.RunNext);

        Assert.Null(escaped);
        Assert.IsType<OahuFaultException>(thrownToObserver);
        Assert.Equal(["first:1", "second:1"], _log);
        Assert.Same(thrownToObserver, Assert.Single(host.Sink.Faults));
        Assert.True(host.Loop.IsFaulted);
        Assert.Single(elsewhere.Harness.Sink.Faults);
    }

    [Fact]
    public void A_fault_exception_from_another_loop_during_Subscribe_is_a_fault_here_and_not_thrown_to_the_subscriber()
    {
        using var host = new LoopHarness();
        using var elsewhere = new ForeignLoop();
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>(then: _ => elsewhere.Source.Set(1));

        IDisposable? subscription = null;
        var escaped = Record.Exception(() => subscription = source.Subscribe(observer));

        Assert.Null(escaped);
        Assert.NotNull(subscription);
        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.True(host.Loop.IsFaulted);
        Assert.Equal([0], observer.Values);
        subscription.Dispose();
    }

    [Fact]
    public void The_end_of_the_app_run_by_a_nested_run_loop_during_Subscribe_goes_out_of_it_and_subscribes_nothing()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var fault = new InvalidOperationException("Elsewhere.");
        host.Loop.RaiseFault(fault);
        var modal = new RecordingObserver<int>(then: _ => host.Dispatcher.RunPosted());

        var end = Assert.Throws<OahuFaultException>(() => source.Subscribe(modal));

        Assert.Same(fault, end.InnerException);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));

        // The loop is faulted and delivers nothing more. Running the source's delivery by hand, as a loop that lived on
        // would, shows that the observer is not subscribed.
        var watcher = new RecordingObserver<int>();
        using var subscription = source.Subscribe(watcher);
        source.Set(1);
        ((IOahuLoopEntry)source).Run();
        Assert.Equal([0], modal.Values);
        Assert.Equal([0, 1], watcher.Values);
    }

    [Fact]
    public void When_the_end_of_the_app_leaves_a_delivery_the_observers_after_it_miss_the_value_and_the_source_stays_consistent()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var fault = new InvalidOperationException("The observer broke.");
        using var first = source.Subscribe(new RecordingObserver<int>("throws", _log, value =>
        {
            if (value == 1)
                throw fault;
        }));
        using var second = source.Subscribe(new RecordingObserver<int>("modal", _log, value =>
        {
            if (value == 1)
                host.Dispatcher.RunPosted();
        }));
        using var third = source.Subscribe(new RecordingObserver<int>("after", _log));
        _log.Clear();

        source.Set(1);
        Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext);
        Assert.Equal(["throws:1", "modal:1"], _log);

        // The loop is faulted and delivers nothing more. Running the source's delivery by hand, as a loop that lived on
        // would, shows the source was left consistent: the value "after" last received is 0, so a set back to 0
        // reaches only the others, and the next change reaches everyone.
        _log.Clear();
        source.Set(0);
        ((IOahuLoopEntry)source).Run();
        Assert.Equal(["throws:0", "modal:0"], _log);

        _log.Clear();
        source.Set(2);
        ((IOahuLoopEntry)source).Run();
        Assert.Equal(["throws:2", "modal:2", "after:2"], _log);
    }

    [Fact]
    public void Setting_an_equal_value_allocates_nothing()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(1);
        using var subscription = source.Subscribe(new CountingObserver<int>());

        var allocated = Allocations.Smallest(() => source.Set(1));

        Assert.Equal(0, allocated);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_set_and_its_delivery_in_steady_state_allocate_nothing()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var observer = new CountingObserver<int>();
        using var first = source.Subscribe(observer);
        using var second = source.Subscribe(new CountingObserver<int>());
        var next = 0;

        var allocated = Allocations.Smallest(() =>
        {
            source.Set(++next);
            host.Dispatcher.RunPosted();
        });

        Assert.Equal(0, allocated);
        Assert.Equal(next + 1, observer.Count);
    }

    [Fact]
    public void A_long_set_and_its_delivery_and_an_equal_set_allocate_nothing()
    {
        using var host = new LoopHarness();
        var source = new StateSource<long>(0);
        var observer = new CountingObserver<long>();
        using var subscription = source.Subscribe(observer);
        var next = 0L;

        var rounds = Allocations.Smallest(() =>
        {
            source.Set(++next);
            host.Dispatcher.RunPosted();
        });
        var equal = Allocations.Smallest(() => source.Set(next));

        Assert.Equal(0, rounds);
        Assert.Equal(0, equal);
        Assert.Equal(next + 1, observer.Count);
    }

    [Fact]
    public void A_string_set_and_its_delivery_and_an_equal_set_allocate_nothing()
    {
        using var host = new LoopHarness();
        string[] values = ["first", "second"];
        var source = new StateSource<string>(values[0]);
        var observer = new CountingObserver<string>();
        using var subscription = source.Subscribe(observer);
        var next = 0;

        var rounds = Allocations.Smallest(() =>
        {
            source.Set(values[++next & 1]);
            host.Dispatcher.RunPosted();
        });
        var equal = Allocations.Smallest(() => source.Set(values[next & 1]));

        Assert.Equal(0, rounds);
        Assert.Equal(0, equal);
        Assert.Equal(next + 1, observer.Count);
    }

    [Fact]
    public void A_struct_value_is_delivered_when_it_differs()
    {
        using var host = new LoopHarness();
        var source = new StateSource<Point>(new Point(0, 0));
        var observer = new RecordingObserver<Point>();
        using var subscription = source.Subscribe(observer);

        source.Set(new Point(0, 0));
        Assert.Equal(0, host.Dispatcher.PostedCount);
        source.Set(new Point(1, 2));
        host.Dispatcher.RunPosted();

        Assert.Equal([new Point(0, 0), new Point(1, 2)], observer.Values);
    }

    [Fact]
    public void A_double_compares_as_CSharp_compares_it()
    {
        using var host = new LoopHarness();
        var source = new StateSource<double>(double.NaN);
        var observer = new RecordingObserver<double>();
        using var subscription = source.Subscribe(observer);

        source.Set(-double.NaN);
        source.Set(0.0);
        host.Dispatcher.RunPosted();
        source.Set(-0.0);

        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal([double.NaN, 0.0], observer.Values);
    }

    [Fact]
    public void A_nullable_reference_value_can_be_null()
    {
        using var host = new LoopHarness();
        var source = new StateSource<string?>(null);
        var observer = new RecordingObserver<string?>();
        using var subscription = source.Subscribe(observer);

        source.Set("a");
        source.Set(null);
        host.Dispatcher.RunPosted();
        source.Set("a");
        host.Dispatcher.RunPosted();
        source.Set(null);
        host.Dispatcher.RunPosted();

        Assert.Equal([null, "a", null], observer.Values);
        Assert.Null(source.Current);
    }

    [Fact]
    public void A_value_equal_by_its_own_Equals_changes_nothing_and_Current_keeps_the_value_it_had()
    {
        using var host = new LoopHarness();
        var original = new Labelled("a", "first");
        var source = new StateSource<Labelled>(original);
        var observer = new RecordingObserver<Labelled>();
        using var subscription = source.Subscribe(observer);

        source.Set(new Labelled("a", "second"));

        Assert.Same(original, source.Current);
        Assert.Equal(0, host.Dispatcher.PostedCount);

        var changed = new Labelled("b", "third");
        source.Set(changed);
        host.Dispatcher.RunPosted();
        Assert.Same(changed, source.Current);
        Assert.Equal(2, observer.Values.Count);
        Assert.Same(changed, observer.Values[1]);
    }

    private readonly record struct Point(int X, int Y);

    // Equal when the keys are: the note does not count.
    private sealed record Labelled(string Key, string Note)
    {
        public bool Equals(Labelled? other) => other is not null && Key == other.Key;

        public override int GetHashCode() => Key.GetHashCode(StringComparison.Ordinal);
    }

    // Counts the comparisons of the values that share it, and makes one of them throw when armed.
    private sealed class Fuse
    {
        private int _remaining;

        public Exception? Thrown { get; private set; }

        public void ThrowOnCall(int call) => _remaining = call;

        public void Tick()
        {
            if (_remaining == 0 || --_remaining > 0)
                return;
            Thrown = new InvalidOperationException("Equals broke.");
            throw Thrown;
        }
    }

    // Equal when the numbers are; each comparison ticks the fuse. It prints as its number, for the log.
    private sealed record Fragile(int N, Fuse Fuse)
    {
        public bool Equals(Fragile? other)
        {
            Fuse.Tick();
            return other is not null && N == other.N;
        }

        public override int GetHashCode() => N;

        public override string ToString() => N.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}

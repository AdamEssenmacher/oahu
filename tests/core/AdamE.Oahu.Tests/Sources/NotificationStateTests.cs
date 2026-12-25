using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

public sealed class NotificationStateTests
{
    [Fact]
    public void A_null_argument_throws_and_names_it()
    {
        Assert.Equal("read", Assert.Throws<ArgumentNullException>(
            () => OahuState.FromNotification<int>(null!, (_, _) => new Stop(() => { }))).ParamName);
        Assert.Equal("listen", Assert.Throws<ArgumentNullException>(
            () => OahuState.FromNotification(() => 1, null!)).ParamName);
    }

    [Fact]
    public void Current_reads_afresh_without_a_loop_and_without_listening()
    {
        var notifier = new Notifier<int>(1);
        var state = notifier.State();

        Assert.Equal(1, state.Current);
        notifier.Value = 2;
        Assert.Equal(2, state.Current);
        Assert.Equal(0, notifier.Listens);
    }

    [Fact]
    public void A_subscribe_listens_and_replays_and_a_signal_reaches_the_observer_in_a_later_turn()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1);
        var state = notifier.State();
        var observer = new RecordingObserver<int>();

        using var subscription = state.Subscribe(observer);
        Assert.Equal([1], observer.Values);
        Assert.Equal(1, notifier.Listens);

        notifier.Change(2);
        Assert.Equal([1], observer.Values);
        host.Dispatcher.RunPosted();

        Assert.Equal([1, 2], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_signal_after_which_the_value_is_equal_delivers_nothing_as_an_equal_set_does()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1);
        var state = notifier.State();
        var source = new StateSource<int>(1);
        var fromNotification = new RecordingObserver<int>();
        var fromSource = new RecordingObserver<int>();
        using var first = state.Subscribe(fromNotification);
        using var second = source.Subscribe(fromSource);

        notifier.Signal();
        source.Set(1);
        host.Dispatcher.RunPosted();

        Assert.Equal([1], fromNotification.Values);
        Assert.Equal(fromSource.Values, fromNotification.Values);
    }

    [Fact]
    public void It_listens_once_for_all_its_users_and_stops_when_the_last_one_leaves()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1);
        var state = notifier.State();
        var doubled = OahuState.Derive(state, value => value * 2);

        var direct = state.Subscribe(new RecordingObserver<int>());
        var derived = doubled.Subscribe(new RecordingObserver<int>());
        Assert.Equal(1, notifier.Listens);
        Assert.True(((NotificationState<int>)state).IsListening);

        direct.Dispose();
        Assert.Equal(0, notifier.Stops);
        derived.Dispose();
        Assert.Equal(1, notifier.Stops);
        Assert.False(((NotificationState<int>)state).IsListening);
        Assert.Equal(0, notifier.Listening);

        using var again = doubled.Subscribe(new RecordingObserver<int>());
        Assert.Equal(2, notifier.Listens);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_action_whose_listening_has_ended_changes_nothing_on_the_loops_thread()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1);
        var state = notifier.State();
        var observer = new RecordingObserver<int>();
        state.Subscribe(new RecordingObserver<int>()).Dispose();
        var stale = notifier.LastAction!;
        using var subscription = state.Subscribe(observer);

        notifier.Value = 2;
        stale();

        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal([1], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_derived_state_keeps_its_value_until_a_signal_and_is_delivered_in_the_same_round_as_over_a_source()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1);
        var source = new StateSource<int>(1);
        var calls = 0;
        var overNotification = OahuState.Derive(notifier.State(), value =>
        {
            calls++;
            return value * 2;
        });
        var overSource = OahuState.Derive(source, value => value * 2);
        var log = new List<string>();
        var events = new EventSource<string>();
        using var a = overNotification.Subscribe(new RecordingObserver<int>("notification", log));
        using var b = overSource.Subscribe(new RecordingObserver<int>("source", log));
        using var c = events.Subscribe(new RecordingObserver<string>("event", log));
        log.Clear();
        calls = 0;

        // Changed without a signal: the kept value stands.
        notifier.Value = 5;
        Assert.Equal(2, overNotification.Current);
        Assert.Equal(0, calls);

        notifier.Signal();
        events.Publish("after the notification");
        source.Set(3);
        Assert.Equal(10, overNotification.Current);
        Assert.Equal(10, overNotification.Current);
        Assert.Equal(1, calls);
        host.Dispatcher.RunPosted();

        Assert.Equal(["notification:10", "event:after the notification", "source:6"], log);
        Assert.Equal(1, calls);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_derived_state_is_one_deep_over_it()
    {
        var state = new Notifier<int>(1).State();
        var derived = OahuState.Derive(state, value => value);

        Assert.Equal(0, ((IOahuWatchedState)state).Depth);
        Assert.Equal(1, ((IOahuWatchedState)derived).Depth);
        Assert.True(((IOahuWatchedState)derived).IsVersioned);
    }

    [Fact]
    public void An_unobserved_derived_state_reads_afresh_and_keeps_no_stale_value_across_a_gap()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1);
        var calls = 0;
        var doubled = OahuState.Derive(notifier.State(), value =>
        {
            calls++;
            return value * 2;
        });

        // Unobserved and unbound: nothing can tell it of a change.
        Assert.Equal(2, doubled.Current);
        notifier.Value = 2;
        Assert.Equal(4, doubled.Current);

        // Observed, then left: the value it kept was computed while the state listened.
        var observer = new RecordingObserver<int>();
        doubled.Subscribe(observer).Dispose();
        Assert.Equal([4], observer.Values);
        notifier.Value = 3;
        Assert.Equal(6, doubled.Current);

        // Observed again after a silent change, with no read between: the replay is not the kept value.
        doubled.Subscribe(new RecordingObserver<int>()).Dispose();
        notifier.Value = 4;
        var again = new RecordingObserver<int>();
        using var subscription = doubled.Subscribe(again);
        Assert.Equal([8], again.Values);

        // Observed: a silent change is not seen until a signal says so.
        calls = 0;
        notifier.Value = 5;
        Assert.Equal(8, doubled.Current);
        Assert.Equal(0, calls);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_derived_state_over_a_derived_one_follows_the_gap_too()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1);
        var doubled = OahuState.Derive(notifier.State(), value => value * 2);
        var described = OahuState.Derive(doubled, value => "v" + value);

        described.Subscribe(new RecordingObserver<string>()).Dispose();
        Assert.Equal("v2", described.Current);
        notifier.Value = 2;
        Assert.Equal("v4", described.Current);

        notifier.Value = 3;
        var observer = new RecordingObserver<string>();
        using var subscription = described.Subscribe(observer);
        Assert.Equal(["v6"], observer.Values);

        notifier.Change(4);
        host.Dispatcher.RunPosted();
        Assert.Equal(["v6", "v8"], observer.Values);
    }

    [Fact]
    public void A_derived_state_over_a_source_alone_still_keeps_its_value_unobserved()
    {
        var source = new StateSource<int>(1);
        var calls = 0;
        var doubled = OahuState.Derive(source, value =>
        {
            calls++;
            return value * 2;
        });

        Assert.Equal(2, doubled.Current);
        Assert.Equal(2, doubled.Current);
        Assert.Equal(1, calls);
        Assert.False(((IOahuWatchedState)doubled).VersionedOnlyWhileWatched);
    }

    [Fact]
    public void A_signal_off_the_loops_thread_is_a_fault_that_changes_nothing()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1);
        var observer = new RecordingObserver<int>();
        var doubled = OahuState.Derive(notifier.State(), value => value * 2);
        using var subscription = doubled.Subscribe(observer);
        var action = notifier.LastAction!;

        notifier.Value = 2;
        var thrown = OtherThread.Catch(action);

        Assert.IsType<OahuFaultException>(thrown);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("signalled off its loop's thread", fault.Message, StringComparison.Ordinal);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(2, doubled.Current);
    }

    [Fact]
    public void A_signal_off_the_loops_thread_is_a_fault_after_its_listening_has_ended_too()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1);
        notifier.State().Subscribe(new RecordingObserver<int>()).Dispose();

        var thrown = OtherThread.Catch(notifier.LastAction!);

        Assert.IsType<OahuFaultException>(thrown);
        Assert.Single(host.Sink.Faults);
    }

    [Fact]
    public void A_subscribe_on_a_thread_with_no_loop_throws_and_listens_to_nothing()
    {
        var notifier = new Notifier<int>(1);
        var state = notifier.State();

        Assert.Throws<InvalidOperationException>(() => state.Subscribe(new RecordingObserver<int>()));
        Assert.Throws<InvalidOperationException>(
            () => OahuState.Derive(state, value => value).Subscribe(new RecordingObserver<int>()));
        Assert.Equal(0, notifier.Listens);
    }

    [Fact]
    public void A_subscribe_off_the_loops_thread_is_a_fault_and_listens_to_nothing()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1);
        var state = notifier.State();
        state.Subscribe(new RecordingObserver<int>()).Dispose();

        Assert.IsType<OahuFaultException>(OtherThread.Catch(() => state.Subscribe(new RecordingObserver<int>())));
        Assert.Equal(1, notifier.Listens);
        Assert.Single(host.Sink.Faults);
    }

    [Fact]
    public void What_read_throws_goes_to_the_reader_and_the_subscriber_and_nothing_stays_listened_to()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1) { Throws = true };
        var state = notifier.State();

        Assert.Throws<ReadFailed>(() => state.Current);
        Assert.Throws<ReadFailed>(() => state.Subscribe(new RecordingObserver<int>()));
        Assert.Throws<ReadFailed>(() => OahuState.Derive(state, value => value).Subscribe(new RecordingObserver<int>()));

        Assert.Equal(2, notifier.Listens);
        Assert.Equal(2, notifier.Stops);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void What_read_throws_in_a_delivery_is_a_fault_and_no_observer_receives_a_value()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1);
        var observer = new RecordingObserver<int>();
        using var subscription = notifier.State().Subscribe(observer);

        notifier.Throws = true;
        notifier.Signal();
        host.Dispatcher.RunPosted();

        Assert.IsType<ReadFailed>(Assert.Single(host.Sink.Faults));
        Assert.Equal([1], observer.Values);
    }

    [Fact]
    public void What_listen_throws_goes_to_the_subscriber_and_nothing_is_subscribed()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(1);
        var state = OahuState.FromNotification<int>(() => 1, (_, _) => throw new ReadFailed());
        var sum = OahuState.Derive(source, state, (a, b) => a + b);

        Assert.Throws<ReadFailed>(() => state.Subscribe(new RecordingObserver<int>()));
        Assert.Throws<ReadFailed>(() => sum.Subscribe(new RecordingObserver<int>()));

        Assert.Equal(0, source.WatcherCount);
        Assert.False(((NotificationState<int>)state).IsListening);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_listen_that_returns_null_is_refused_and_its_action_changes_nothing()
    {
        using var host = new LoopHarness();
        Action? given = null;
        var state = OahuState.FromNotification(() => 1, (action, _) =>
        {
            given = action;
            return null!;
        });

        var refusal = Assert.Throws<InvalidOperationException>(() => state.Subscribe(new RecordingObserver<int>()));
        Assert.Contains("returned null", refusal.Message, StringComparison.Ordinal);

        given!();
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_listener_that_throws_as_it_is_disposed_is_a_fault_not_thrown_to_the_caller()
    {
        using var host = new LoopHarness();
        var failure = new ReadFailed();
        var state = OahuState.FromNotification(() => 1, (_, _) => new Stop(() => throw failure));
        var subscription = state.Subscribe(new RecordingObserver<int>());

        subscription.Dispose();

        Assert.Same(failure, Assert.Single(host.Sink.Faults));
        Assert.False(((NotificationState<int>)state).IsListening);
    }

    [Fact]
    public void A_signal_during_listen_is_taken_as_a_replaying_source_sends_one()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1) { SignalsAsItListens = true };
        var observer = new RecordingObserver<int>();

        using var subscription = OahuState.Derive(notifier.State(), value => value + 1).Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.Equal([2], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_subscribe_from_listen_or_from_its_disposal_is_refused()
    {
        using var host = new LoopHarness();
        IOahuState<int>? state = null;
        Exception? fromListen = null;
        Exception? fromStop = null;
        state = OahuState.FromNotification(() => 1, (_, _) =>
        {
            fromListen = Record.Exception(() => state!.Subscribe(new RecordingObserver<int>()));
            return new Stop(() => fromStop = Record.Exception(() => state!.Subscribe(new RecordingObserver<int>())));
        });

        state.Subscribe(new RecordingObserver<int>()).Dispose();

        Assert.IsType<InvalidOperationException>(fromListen);
        Assert.IsType<InvalidOperationException>(fromStop);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_signal_during_a_delivery_turn_is_delivered_later_in_that_turn()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1);
        var state = notifier.State();
        var source = new StateSource<int>(0);
        using var trigger = source.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value == 1)
                notifier.Change(5);
        }));
        var observer = new RecordingObserver<int>();
        using var subscription = state.Subscribe(observer);

        source.Set(1);
        host.Dispatcher.RunPosted();

        Assert.Equal([1, 5], observer.Values);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_read_that_signals_every_time_never_settles_and_faults_at_the_round_limit()
    {
        using var host = new LoopHarness();
        Action? signal = null;
        var reads = 0;
        var state = OahuState.FromNotification(
            () =>
            {
                signal?.Invoke();
                return ++reads;
            },
            (action, _) =>
            {
                signal = action;
                return new Stop(() => signal = null);
            });
        using var subscription = state.Subscribe(new RecordingObserver<int>());

        signal!();
        host.Dispatcher.RunPosted();

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("did not settle", fault.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Once_its_loop_has_ended_a_signal_still_moves_the_version_and_delivers_nothing()
    {
        var notifier = new Notifier<int>(1);
        var doubled = OahuState.Derive(notifier.State(), value => value * 2);
        var observer = new RecordingObserver<int>();
        IDisposable subscription;
        using (var host = new LoopHarness())
        {
            subscription = doubled.Subscribe(observer);
            host.Loop.Dispose();
            notifier.Change(3);
            Assert.Equal(6, doubled.Current);
            subscription.Dispose();
        }

        Assert.Equal([2], observer.Values);
        Assert.Equal(1, notifier.Stops);
    }

    [Fact]
    public void A_screen_receives_it_and_its_changes_and_its_loop_is_checked_as_a_sources_is()
    {
        using (var host = new LoopHarness())
        {
            var notifier = new Notifier<int>(1);
            var exporter = new NotificationExporter(notifier.State());
            var sink = new IntSink();
            exporter.Connect(sink);

            exporter.Subscribe(0);
            exporter.Subscribe(1);
            notifier.Change(2);
            host.Dispatcher.RunPosted();

            Assert.Equal([(0, 1), (1, 2), (0, 2), (1, 4)], sink.Messages);
            exporter.Dispose();
            Assert.Equal(0, notifier.Listening);
            Assert.Empty(host.Sink.Faults);
        }

        var bound = new Notifier<int>(1);
        var state = bound.State();
        using (var first = new LoopHarness())
            state.Subscribe(new RecordingObserver<int>()).Dispose();

        using var replacement = new LoopHarness();
        var stale = new NotificationExporter(state);
        stale.Connect(new IntSink());
        stale.Subscribe(0);

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(replacement.Sink.Faults));
        Assert.Contains("different loop", fault.Message, StringComparison.Ordinal);
        Assert.Equal(1, bound.Listens);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void One_outermost_read_of_unobserved_diamonds_reads_the_base_once_and_computes_each_state_at_most_once(bool changed)
    {
        var notifier = new Notifier<int>(1);
        var computes = new int[3 * 10];
        var top = Diamonds(notifier.State(), 10, computes);
        Assert.Equal(1024, top.Current);
        var reads = notifier.Reads;
        Array.Clear(computes);

        if (changed)
            notifier.Value = 2;
        Assert.Equal(changed ? 2048 : 1024, top.Current);

        Assert.Equal(1, notifier.Reads - reads);

        // Each state at most once. An equal value stops at the first level, as an equal result does over a source.
        for (var i = 0; i < computes.Length; i++)
            Assert.Equal(changed || i < 2 ? 1 : 0, computes[i]);
    }

    [Fact]
    public void One_outermost_read_of_an_unobserved_chain_of_64_computes_each_level_once()
    {
        var notifier = new Notifier<int>(0);
        var computes = new int[64];
        IOahuState<int> state = notifier.State();
        for (var level = 0; level < computes.Length; level++)
        {
            var index = level;
            state = OahuState.Derive(state, value =>
            {
                computes[index]++;
                return value + 1;
            });
        }

        Assert.Equal(64, state.Current);
        Assert.All(computes, count => Assert.Equal(1, count));
        Assert.Equal(1, notifier.Reads);

        notifier.Value = 10;
        Assert.Equal(74, state.Current);
        Assert.All(computes, count => Assert.Equal(2, count));
        Assert.Equal(2, notifier.Reads);
    }

    [Fact]
    public void Two_outermost_reads_with_a_silent_change_between_them_see_the_change()
    {
        var notifier = new Notifier<int>(1);
        var computes = new int[3 * 3];
        var top = Diamonds(notifier.State(), 3, computes);

        Assert.Equal(8, top.Current);
        notifier.Value = 3;
        Assert.Equal(24, top.Current);
        notifier.Value = 1;
        Assert.Equal(8, top.Current);
    }

    [Fact]
    public void Observed_diamonds_read_the_base_once_for_their_replay_and_once_for_each_delivery()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1);
        var computes = new int[3 * 10];
        var top = Diamonds(notifier.State(), 10, computes);
        var observer = new RecordingObserver<int>();

        using var subscription = top.Subscribe(observer);
        Assert.Equal(1, notifier.Reads);
        Assert.All(computes, count => Assert.Equal(1, count));

        // Observed: a read takes the kept value, and a silent change is not seen.
        notifier.Value = 3;
        Assert.Equal(1024, top.Current);
        Assert.Equal(1, notifier.Reads);

        notifier.Signal();
        host.Dispatcher.RunPosted();
        Assert.Equal([1024, 3072], observer.Values);
        Assert.Equal(2, notifier.Reads);
        Assert.All(computes, count => Assert.Equal(2, count));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_read_of_a_graph_with_no_notification_state_enters_no_read_epoch()
    {
        var source = new StateSource<int>(1);
        var epochs = new List<long>();
        var doubled = OahuState.Derive(source, value =>
        {
            epochs.Add(ReadEpoch.Current);
            return value * 2;
        });

        Assert.Equal(2, doubled.Current);
        Assert.Equal([0L], epochs);
    }

    [Fact]
    public void A_listener_that_reads_a_derived_state_over_it_as_it_is_disposed_reads_afresh()
    {
        using var host = new LoopHarness();
        var value = 1;
        IOahuState<int>? doubled = null;
        var seen = new List<int>();
        var state = OahuState.FromNotification(() => value, (_, _) => new Stop(() => seen.Add(doubled!.Current)));
        doubled = OahuState.Derive(state, current => current * 2);
        var subscription = doubled.Subscribe(new RecordingObserver<int>());

        value = 5;
        subscription.Dispose();

        Assert.Equal([10], seen);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_read_on_another_thread_does_not_replace_what_a_running_read_read()
    {
        var value = 1;
        var mainThread = Environment.CurrentManagedThreadId;
        IOahuState<int>? state = null;
        var otherReadDone = false;
        state = OahuState.FromNotification(
            () =>
            {
                var read = value;
                if (Environment.CurrentManagedThreadId == mainThread && !otherReadDone)
                {
                    // Between the running read's two reads of the state, the other system changes without a signal
                    // and another thread's independent read reads the state.
                    otherReadDone = true;
                    value = 2;
                    OtherThread.Run(() => Assert.Equal(2, OahuState.Derive(state!, current => current).Current));
                }

                return read;
            },
            (_, _) => throw new InvalidOperationException("Not listened to."));
        var pair = OahuState.Derive(state, state, (first, second) => (first, second));

        Assert.Equal((1, 1), pair.Current);
        Assert.True(otherReadDone);
        Assert.Equal((2, 2), pair.Current);
    }

    [Fact]
    public void A_read_on_another_thread_between_a_running_reads_two_reads_of_the_state_reads_afresh_for_itself()
    {
        var value = 1;
        IOahuState<int>? state = null;
        var otherRead = 0;
        state = OahuState.FromNotification(() => value, (_, _) => throw new InvalidOperationException("Not listened to."));

        // Read between the running read's two reads of the state, once the first has returned.
        var between = new Hook(() =>
        {
            value = 2;
            OtherThread.Run(() => otherRead = OahuState.Derive(state!, current => current).Current);
        });
        var triple = OahuState.Derive(state, between, state, (first, _, second) => (first, second));

        Assert.Equal((1, 1), triple.Current);
        Assert.Equal(2, otherRead);
    }

    // A state that is not Oahu's own, whose read runs what the test gives it.
    private sealed class Hook(Action onRead) : IOahuState<int>
    {
        public int Current
        {
            get
            {
                onRead();
                return 0;
            }
        }

        public IDisposable Subscribe(IObserver<int> observer) => throw new InvalidOperationException("Not subscribed.");
    }

    [Fact]
    public void Nothing_a_read_read_outlives_the_read()
    {
        var state = OahuState.FromNotification(() => new object(), (_, _) => throw new InvalidOperationException());
        var read = ReadThroughADerivedState(state);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(read.IsAlive);
        GC.KeepAlive(state);
    }

    [Fact]
    public void A_listener_left_by_an_interrupted_release_is_disposed_before_the_state_listens_again()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var refusals = new List<Exception?>();
        var listens = 0;
        IOahuState<int>? state = null;
        state = OahuState.FromNotification(() => 1, (_, _) =>
        {
            var number = ++listens;
            log.Add($"listen {number}");
            return new Stop(() =>
            {
                log.Add($"stop {number}");
                refusals.Add(Record.Exception(() => state!.Subscribe(new RecordingObserver<int>())));
            });
        });
        var watch = Assert.IsAssignableFrom<IOahuWatching>(state.Subscribe(new RecordingObserver<int>()));
        watch.Release(out var root, out var inputs);
        Assert.Same(state, root);

        var failure = new OutOfMemoryException("Could not grow the release list.");
        var thrown = Record.Exception(() => StateWatch.Release(root!, inputs!, (_, _) => throw failure));

        Assert.Same(failure, thrown);
        Assert.Equal(["listen 1"], log);
        Assert.StartsWith(
            "An exception interrupted a state made with OahuState.FromNotification",
            Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults)).Message);
        Assert.False(((NotificationState<int>)state).IsListening);

        var again = state.Subscribe(new RecordingObserver<int>());
        Assert.Equal(["listen 1", "stop 1", "listen 2"], log);

        // A subscribe from the left listener's disposal is refused as one from an ordinary release's is.
        again.Dispose();
        Assert.Equal(["listen 1", "stop 1", "listen 2", "stop 2"], log);
        Assert.Equal(2, refusals.Count);
        Assert.Equal(
            Assert.IsType<InvalidOperationException>(refusals[1]).Message,
            Assert.IsType<InvalidOperationException>(refusals[0]).Message);
        Assert.Single(host.Sink.Faults);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference ReadThroughADerivedState(IOahuState<object> state)
    {
        var value = OahuState.Derive(state, current => current).Current;
        return new WeakReference(value);
    }

    [Fact]
    public void A_subscribe_whose_read_disposes_the_last_other_subscription_keeps_the_state_listening()
    {
        using var host = new LoopHarness();
        var notifier = new Notifier<int>(1);
        IDisposable? first = null;
        var state = OahuState.FromNotification(
            () =>
            {
                first?.Dispose();
                first = null;
                return notifier.Value;
            },
            notifier.Listen);
        first = state.Subscribe(new RecordingObserver<int>());
        var observer = new RecordingObserver<int>();

        using var second = state.Subscribe(observer);
        notifier.Change(2);
        host.Dispatcher.RunPosted();

        Assert.Equal(1, notifier.Listens);
        Assert.Equal(0, notifier.Stops);
        Assert.Equal([1, 2], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_signal_during_a_subscribes_read_is_delivered_to_the_new_observer()
    {
        using var host = new LoopHarness();
        var value = 1;
        Action? signal = null;
        var state = OahuState.FromNotification(
            () =>
            {
                var read = value;
                if (signal is not null && value == 1)
                {
                    // The other system changes as the replay reads, and says so.
                    value = 2;
                    signal();
                }

                return read;
            },
            (action, _) =>
            {
                signal = action;
                return new Stop(() => signal = null);
            });
        var observer = new RecordingObserver<int>();

        using var subscription = state.Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.Equal([1, 2], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_signal_during_a_derived_states_first_replay_is_delivered_to_its_observer()
    {
        using var host = new LoopHarness();
        var value = 1;
        Action? signal = null;
        var state = OahuState.FromNotification(
            () =>
            {
                var read = value;
                if (signal is not null && value == 1)
                {
                    // The other system changes as the derived state's first replay reads, and says so.
                    value = 2;
                    signal();
                }

                return read;
            },
            (action, _) =>
            {
                signal = action;
                return new Stop(() => signal = null);
            });
        var derived = OahuState.Derive(state, current => current);
        var observer = new RecordingObserver<int>();

        using var subscription = derived.Subscribe(observer);
        host.Dispatcher.RunPosted();

        // No other change follows.
        Assert.Equal(2, derived.Current);
        Assert.Equal([1, 2], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    // k diamonds over the input: each is two states over the one below and one over those two, so the value doubles.
    private static IOahuState<int> Diamonds(IOahuState<int> input, int count, int[] computes)
    {
        var state = input;
        for (var i = 0; i < count; i++)
        {
            var below = state;
            var at = 3 * i;
            var left = OahuState.Derive(below, value =>
            {
                computes[at]++;
                return value;
            });
            var right = OahuState.Derive(below, value =>
            {
                computes[at + 1]++;
                return value;
            });
            state = OahuState.Derive(left, right, (a, b) =>
            {
                computes[at + 2]++;
                return a + b;
            });
        }

        return state;
    }

    [Theory]
    [InlineData("over a state made from notifications")]
    [InlineData("over a state source")]
    public void A_screen_checks_the_loop_of_the_state_an_adapter_forwards_to(string over)
    {
        var notifier = new Notifier<int>(1);
        var source = new StateSource<int>(1);
        IOahuState<int> backing = over == "over a state source" ? source : notifier.State();
        var adapter = new Forwarding(backing);
        using (var first = new LoopHarness())
        {
            var exporter = new NotificationExporter(adapter);
            var sink = new IntSink();
            exporter.Connect(sink);
            exporter.Subscribe(0);
            Assert.Equal([(0, 1)], sink.Messages);
            exporter.Dispose();
            Assert.Empty(first.Sink.Faults);
        }

        using var replacement = new LoopHarness();
        var stale = new NotificationExporter(adapter);
        var staleSink = new IntSink();
        stale.Connect(staleSink);
        stale.Subscribe(0);

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(replacement.Sink.Faults));
        Assert.Contains("different loop", fault.Message, StringComparison.Ordinal);
        Assert.Empty(staleSink.Messages);
    }

    [Fact]
    public void A_screen_subscribes_to_an_adapter_through_its_own_subscribe_after_the_check()
    {
        using var host = new LoopHarness();
        var adapter = new Connecting();
        var exporter = new NotificationExporter(adapter);
        var sink = new IntSink();
        exporter.Connect(sink);

        exporter.Subscribe(0);

        Assert.Equal(1, adapter.Subscribes);
        Assert.Equal([(0, 42)], sink.Messages);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_screen_subscribes_unchecked_to_an_adapter_whose_backing_state_is_missing()
    {
        using var host = new LoopHarness();
        var exporter = new NotificationExporter(new NoBacking());
        var sink = new IntSink();
        exporter.Connect(sink);

        exporter.Subscribe(0);

        Assert.Equal([(0, 7)], sink.Messages);
        Assert.Empty(host.Sink.Faults);
    }

    // An adapter that connects to what it holds as it is subscribed to, as an adapter with work of its own does.
    private sealed class Connecting : IOahuStateAdapter<int>
    {
        private readonly StateSource<int> _source = new(-1);

        public int Subscribes { get; private set; }

        public IOahuState<int> BackingState => _source;

        public int Current => _source.Current;

        public IDisposable Subscribe(IObserver<int> observer)
        {
            Subscribes++;
            _source.Set(42);
            return _source.Subscribe(observer);
        }
    }

    // An adapter that breaks the adapter contract with a missing backing state, but subscribes.
    private sealed class NoBacking : IOahuStateAdapter<int>
    {
        private readonly StateSource<int> _source = new(7);

        public IOahuState<int> BackingState => null!;

        public int Current => _source.Current;

        public IDisposable Subscribe(IObserver<int> observer) => _source.Subscribe(observer);
    }

    // A forwarding adapter, as the recommended adapter shape is.
    private sealed class Forwarding(IOahuState<int> backing) : IOahuStateAdapter<int>
    {
        public IOahuState<int> BackingState => backing;

        public int Current => backing.Current;

        public IDisposable Subscribe(IObserver<int> observer) => backing.Subscribe(observer);
    }

    private sealed class ReadFailed : Exception;

    private sealed class Stop(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }

    // A value held elsewhere, which tells its listeners of a change without the value.
    private sealed class Notifier<T>(T value)
    {
        private readonly List<Action> _listeners = [];

        public T Value { get; set; } = value;

        public bool Throws { get; set; }

        public bool SignalsAsItListens { get; set; }

        public int Listens { get; private set; }

        public int Reads { get; private set; }

        public int Stops { get; private set; }

        public int Listening => _listeners.Count;

        public Action? LastAction { get; private set; }

        public IOahuState<T> State() => OahuState.FromNotification(Read, Listen);

        public void Change(T value)
        {
            Value = value;
            Signal();
        }

        public void Signal()
        {
            foreach (var listener in _listeners.ToArray())
                listener();
        }

        private T Read()
        {
            Reads++;
            return Throws ? throw new ReadFailed() : Value;
        }

        public IDisposable Listen(Action signal, Action<Exception> reportFault)
        {
            Listens++;
            LastAction = signal;
            _listeners.Add(signal);
            if (SignalsAsItListens)
                signal();
            return new Stop(() =>
            {
                Stops++;
                _listeners.Remove(signal);
            });
        }
    }

    private sealed class NotificationExporter(IOahuState<int> state) : OahuExporter("NotificationViewModel", 0x4E4F544946594E47UL)
    {
        // Made when stream 1 opens, so that an adapter a derived state refuses can still be forwarded as stream 0.
        private IOahuState<int>? _doubled;

        protected override IDisposable? OpenStream(int stream) => stream switch
        {
            0 => Forward(stream, state, static (writer, value) => writer.WriteInt(value)),
            1 => Forward(stream, _doubled ??= OahuState.Derive(state, value => value * 2), static (writer, value) => writer.WriteInt(value)),
            _ => null,
        };

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
        }
    }

    private sealed class IntSink : IOahuSink
    {
        public List<(int Stream, int Value)> Messages { get; } = [];

        public void Receive(int stream, ReadOnlySpan<byte> message) =>
            Messages.Add((stream, new OahuReader(message).ReadInt()));

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
    }
}

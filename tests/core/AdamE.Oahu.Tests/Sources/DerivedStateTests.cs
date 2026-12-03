using System.Runtime.ExceptionServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

public sealed class DerivedStateTests
{
    [Fact]
    public void Current_follows_its_input_and_needs_no_loop_and_no_observer()
    {
        var count = new StateSource<int>(1);
        var calls = 0;
        var doubled = OahuState.Derive(count, value =>
        {
            calls++;
            return value * 2;
        });

        Assert.Equal(0, calls);
        Assert.Equal(2, doubled.Current);
        count.Set(5);
        Assert.Equal(10, doubled.Current);
        Assert.Equal(10, doubled.Current);

        // Once for each value of the input, however often it is read.
        Assert.Equal(2, calls);
    }

    [Fact]
    public void A_new_observer_receives_the_computed_value_and_a_change_reaches_it_in_a_later_turn()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var observer = new RecordingObserver<int>();

        using var subscription = doubled.Subscribe(observer);
        Assert.Equal([2], observer.Values);
        Assert.Equal(0, host.Dispatcher.PostedCount);

        count.Set(4);

        Assert.Equal(8, doubled.Current);
        Assert.Equal([2], observer.Values);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal([2, 8], observer.Values);
    }

    [Fact]
    public void A_change_that_leaves_the_result_equal_delivers_nothing()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var isPositive = OahuState.Derive(count, value => value > 0);
        var observer = new RecordingObserver<bool>();
        using var subscription = isPositive.Subscribe(observer);

        count.Set(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([true], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Each_observer_receives_the_value_only_when_it_differs_from_its_own_last_value()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var early = new RecordingObserver<int>();
        var late = new RecordingObserver<int>();
        using var first = doubled.Subscribe(early);

        // Queued for the early observer, then the late one is given the new value as its replay.
        count.Set(3);
        using var second = doubled.Subscribe(late);
        host.Dispatcher.RunPosted();

        Assert.Equal([2, 6], early.Values);
        Assert.Equal([6], late.Values);
    }

    [Fact]
    public void Inputs_that_change_before_a_turn_reach_an_observer_as_one_value_computed_once()
    {
        using var host = new LoopHarness();
        var first = new StateSource<string>("a");
        var second = new StateSource<int>(1);
        var third = new EditableSource<bool>(false);
        var fourth = new StateSource<char>('x');
        var calls = 0;
        var joined = OahuState.Derive(first, second, third, fourth, (a, b, c, d) =>
        {
            calls++;
            return $"{a}{b}{c}{d}";
        });
        var observer = new RecordingObserver<string>();
        using var subscription = joined.Subscribe(observer);
        calls = 0;

        first.Set("b");
        second.Set(2);
        third.Edit(true);
        fourth.Set('y');
        host.Dispatcher.RunPosted();

        Assert.Equal(["a1Falsex", "b2Truey"], observer.Values);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Each_arity_computes_from_all_its_inputs_and_follows_each_of_them()
    {
        using var host = new LoopHarness();
        var a = new StateSource<int>(1);
        var b = new StateSource<int>(10);
        var c = new StateSource<int>(100);
        var two = OahuState.Derive(a, b, (x, y) => x + y);
        var three = OahuState.Derive(a, b, c, (x, y, z) => x + y + z);
        var twoObserver = new RecordingObserver<int>();
        var threeObserver = new RecordingObserver<int>();
        using var first = two.Subscribe(twoObserver);
        using var second = three.Subscribe(threeObserver);

        b.Set(20);
        host.Dispatcher.RunPosted();
        c.Set(200);
        host.Dispatcher.RunPosted();
        a.Set(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([11, 21, 22], twoObserver.Values);
        Assert.Equal([111, 121, 221, 222], threeObserver.Values);
    }

    [Fact]
    public void Two_paths_from_one_input_deliver_once_with_a_consistent_value()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var tripled = OahuState.Derive(count, value => value * 3);
        var sum = OahuState.Derive(doubled, tripled, (two, three) => two + three);
        var observer = new RecordingObserver<int>();
        using var subscription = sum.Subscribe(observer);

        count.Set(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([5, 10], observer.Values);
    }

    [Theory]
    [InlineData(false, false, 4)]
    [InlineData(false, true, 5)]
    [InlineData(true, false, 4)]
    [InlineData(true, true, 5)]
    public void Reading_a_derived_graph_without_shared_derived_inputs_does_not_allocate(
        bool handWritten, bool branches, int expected)
    {
        IOahuState<int> count = handWritten ? new HandWrittenState<int>(1) : new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var result = branches
            ? OahuState.Derive(doubled, OahuState.Derive(count, value => value * 3), (left, right) => left + right)
            : OahuState.Derive(doubled, value => value * 2);

        // Warm up the same code before measuring allocations on this thread.
        Assert.Equal(expected, result.Current);
        var sum = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var read = 0; read < 100; read++)
            sum += result.Current;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(expected * 100, sum);
        Assert.Equal(0, allocated);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Folding_derived_leaves_in_creation_order_avoids_allocating_a_walk_at_each_merge(bool handWritten)
    {
        // As many leaves as the depth limit allows a left-deep fold: each merge is one level deeper.
        const int leafCount = StateWatch.MaxDepth;
        IOahuState<int> source = handWritten ? new HandWrittenState<int>(1) : new StateSource<int>(1);
        var leaves = new IOahuState<int>[leafCount];
        for (var i = 0; i < leaves.Length; i++)
            leaves[i] = OahuState.Derive(source, static value => value);

        var result = OahuState.Derive(leaves[0], leaves[1], static (left, right) => left + right);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 2; i < leaves.Length; i++)
            result = OahuState.Derive(result, leaves[i], static (left, right) => left + right);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 1024 * 1024, $"Allocated {allocated:N0} bytes while folding {leafCount} leaves.");
        Assert.Equal(leafCount, result.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reading_disjoint_branches_with_interleaved_leaves_does_not_allocate(bool handWritten)
    {
        IOahuState<int> source = handWritten ? new HandWrittenState<int>(1) : new StateSource<int>(1);
        var first = OahuState.Derive(source, static value => value);
        var second = OahuState.Derive(source, static value => value * 2);
        var third = OahuState.Derive(source, static value => value * 3);
        var outer = OahuState.Derive(first, third, static (left, right) => left + right);
        var result = OahuState.Derive(outer, second, static (left, right) => left + right);

        Assert.Equal(6, result.Current);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var value = result.Current;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(6, value);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Over_a_state_that_is_not_Oahus_own_shared_derived_inputs_are_computed_once_per_read_replay_and_delivery()
    {
        using var host = new LoopHarness();
        var count = new HandWrittenState<int>(1);
        var calls = 0;
        var result = OahuState.Derive(count, value =>
        {
            calls++;
            return value;
        });

        for (var layer = 0; layer < 8; layer++)
        {
            var left = OahuState.Derive(result, value => value + 1);
            var right = OahuState.Derive(result, value => value - 1);
            result = OahuState.Derive(left, right, Math.Max);
        }

        // A chain above the shared graph still needs to reuse its shared inputs.
        result = OahuState.Derive(result, value => value);
        Assert.Equal(9, result.Current);
        Assert.Equal(1, calls);

        var observer = new RecordingObserver<int>();
        using var subscription = result.Subscribe(observer);
        Assert.Equal([9], observer.Values);
        Assert.Equal(2, calls);

        count.Value = 2;
        Assert.Equal(10, result.Current);
        Assert.Equal(3, calls);

        count.SetAndDeliver(2);
        host.Dispatcher.RunPosted();
        Assert.Equal([9, 10], observer.Values);
        Assert.Equal(4, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_shared_derived_input_reuses_null_through_a_covariant_reference(bool handWritten)
    {
        IOahuState<string?> input = handWritten ? new HandWrittenState<string?>(null) : new StateSource<string?>(null);
        var calls = 0;
        var text = OahuState.Derive(input, value =>
        {
            calls++;
            return value;
        });
        IOahuState<object?> widened = text;
        var bothNull = OahuState.Derive(text, widened, (first, second) => first is null && second is null);

        Assert.True(bothNull.Current);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void A_derived_state_delivers_behind_its_input_and_ahead_of_what_changed_after_it()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var count = new StateSource<int>(1);
        var other = new StateSource<string>("a");
        var events = new EventSource<string>();
        IOahuState<object> widened = OahuState.Derive(count, value => $"#{value}");
        var twice = OahuState.Derive(widened, value => $"{value}{value}");
        using var a = count.Subscribe(new RecordingObserver<int>("count", log));
        using var b = widened.Subscribe(new RecordingObserver<object>("derived", log));
        using var c = twice.Subscribe(new RecordingObserver<string>("twice", log));
        using var d = other.Subscribe(new RecordingObserver<string>("other", log));
        using var e = events.Subscribe(new RecordingObserver<string>("event", log));
        log.Clear();

        count.Set(2);
        events.Publish("saved");
        other.Set("b");
        count.Set(3);
        host.Dispatcher.RunPosted();

        Assert.Equal(["count:3", "derived:#3", "twice:#3#3", "event:saved", "other:b"], log);
    }

    [Fact]
    public void A_derived_state_delivers_behind_every_derived_state_it_is_computed_from()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var count = new StateSource<int>(1);
        var events = new EventSource<string>();
        var left = OahuState.Derive(count, value => value * 2);
        var right = OahuState.Derive(count, value => value * 3);
        var sum = OahuState.Derive(left, right, (two, three) => two + three);
        using var a = left.Subscribe(new RecordingObserver<int>("left", log));
        using var b = sum.Subscribe(new RecordingObserver<int>("sum", log));
        using var c = right.Subscribe(new RecordingObserver<int>("right", log));
        using var d = events.Subscribe(new RecordingObserver<string>("event", log));
        log.Clear();

        count.Set(2);
        events.Publish("saved");
        host.Dispatcher.RunPosted();

        Assert.Equal(["left:4", "right:6", "sum:10", "event:saved"], log);
    }

    [Fact]
    public void A_derived_state_reached_by_a_short_path_and_a_long_one_delivers_behind_the_long_one()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var count = new StateSource<int>(1);
        var plusOne = OahuState.Derive(count, value => value + 1);
        var plusTwo = OahuState.Derive(plusOne, value => value + 1);
        var total = OahuState.Derive(count, plusTwo, (x, y) => x + y);

        // Subscribed first, so the source tells it first.
        using var a = total.Subscribe(new RecordingObserver<int>("total", log));
        using var b = plusTwo.Subscribe(new RecordingObserver<int>("plusTwo", log));
        using var c = plusOne.Subscribe(new RecordingObserver<int>("plusOne", log));
        log.Clear();

        count.Set(2);
        host.Dispatcher.RunPosted();

        Assert.Equal(["plusOne:3", "plusTwo:4", "total:6"], log);
    }

    [Fact]
    public void A_derived_state_that_is_queued_already_keeps_its_place_when_another_input_changes()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var first = new StateSource<int>(1);
        var second = new StateSource<int>(10);
        var doubled = OahuState.Derive(second, value => value * 2);
        var sum = OahuState.Derive(first, doubled, (x, y) => x + y);
        using var a = sum.Subscribe(new RecordingObserver<int>("sum", log));
        using var b = doubled.Subscribe(new RecordingObserver<int>("doubled", log));
        log.Clear();

        first.Set(2);
        second.Set(20);
        host.Dispatcher.RunPosted();

        Assert.Equal(["sum:42", "doubled:40"], log);
    }

    [Fact]
    public void A_derived_state_is_queued_where_its_input_changed_even_when_the_input_has_no_observers()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var count = new StateSource<int>(1);
        var events = new EventSource<string>();
        var doubled = OahuState.Derive(count, value => value * 2);
        using var a = doubled.Subscribe(new RecordingObserver<int>("derived", log));
        using var b = events.Subscribe(new RecordingObserver<string>("event", log));
        log.Clear();

        count.Set(2);
        events.Publish("saved");
        host.Dispatcher.RunPosted();

        Assert.Equal(["derived:4", "event:saved"], log);
    }

    [Fact]
    public void A_chain_of_derived_states_delivers_in_one_round_however_long_it_is()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(0);
        IOahuState<int> last = count;

        // Longer than the turn's limit of 100 rounds.
        for (var i = 0; i < 150; i++)
            last = OahuState.Derive(last, value => value + 1);
        var observer = new RecordingObserver<int>();
        using var subscription = last.Subscribe(observer);

        count.Set(1);

        // Only the last one has an observer, so only it is queued.
        Assert.Equal(1, host.Loop.QueuedCount);
        host.Dispatcher.RunPosted();

        Assert.Equal([150, 151], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_derived_state_that_starts_watching_a_changed_input_still_hears_its_next_change()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var quadrupled = OahuState.Derive(doubled, value => value * 2);
        using var keep = doubled.Subscribe(new RecordingObserver<int>());

        // The inner state is queued already when the outer one starts watching it.
        count.Set(2);
        var observer = new RecordingObserver<int>();
        using var subscription = quadrupled.Subscribe(observer);
        count.Set(3);
        host.Dispatcher.RunPosted();

        Assert.Equal([8, 12], observer.Values);
    }

    [Fact]
    public void A_state_given_twice_is_followed_and_released_like_any_other()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(2);
        var squared = OahuState.Derive(count, count, (x, y) => x * y);
        var observer = new RecordingObserver<int>();

        var subscription = squared.Subscribe(observer);
        count.Set(3);
        host.Dispatcher.RunPosted();
        Assert.Equal(2, count.WatcherCount);
        subscription.Dispose();
        Assert.Equal(0, count.WatcherCount);
        count.Set(4);

        Assert.Equal([4, 9], observer.Values);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(0, host.Loop.QueuedCount);
    }

    [Fact]
    public void It_watches_its_inputs_only_while_it_has_observers()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var doubled = OahuState.Derive(input, value => value * 2);
        Assert.Equal(0, input.Observers);

        var first = doubled.Subscribe(new RecordingObserver<int>());
        var second = doubled.Subscribe(new RecordingObserver<int>());
        Assert.Equal(1, input.Observers);

        first.Dispose();
        Assert.Equal(1, input.Observers);
        second.Dispose();
        second.Dispose();
        Assert.Equal(0, input.Observers);

        using var again = doubled.Subscribe(new RecordingObserver<int>());
        Assert.Equal(1, input.Observers);
    }

    [Fact]
    public void The_last_observer_releases_a_custom_input_when_it_disposes_in_its_callback()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var calls = 0;
        var doubled = OahuState.Derive(input, value =>
        {
            calls++;
            return value * 2;
        });
        IDisposable? subscription = null;
        int? inputObserversAfterDispose = null;
        var observer = new RecordingObserver<int>(then: value =>
        {
            if (value == 4)
            {
                subscription!.Dispose();
                inputObserversAfterDispose = input.Observers;
            }
        });
        using var cleanup = subscription = doubled.Subscribe(observer);
        Assert.Equal(1, input.Observers);
        calls = 0;

        input.SetAndDeliver(2);
        host.Dispatcher.RunPosted();

        Assert.Equal(0, inputObserversAfterDispose);
        Assert.Equal(1, calls);

        input.SetAndDeliver(3);

        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(1, calls);
        Assert.Equal([2, 4], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_derived_state_with_no_observers_watches_while_a_derived_state_over_it_has_one()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var doubled = OahuState.Derive(input, value => value * 2);
        var quadrupled = OahuState.Derive(doubled, value => value * 2);
        var observer = new RecordingObserver<int>();

        var subscription = quadrupled.Subscribe(observer);
        Assert.Equal(1, input.Observers);
        input.SetAndDeliver(2);
        host.Dispatcher.RunPosted();
        Assert.Equal([4, 8], observer.Values);

        subscription.Dispose();
        Assert.Equal(0, input.Observers);
    }

    [Fact]
    public void A_source_no_longer_queues_a_derived_state_whose_observers_have_gone()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var observer = new RecordingObserver<int>();

        var subscription = doubled.Subscribe(observer);
        Assert.Equal(1, count.WatcherCount);
        subscription.Dispose();
        Assert.Equal(0, count.WatcherCount);
        count.Set(2);

        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal([2], observer.Values);
    }

    [Fact]
    public void An_observer_that_leaves_before_the_delivery_receives_nothing_and_nothing_is_computed()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var calls = 0;
        var doubled = OahuState.Derive(count, value =>
        {
            calls++;
            return value * 2;
        });
        var observer = new RecordingObserver<int>();
        var subscription = doubled.Subscribe(observer);
        calls = 0;

        count.Set(2);
        subscription.Dispose();
        host.Dispatcher.RunPosted();

        Assert.Equal([2], observer.Values);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Over_a_state_that_is_not_Oahus_own_it_delivers_later_in_the_turn_the_input_delivers_in()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var input = new HandWrittenState<int>(1);
        var events = new EventSource<string>();
        var doubled = OahuState.Derive(input, value => value * 2);
        using var a = doubled.Subscribe(new RecordingObserver<int>("derived", log));
        using var b = events.Subscribe(new RecordingObserver<string>("event", log));

        // The input's replay as the derived state started watching it queued nothing.
        Assert.Equal(["derived:2"], log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        log.Clear();

        // The input delivers from inside a turn, as a state does; the derived state follows the entries queued then.
        host.Loop.Enqueue(new LoggingEntry("input", log, () => input.SetAndDeliver(2)));
        events.Publish("saved");
        host.Dispatcher.RunPosted();

        Assert.Equal(["input", "event:saved", "derived:4"], log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_state_that_delivers_to_it_off_the_loops_thread_is_a_fault_and_queues_nothing()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var doubled = OahuState.Derive(input, value => value * 2);
        var observer = new RecordingObserver<int>();
        using var subscription = doubled.Subscribe(observer);

        var thrown = OtherThread.Catch(() => input.SetAndDeliver(2));

        var fault = Assert.IsType<OahuFaultException>(thrown);
        Assert.Contains("derived state", fault.Message, StringComparison.Ordinal);
        Assert.Single(host.Sink.Faults);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal([2], observer.Values);
    }

    [Fact]
    public void Disposing_a_loop_from_another_thread_posts_one_cleanup_that_releases_on_the_loops_thread()
    {
        using var host = new LoopHarness();
        var releaseThreads = new List<int>();
        var input = new HandWrittenState<int>(1)
        {
            Disposing = () => releaseThreads.Add(Environment.CurrentManagedThreadId),
        };
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(new RecordingObserver<int>());

        OtherThread.Run(host.Dispose);
        OtherThread.Run(host.Dispose);

        // One post, from the call that disposed the loop, and nothing released on the other thread.
        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.Empty(releaseThreads);

        host.Dispatcher.RunPosted();

        Assert.Equal([Environment.CurrentManagedThreadId], releaseThreads);
        Assert.Equal(0, input.Observers);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_loop_with_nothing_to_release_posts_nothing_when_another_thread_disposes_it()
    {
        using var host = new LoopHarness();
        using var subscription = OahuState.Derive(new StateSource<int>(1), value => value * 2)
            .Subscribe(new RecordingObserver<int>());

        OtherThread.Run(host.Dispose);

        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Theory]
    [InlineData("set")]
    [InlineData("edit")]
    [InlineData("publish")]
    [InlineData("apply")]
    [InlineData("reconcile")]
    [InlineData("subscribe")]
    [InlineData("dispose")]
    [InlineData("derived subscribe")]
    [InlineData("derived dispose")]
    [InlineData("drain")]
    [InlineData("exporter call")]
    public void After_a_refused_cleanup_post_the_threads_next_operation_releases_the_ended_loops_watches(
        string operation)
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(new RecordingObserver<int>());

        // Sources bound to the loop, and subscriptions made, while it was live.
        var state = new StateSource<int>(1);
        var stateSubscription = state.Subscribe(new RecordingObserver<int>());
        var editable = new EditableSource<int>(1);
        using var editableSubscription = editable.Subscribe(new RecordingObserver<int>());
        var events = new EventSource<int>();
        using var eventsSubscription = events.Subscribe(new RecordingObserver<int>());
        var list = new KeyedListSource<BindingValue>();
        using var listSubscription = list.Subscribe(new RecordingObserver<IReadOnlyList<ListOp<BindingValue>>>());
        var derived = OahuState.Derive(state, value => value + 1);
        var derivedSubscription = derived.Subscribe(new RecordingObserver<int>());
        using var exporter = new ExporterWithNoStreams();
        host.Dispatcher.RunPosted();

        host.Dispatcher.Mode = PostMode.Refuses;
        OtherThread.Run(host.Dispose);
        Assert.Equal(1, host.Dispatcher.Refusals);
        Assert.Equal(1, input.Observers);

        switch (operation)
        {
            case "set":
                state.Set(2);
                break;
            case "edit":
                editable.Edit(2);
                break;
            case "publish":
                events.Publish(2);
                break;
            case "apply":
                list.Apply([new ListOp<BindingValue>.Clear()]);
                break;
            case "reconcile":
                list.Reconcile([]);
                break;
            case "subscribe":
                using (state.Subscribe(new RecordingObserver<int>()))
                {
                    Assert.Equal(0, input.Observers);
                }

                break;
            case "dispose":
                stateSubscription.Dispose();
                break;
            case "derived subscribe":
                using (derived.Subscribe(new RecordingObserver<int>()))
                {
                    Assert.Equal(0, input.Observers);
                }

                break;
            case "derived dispose":
                derivedSubscription.Dispose();
                break;
            case "drain":
                host.Loop.Drain();
                break;
            case "exporter call":
                exporter.Unsubscribe(0);
                break;
        }

        Assert.Equal(0, input.Observers);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void The_end_of_the_app_unwinding_through_a_turn_releases_nothing_while_a_source_is_binding()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(new RecordingObserver<int>());

        // Posted work raises a fault on another thread and then pumps the end of the app that the fault posted,
        // which unwinds through the work's own run.
        var failure = new InvalidOperationException("Something broke.");
        host.Loop.Post(() =>
        {
            OtherThread.Run(() => host.Loop.RaiseFault(failure));
            host.Dispatcher.RunNext();
        });

        var observersWhileBinding = -1;
        var source = new StateSource<Paused>(new Paused(1, () =>
        {
            Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext);
            observersWhileBinding = input.Observers;
        }));
        source.Set(new Paused(1, () => { }));

        Assert.Equal(1, observersWhileBinding);
        Assert.Equal(0, input.Observers);
        Assert.Same(failure, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void A_refused_post_of_work_releases_nothing_while_a_source_is_binding()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(new RecordingObserver<int>());

        var observersWhileBinding = -1;
        var source = new StateSource<Paused>(new Paused(1, () =>
        {
            host.Dispatcher.Mode = PostMode.Refuses;
            host.Loop.Post(() => { });
            Assert.True(host.Loop.IsStopped);
            observersWhileBinding = input.Observers;
        }));
        source.Set(new Paused(1, () => { }));

        Assert.Equal(1, observersWhileBinding);
        Assert.Equal(0, input.Observers);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_loop_another_thread_ended_is_found_when_a_source_of_an_older_loop_changes()
    {
        using var older = new LoopHarness();
        var bound = new StateSource<int>(0);
        using var boundSubscription = bound.Subscribe(new RecordingObserver<int>());
        older.Dispose();

        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(new RecordingObserver<int>());
        host.Dispatcher.Mode = PostMode.Refuses;
        OtherThread.Run(host.Dispose);
        Assert.Equal(1, input.Observers);

        // The source belongs to the older loop, so its thread check looks at that loop only.
        bound.Set(1);

        Assert.Equal(1, bound.Current);
        Assert.Equal(0, input.Observers);
    }

    [Fact]
    public void A_loop_that_a_release_creates_and_ends_is_released_in_the_same_pass()
    {
        using var host = new LoopHarness();
        var later = new HandWrittenState<int>(2);
        LoopHarness? created = null;
        IDisposable? laterSubscription = null;
        var input = new HandWrittenState<int>(1)
        {
            Disposing = () =>
            {
                created = new LoopHarness();
                laterSubscription = OahuState.Derive(later, value => value * 2)
                    .Subscribe(new RecordingObserver<int>());
                created.Dispose();
            },
        };
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(new RecordingObserver<int>());

        host.Dispose();

        using var made = Assert.IsType<LoopHarness>(created);
        using var second = laterSubscription;
        Assert.Equal(0, input.Observers);
        Assert.Equal(0, later.Observers);
    }

    [Fact]
    public void Creating_a_loop_is_not_interrupted_by_an_end_of_the_app_that_a_release_pumps()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1)
        {
            Disposing = () =>
            {
                if (host.Dispatcher.PostedCount > 0)
                    host.Dispatcher.RunNext();
            },
        };
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(new RecordingObserver<int>());
        var failure = new InvalidOperationException("Something broke.");
        host.Loop.RaiseFault(failure);
        host.Dispatcher.Mode = PostMode.Refuses;
        OtherThread.Run(host.Dispose);
        host.Dispatcher.Mode = PostMode.Queues;

        // Creating the next loop releases the older one's watch, whose disposer pumps the end of the app. That does
        // not come out of the creation: the older loop posts it again.
        using var next = new LoopHarness();
        input.Disposing = null;

        Assert.Same(next.Loop, OahuLoop.ForCurrentThread);
        Assert.Equal(0, input.Observers);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.Same(failure, Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext).InnerException);
        Assert.Empty(next.Sink.Faults);
    }

    [Theory]
    [InlineData("state")]
    [InlineData("events")]
    [InlineData("keyed list")]
    [InlineData("derived")]
    public void A_subscribe_is_not_interrupted_by_an_end_of_the_app_that_a_release_pumps(string kind)
    {
        using var host = new LoopHarness();
        var state = new StateSource<int>(1);
        var events = new EventSource<int>();
        var list = new KeyedListSource<BindingValue>();
        var derived = OahuState.Derive(state, value => value + 1);
        using var stateSubscription = state.Subscribe(new RecordingObserver<int>());
        using var eventsSubscription = events.Subscribe(new RecordingObserver<int>());
        using var listSubscription = list.Subscribe(new RecordingObserver<IReadOnlyList<ListOp<BindingValue>>>());
        using var derivedSubscription = derived.Subscribe(new RecordingObserver<int>());

        var input = new HandWrittenState<int>(1)
        {
            Disposing = () =>
            {
                if (host.Dispatcher.PostedCount > 0)
                    host.Dispatcher.RunNext();
            },
        };
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(new RecordingObserver<int>());
        var failure = new InvalidOperationException("Something broke.");
        host.Loop.RaiseFault(failure);
        host.Dispatcher.Mode = PostMode.Refuses;
        OtherThread.Run(host.Dispose);
        host.Dispatcher.Mode = PostMode.Queues;

        // The subscribe is the thread's next use of Oahu. The release that runs as it ends pumps the end of the app,
        // which does not come out of the subscribe: the loop posts it again.
        using var made = kind switch
        {
            "state" => state.Subscribe(new RecordingObserver<int>()),
            "events" => events.Subscribe(new RecordingObserver<int>()),
            "keyed list" => list.Subscribe(new RecordingObserver<IReadOnlyList<ListOp<BindingValue>>>()),
            _ => derived.Subscribe(new RecordingObserver<int>()),
        };
        input.Disposing = null;

        Assert.Equal(kind == "state" ? 2 : 1, state.ObserverCount);
        Assert.Equal(kind == "events" ? 2 : 1, events.ObserverCount);
        Assert.Equal(kind == "keyed list" ? 2 : 1, list.ObserverCount);
        Assert.Equal(0, input.Observers);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.Same(failure, Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext).InnerException);
    }

    [Fact]
    public void A_message_an_exporter_is_handing_out_is_an_operation_until_the_sink_returns()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(new RecordingObserver<int>());
        var bound = new StateSource<int>(0);
        using var boundSubscription = bound.Subscribe(new RecordingObserver<int>());
        var stream = new HandWrittenState<int>(0);
        var observersInsideTheSink = -1;
        var sink = new CallbackSink(() =>
        {
            bound.Set(bound.Current + 1);
            observersInsideTheSink = input.Observers;
        });
        using var exporter = new ExporterOfOneStream(stream);
        exporter.Connect(sink);
        exporter.Subscribe(0);

        host.Dispatcher.Mode = PostMode.Refuses;
        OtherThread.Run(host.Dispose);

        // The stream is not Oahu's own, and delivers outside any turn.
        stream.SetAndDeliverWithSafeRemoval(5);

        Assert.Equal(1, observersInsideTheSink);
        Assert.Equal(0, input.Observers);
    }

    [Fact]
    public void Disposing_another_threads_loop_is_an_operation_on_the_disposing_thread()
    {
        // A loop of another thread, with a watch to release, so that disposing it from here posts the cleanup.
        LoopHarness? elsewhere = null;
        IDisposable? elsewhereSubscription = null;
        OtherThread.Run(() =>
        {
            elsewhere = new LoopHarness();
            elsewhereSubscription = OahuState.Derive(new HandWrittenState<int>(1), value => value * 2)
                .Subscribe(new RecordingObserver<int>());
        });

        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(new RecordingObserver<int>());

        // The other loop's dispatcher calls back while it takes the post, and this thread's loop is disposed there.
        var observersInsideThePost = -1;
        elsewhere!.Dispatcher.BeforePost = () =>
        {
            host.Dispose();
            observersInsideThePost = input.Observers;
        };

        elsewhere.Dispose();

        Assert.Equal(1, observersInsideThePost);
        Assert.Equal(0, input.Observers);
        GC.KeepAlive(elsewhereSubscription);
    }

    [Fact]
    public void A_loop_whose_last_watch_was_removed_posts_nothing_when_another_thread_disposes_it()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        OahuState.Derive(input, value => value * 2).Subscribe(new RecordingObserver<int>()).Dispose();
        Assert.Equal(0, input.Observers);

        OtherThread.Run(host.Dispose);

        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_source_change_allocates_nothing_after_an_earlier_loop_released_its_watches()
    {
        using (var earlier = new LoopHarness())
        {
            var input = new HandWrittenState<int>(1);
            using var subscription = OahuState.Derive(input, value => value * 2)
                .Subscribe(new RecordingObserver<int>());
            earlier.Dispose();
            Assert.Equal(0, input.Observers);
        }

        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        using var observed = source.Subscribe(new RecordingObserver<int>());
        source.Set(1);
        source.Set(2);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var value = 0; value < 10_000; value++)
            source.Set(value);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void An_end_of_the_app_on_its_way_out_of_an_operation_is_not_replaced_by_one_that_a_release_pumps()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(new RecordingObserver<int>());

        // The accept function pumps the run loop, and so does the input's disposer.
        var editable = new EditableSource<int>(1, (current, proposed) =>
        {
            host.Dispatcher.RunNext();
            return proposed;
        });
        using var editableSubscription = editable.Subscribe(new RecordingObserver<int>());
        input.Disposing = () =>
        {
            if (host.Dispatcher.PostedCount > 0)
                host.Dispatcher.RunNext();
        };
        var first = new InvalidOperationException("First.");
        var second = new InvalidOperationException("Second.");
        OtherThread.Run(() => host.Loop.RaiseFault(first));
        OtherThread.Run(() => host.Loop.RaiseFault(second));

        // The first end of the app comes out of the edit. As the edit ends, the release pumps the second, which is
        // posted again and does not take the first one's place.
        var thrown = Assert.Throws<OahuFaultException>(() => editable.Edit(2));
        input.Disposing = null;

        Assert.Same(first, thrown.InnerException);
        Assert.Equal(0, input.Observers);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.Same(second, Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext).InnerException);
    }

    [Fact]
    public void A_cleanup_that_the_dispatcher_runs_on_another_thread_is_a_fault_and_releases_nothing()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(new RecordingObserver<int>());
        OtherThread.Run(host.Dispose);
        Assert.Equal(1, host.Dispatcher.PostedCount);

        OtherThread.Run(host.Dispatcher.RunNext);

        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(1, input.Observers);
    }

    [Fact]
    public void Two_ended_loops_of_one_thread_are_both_released_when_a_source_change_is_over()
    {
        using var host = new LoopHarness();
        var firstInput = new HandWrittenState<int>(1);
        using var first = OahuState.Derive(firstInput, value => value * 2).Subscribe(new RecordingObserver<int>());
        host.Dispatcher.Mode = PostMode.Refuses;
        OtherThread.Run(host.Dispose);

        // The second loop is created with a source's binding in progress, so nothing is released by creating it.
        LoopHarness? replacement = null;
        var secondInput = new HandWrittenState<int>(2);
        IDisposable? second = null;
        var observersDuringBinding = (0, 0);
        new StateSource<BindingValue>(new BindingValue(() =>
        {
            replacement = new LoopHarness();
            replacement.Dispatcher.Mode = PostMode.Refuses;
            second = OahuState.Derive(secondInput, value => value * 2).Subscribe(new RecordingObserver<int>());
            OtherThread.Run(replacement.Dispose);
            observersDuringBinding = (firstInput.Observers, secondInput.Observers);
        })).Set(new BindingValue());

        using var next = Assert.IsType<LoopHarness>(replacement);
        using var subscription = second;
        Assert.Equal((1, 1), observersDuringBinding);
        Assert.Equal(0, firstInput.Observers);
        Assert.Equal(0, secondInput.Observers);
        Assert.Empty(host.Sink.Faults);
        Assert.Empty(next.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Creating_a_replacement_releases_custom_inputs_after_worker_disposal(bool bindBeforeReplacement)
    {
        using var host = new LoopHarness();
        var releaseThread = 0;
        var input = new HandWrittenState<int>(1)
        {
            Disposing = () => releaseThread = Environment.CurrentManagedThreadId,
        };
        var derived = OahuState.Derive(input, value => value * 2);
        using var subscription = derived.Subscribe(new RecordingObserver<int>());
        Assert.Equal(1, input.Observers);

        OtherThread.Run(host.Dispose);
        Assert.Equal(1, input.Observers);

        // The owner thread's next use of Oahu releases what the ended loop held: a source's change, or else the
        // creation of the next loop.
        if (bindBeforeReplacement)
        {
            new StateSource<int>(0).Set(1);
            Assert.Equal(0, input.Observers);
        }

        using var next = new LoopHarness();

        Assert.Equal(0, input.Observers);
        Assert.Equal(Environment.CurrentManagedThreadId, releaseThread);
        Assert.Same(next.Loop, OahuLoop.ForCurrentThread);
    }

    [Fact]
    public void Replacing_a_loop_during_its_turn_defers_input_disposal_until_the_turn_exits()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var derived = OahuState.Derive(input, value => value * 2);
        using var subscription = derived.Subscribe(new RecordingObserver<int>());

        var observersDuringTurn = 0;
        host.Loop.Enqueue(new LoggingEntry("replace loop", [], () =>
        {
            OtherThread.Run(host.Dispose);
            using var replacement = new LoopHarness();
            observersDuringTurn = input.Observers;
        }));

        host.Dispatcher.RunPosted();

        Assert.Equal(1, observersDuringTurn);
        Assert.Equal(0, input.Observers);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Replacement_during_source_binding_releases_inputs_when_the_change_is_over(bool keyedList)
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var derived = OahuState.Derive(input, value => value * 2);
        using var subscription = derived.Subscribe(new RecordingObserver<int>());
        LoopHarness? replacement = null;
        var observersDuringBinding = 0;
        void ReplaceLoop()
        {
            if (replacement is not null)
                return;

            replacement = new LoopHarness();
            observersDuringBinding = input.Observers;
        }

        OtherThread.Run(host.Dispose);
        if (keyedList)
            new KeyedListSource<BindingValue>().Reconcile([new BindingValue(ReplaceLoop)]);
        else
            new StateSource<BindingValue>(new BindingValue(ReplaceLoop)).Set(new BindingValue());

        using var next = Assert.IsType<LoopHarness>(replacement);
        // Creating the loop released nothing while the source was binding. The end of the change did.
        Assert.Equal(1, observersDuringBinding);
        Assert.Equal(0, input.Observers);
        Assert.Equal(0, next.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
        Assert.Empty(next.Sink.Faults);
    }

    [Fact]
    public void Creating_a_replacement_during_custom_input_delivery_releases_the_ended_loops_watch_there()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        LoopHarness? replacement = null;
        using var observer = input.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value == 2)
                replacement = new LoopHarness();
        }));
        var derived = OahuState.Derive(input, value => value * 2);
        using var subscription = derived.Subscribe(new RecordingObserver<int>());
        OtherThread.Run(host.Dispose);

        try
        {
            // The input lets a subscription be disposed while it delivers, as every stream must, and does not call
            // an observer that was removed: the first observer was called, and the derived state's watch was not.
            input.SetAndDeliverWithSafeRemoval(2);

            var next = Assert.IsType<LoopHarness>(replacement);
            Assert.Equal(1, input.Observers);
            Assert.Equal(1, input.SafeDeliveries);
            Assert.Equal(0, next.Dispatcher.PostedCount);
            Assert.Empty(host.Sink.Faults);
            Assert.Empty(next.Sink.Faults);
        }
        finally
        {
            replacement?.Dispose();
        }
    }

    [Fact]
    public void Input_disposal_after_replacement_cannot_register_a_second_loop()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var derived = OahuState.Derive(input, value => value * 2);
        using var subscription = derived.Subscribe(new RecordingObserver<int>());
        InvalidOperationException? nestedFailure = null;
        OahuLoop? currentDuringDisposal = null;
        input.Disposing = () =>
        {
            currentDuringDisposal = OahuLoop.ForCurrentThread;
            nestedFailure = Assert.Throws<InvalidOperationException>(() => new LoopHarness());
        };

        OtherThread.Run(host.Dispose);
        using var replacement = new LoopHarness();
        replacement.Dispatcher.RunPosted();

        Assert.NotNull(nestedFailure);
        Assert.Same(replacement.Loop, currentDuringDisposal);
        Assert.Equal(0, input.Observers);
        Assert.Same(replacement.Loop, OahuLoop.ForCurrentThread);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Disposing_the_loop_releases_custom_inputs_and_later_subscriptions_only_replay()
    {
        using var host = new LoopHarness();
        var releases = 0;
        var input = new HandWrittenState<int>(1) { Disposing = () => releases++ };
        var doubled = OahuState.Derive(input, value => value * 2);
        var result = OahuState.Derive(doubled, value => value + 1);
        using var subscription = result.Subscribe(new RecordingObserver<int>());
        Assert.Equal(1, input.Observers);

        host.Dispose();
        Assert.Equal(0, input.Observers);

        input.Value = 3;
        var observer = new RecordingObserver<int>();
        using var replay = doubled.Subscribe(observer);
        Assert.Equal([6], observer.Values);
        Assert.Equal(7, result.Current);
        Assert.Equal(0, input.Observers);

        subscription.Dispose();
        Assert.Equal(1, releases);
    }

    [Fact]
    public void A_subscribe_after_the_loop_faults_replays_a_custom_inputs_current_computed_value()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var doubled = OahuState.Derive(input, value => value * 2);
        var existing = new RecordingObserver<int>();
        using var existingSubscription = doubled.Subscribe(existing);
        var newWatches = 0;
        input.Subscribing = () => newWatches++;

        var failure = new InvalidOperationException("The loop faulted.");
        host.Loop.RaiseFault(failure);
        input.Value = 2;
        var observer = new RecordingObserver<int>();
        using var subscription = doubled.Subscribe(observer);

        Assert.Equal([4], observer.Values);
        Assert.Equal([2], existing.Values);
        Assert.Equal(0, newWatches);

        // The loop has ended, and the subscribe was the thread's next use of Oahu: its watches were released when
        // the subscribe was over.
        Assert.Equal(0, input.Observers);
        Assert.Equal(0, host.Loop.QueuedCount);
        // The fault posts termination, and the replay posts no delivery turn.
        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.Same(failure, Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext).InnerException);
        Assert.Equal(0, input.Observers);
        Assert.Same(failure, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void Tracking_custom_input_watches_does_not_keep_an_abandoned_graph_alive()
    {
        using var host = new LoopHarness();
        var derived = SubscribeToAnUnrootedGraph();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(derived.TryGetTarget(out _));
        Assert.Same(host.Loop, OahuLoop.ForCurrentThread);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference<IOahuState<int>> SubscribeToAnUnrootedGraph()
        {
            var input = new HandWrittenState<int>(1);
            var state = OahuState.Derive(input, value => value * 2);
            state.Subscribe(new RecordingObserver<int>());
            return new WeakReference<IOahuState<int>>(state);
        }
    }

    [Fact]
    public void A_refused_post_during_custom_delivery_defers_disposal_until_the_owner_drains()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var derived = OahuState.Derive(input, value => value * 2);
        using var subscription = derived.Subscribe(new RecordingObserver<int>());

        host.Dispatcher.Mode = PostMode.Refuses;
        input.SetAndDeliver(2, snapshot: false);

        Assert.True(host.Loop.IsStopped);
        Assert.Equal(1, input.Observers);
        Assert.Equal(0, host.Loop.QueuedCount);
        host.Loop.Drain();
        Assert.Equal(0, input.Observers);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_refused_post_during_a_source_change_releases_custom_inputs_when_the_change_is_over(bool derivedDelivery)
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var input = new HandWrittenState<int>(1);
        var derived = OahuState.Derive(source, input, (x, y) => x + y);
        using var derivedSubscription = derived.Subscribe(new RecordingObserver<int>());
        using var sourceSubscription = derivedDelivery ? null : source.Subscribe(new RecordingObserver<int>());

        host.Dispatcher.Mode = PostMode.Refuses;
        source.Set(2);

        Assert.Equal(2, source.Current);
        Assert.True(host.Loop.IsStopped);
        Assert.Equal(1, host.Dispatcher.Refusals);
        Assert.Equal(0, host.Loop.QueuedCount);

        // Not inside the post, where the source was in the middle of its change, but when the change was over.
        Assert.Equal(0, input.Observers);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Nested_termination_preserves_the_first_fault_and_pending_input_cleanup(
        bool sameDerivedState, bool duringTurn)
    {
        using var host = new LoopHarness();
        var firstInput = new HandWrittenState<int>(1);
        var secondInput = new HandWrittenState<int>(2);
        var derived = sameDerivedState
            ? OahuState.Derive(firstInput, secondInput, (x, y) => x + y)
            : OahuState.Derive(firstInput, x => x);
        using var firstWatch = derived.Subscribe(new RecordingObserver<int>());
        using var secondWatch = sameDerivedState
            ? null
            : OahuState.Derive(secondInput, x => x).Subscribe(new RecordingObserver<int>());
        var firstFault = new InvalidOperationException("First.");
        var secondFault = new InvalidOperationException("Second.");
        void RaiseFaults()
        {
            OtherThread.Run(() => host.Loop.RaiseFault(firstFault));
            OtherThread.Run(() => host.Loop.RaiseFault(secondFault));
        }

        if (duringTurn)
        {
            host.Loop.Enqueue(new LoggingEntry("nested run loop", [], () =>
            {
                RaiseFaults();
                host.Dispatcher.RunNext();
            }));
        }
        else
        {
            RaiseFaults();
        }

        var pumped = false;
        void PumpTerminationOnce()
        {
            if (pumped)
                return;
            pumped = true;
            host.Dispatcher.RunNext();
        }

        firstInput.Disposing = PumpTerminationOnce;
        secondInput.Disposing = PumpTerminationOnce;
        var end = Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext);

        // The second end of the app came out of the first input's disposer. It did not replace the first, and was
        // posted again. It interrupted the release of the state it was in, whose remaining input waits for the
        // owner's next operation. The other state's release went ahead.
        Assert.Same(firstFault, end.InnerException);
        Assert.Equal(sameDerivedState ? 1 : 0, firstInput.Observers + secondInput.Observers);
        host.Dispose();
        Assert.Equal(0, firstInput.Observers);
        Assert.Equal(0, secondInput.Observers);
        Assert.Equal([firstFault, secondFault], host.Sink.Faults);
    }

    [Fact]
    public void A_release_that_an_end_of_the_app_interrupts_is_finished_by_the_owners_next_operation()
    {
        using var host = new LoopHarness();
        var first = new HandWrittenState<int>(1);
        var second = new HandWrittenState<int>(2);
        var derived = OahuState.Derive(first, second, (x, y) => x + y);
        using var watch = derived.Subscribe(new RecordingObserver<int>());
        var fault = new InvalidOperationException("Fault.");
        OtherThread.Run(() => host.Loop.RaiseFault(fault));

        // The first input's disposer pumps the end of the app, which interrupts the release of the state. It does
        // not come out of the dispose: the loop posts it again. The state's next input waits.
        first.Disposing = () =>
        {
            first.Disposing = null;
            host.Dispatcher.RunNext();
        };
        host.Dispose();
        Assert.Null(OahuLoop.ForCurrentThread);
        Assert.Equal(1, second.Observers);
        Assert.Equal(1, host.Dispatcher.PostedCount);

        // The owner's next operation, here another dispose, finishes the release.
        host.Dispose();
        Assert.Equal(0, first.Observers);
        Assert.Equal(0, second.Observers);
        Assert.Same(fault, Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext).InnerException);
    }

    [Fact]
    public void A_faulting_turn_finishes_its_queued_derived_delivery_before_releasing_custom_inputs()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var derived = OahuState.Derive(input, value => value * 2);
        var observersDuringDelivery = 0;
        var observer = new RecordingObserver<int>(then: value =>
        {
            if (value == 4)
                observersDuringDelivery = input.Observers;
        });
        using var subscription = derived.Subscribe(observer);
        var failure = new InvalidOperationException("The earlier entry faulted.");
        host.Loop.Enqueue(new LoggingEntry("faulting entry", [], () => throw failure));
        input.SetAndDeliver(2);

        host.Dispatcher.RunNext();

        Assert.Equal([2, 4], observer.Values);
        Assert.Equal(1, observersDuringDelivery);
        Assert.Equal(0, input.Observers);
        Assert.Same(failure, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void Releasing_a_custom_watch_that_pumps_the_dispatcher_preserves_the_posted_replay_fault()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1)
        {
            Disposing = () =>
            {
                if (host.Dispatcher.PostedCount > 0)
                    host.Dispatcher.RunNext();
            },
        };
        var derived = OahuState.Derive(input, value => value * 2);
        var failure = new InvalidOperationException("The observer failed during replay.");

        using var subscription = derived.Subscribe(new RecordingObserver<int>(then: _ => throw failure));

        Assert.Empty(host.FailFasts);
        Assert.Empty(host.LastResorts);
        Assert.Same(failure, Assert.Single(host.Sink.Faults));
        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.Same(failure, Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext).InnerException);
        Assert.Equal(0, input.Observers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ending_during_attach_releases_the_loops_watches_when_the_subscribe_is_over(bool refusePost)
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        using var sourceWatch = source.Subscribe(new RecordingObserver<int>());
        var outer = new HandWrittenState<int>(0);
        var attachingInput = new HandWrittenState<int>(1)
        {
            Subscribing = () =>
            {
                if (refusePost)
                    source.Set(1);
                else
                    OtherThread.Run(host.Dispose);
            },
        };
        var attaching = OahuState.Derive(attachingInput, static value => value * 2);
        var replay = new RecordingObserver<int>();
        IDisposable? attachingWatch = null;
        using var sibling = outer.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value != 0)
                attachingWatch = attaching.Subscribe(replay);
        }));
        using var existing = OahuState.Derive(outer, static value => value * 2)
            .Subscribe(new RecordingObserver<int>());
        if (refusePost)
            host.Dispatcher.Mode = PostMode.Refuses;

        // The outer input lets a subscription be disposed while it delivers, as every stream must. The subscribe made
        // from its delivery ended the loop while it attached, and released the loop's watches when it was over: its
        // own, and the one on the input that was delivering.
        outer.SetAndDeliverWithSafeRemoval(2);

        // The watch that was removed during the delivery was not called.
        Assert.Equal(1, outer.SafeDeliveries);
        using var attached = attachingWatch;
        Assert.Equal([2], replay.Values);
        Assert.Equal(0, host.Loop.QueuedCount);
        if (refusePost)
            Assert.Equal(1, host.Dispatcher.Refusals);

        Assert.Equal(1, outer.Observers);
        Assert.Equal(0, attachingInput.Observers);
        Assert.Empty(host.Sink.Faults);
    }

    public enum ReplacementTiming
    {
        AfterAttach,
        DuringAttach,
        DisposedDuringAttach,
        UnregisteredDuringAttach,
    }

    [Theory]
    [InlineData(ReplacementTiming.AfterAttach)]
    [InlineData(ReplacementTiming.DuringAttach)]
    [InlineData(ReplacementTiming.DisposedDuringAttach)]
    [InlineData(ReplacementTiming.UnregisteredDuringAttach)]
    public void A_watch_registered_after_its_loop_ended_during_attach_is_released_when_the_subscribe_is_over(ReplacementTiming timing)
    {
        using var host = new LoopHarness();
        LoopHarness? replacement = null;
        var input = new HandWrittenState<int>(1)
        {
            Subscribing = () =>
            {
                host.Dispose();
                if (timing == ReplacementTiming.AfterAttach)
                    return;

                replacement = new LoopHarness();
                if (timing is ReplacementTiming.DisposedDuringAttach or ReplacementTiming.UnregisteredDuringAttach)
                    OtherThread.Run(replacement.Dispose);

                if (timing == ReplacementTiming.UnregisteredDuringAttach)
                {
                    // Looking up a loop to bind this source clears the disposed replacement's registration.
                    new StateSource<int>(0).Set(1);
                    Assert.Equal(0, replacement.Dispatcher.PostedCount);
                }
            },
        };
        var observer = new RecordingObserver<int>();
        using var subscription = OahuState.Derive(input, static value => value * 2).Subscribe(observer);

        // The watch was registered with a loop that had ended already. It is released when the subscribe is over.
        Assert.Equal([2], observer.Values);
        Assert.Equal(0, input.Observers);
        using var next = replacement ?? new LoopHarness();
        Assert.Empty(host.Sink.Faults);
        Assert.Empty(next.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_replacement_loop_does_not_post_cleanup_when_attachment_leaves_no_watch(bool partialAttach)
    {
        using var host = new LoopHarness();
        LoopHarness? replacement = null;
        var failure = new InvalidOperationException("The input refused to subscribe.");
        var input = new HandWrittenState<int>(1)
        {
            Subscribing = () =>
            {
                host.Dispose();
                replacement = new LoopHarness();
                throw failure;
            },
        };
        var first = new HandWrittenState<int>(2);
        var derived = partialAttach
            ? OahuState.Derive(first, input, static (a, b) => a + b)
            : OahuState.Derive(input, static value => value * 2);

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(
            () => derived.Subscribe(new RecordingObserver<int>())));

        using var next = Assert.IsType<LoopHarness>(replacement);
        Assert.Equal(0, next.Dispatcher.PostedCount);
        Assert.Equal(0, input.Observers);
        Assert.Equal(0, first.Observers);
    }

    [Fact]
    public void A_custom_input_delivery_off_thread_after_loop_disposal_is_ignored()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var doubled = OahuState.Derive(input, value => value * 2);
        var observer = new RecordingObserver<int>();
        using var subscription = doubled.Subscribe(observer);
        OtherThread.Run(host.Dispose);
        Assert.Equal(1, input.Observers);

        OtherThread.Run(() => input.SetAndDeliver(2));

        Assert.Empty(host.Sink.Faults);

        // Only the cleanup that the disposing thread posted.
        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.Equal([2], observer.Values);
        Assert.Equal(4, doubled.Current);
        Assert.Equal(1, input.Observers);

        Assert.Null(OahuLoop.ForCurrentThread);
        host.Dispose();
        Assert.Equal(0, input.Observers);
    }

    [Fact]
    public void The_drain_of_a_native_call_waits_for_source_binding_if_a_worker_disposed_the_loop()
    {
        using var host = new LoopHarness();
        var releases = 0;
        var input = new HandWrittenState<int>(1)
        {
            Disposing = () => releases++,
        };
        using var subscription = OahuState.Derive(input, value => value * 2)
            .Subscribe(new RecordingObserver<int>());
        using var exporter = new ExporterWithNoStreams();

        // With the source binding lock held, a worker disposes the loop, and then the native side makes a call, as
        // it can from a run loop pumped there. The drain at the end of that call finds the loop ended.
        var called = false;
        var source = new StateSource<Paused>(new Paused(1, () =>
        {
            OtherThread.Run(host.Dispose);
            exporter.Unsubscribe(0);

            called = true;
            Assert.Equal(0, releases);
            Assert.Equal(1, input.Observers);
        }));

        source.Set(new Paused(1, () => { }));
        Assert.True(called);

        host.Dispatcher.RunPosted();
        Assert.Equal(1, releases);
        Assert.Equal(0, input.Observers);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Turn_exit_waits_for_source_binding_if_a_worker_disposes_the_loop(bool postedWork, bool refuseRetry)
    {
        using var host = new LoopHarness();
        var releaseThreads = new List<int>();
        var input = new HandWrittenState<int>(1)
        {
            Disposing = () => releaseThreads.Add(Environment.CurrentManagedThreadId),
        };
        using var subscription = OahuState.Derive(input, value => value * 2)
            .Subscribe(new RecordingObserver<int>());

        var ran = false;
        void DisposeDuringRun()
        {
            ran = true;
            if (refuseRetry)
                host.Dispatcher.Mode = PostMode.Refuses;
            OtherThread.Run(host.Dispose);
        }

        if (postedWork)
            host.Loop.Post(DisposeDuringRun);
        else
            host.Loop.Enqueue(new LoggingEntry("dispose", [], DisposeDuringRun));

        // Pump a callback that starts while the loop is still live, with the source binding lock held.
        var source = new StateSource<Paused>(new Paused(1, () =>
        {
            host.Dispatcher.RunNext();

            Assert.True(ran);
            Assert.Empty(releaseThreads);
            Assert.Equal(1, input.Observers);
        }));

        source.Set(new Paused(1, () => { }));

        // The release ran when the change was over, whether or not the dispatcher took the post that the disposing
        // thread made.
        Assert.Equal([Environment.CurrentManagedThreadId], releaseThreads);
        Assert.Equal(0, input.Observers);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Posted_cleanup_waits_for_source_binding_after_worker_disposal(bool postWorkFirst)
    {
        using var host = new LoopHarness();
        var releaseThreads = new List<int>();
        var input = new HandWrittenState<int>(1)
        {
            Disposing = () => releaseThreads.Add(Environment.CurrentManagedThreadId),
        };
        var observer = new RecordingObserver<int>();
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(observer);
        var workRan = false;
        if (postWorkFirst)
            host.Loop.Post(() => workRan = true);
        input.SetAndDeliver(2);
        OtherThread.Run(host.Dispose);

        var source = new StateSource<Paused>(new Paused(1, () =>
        {
            var nested = new StateSource<Paused>(new Paused(1, host.Dispatcher.RunPosted));
            nested.Set(new Paused(1, () => { }));

            Assert.Equal(0, host.Dispatcher.PostedCount);
            Assert.Equal(0, host.Loop.QueuedCount);
            Assert.Equal(1, input.Observers);
        }));
        source.Set(new Paused(1, () => { }));

        // The pump inside the two comparisons ran the cleanup that the disposing thread posted. Nothing was released
        // there, and the end of the outer change released it.
        Assert.Equal([Environment.CurrentManagedThreadId], releaseThreads);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Null(OahuLoop.ForCurrentThread);
        Assert.Equal(0, input.Observers);
        Assert.Equal([2], observer.Values);
        Assert.False(workRan);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_refused_cleanup_post_leaves_the_release_to_the_end_of_the_next_source_change(bool replaceDuringBinding)
    {
        using var host = new LoopHarness();
        LoopHarness? replacement = null;
        var valuesSeenByDisposer = new List<int>();
        var source = new StateSource<Paused>(new Paused(1, () =>
        {
            host.Dispatcher.RunNext();
            if (replaceDuringBinding)
                replacement = new LoopHarness();
        }));
        var input = new HandWrittenState<int>(1)
        {
            Disposing = () => valuesSeenByDisposer.Add(source.Current.Number),
        };
        var observer = new RecordingObserver<int>();
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(observer);
        input.SetAndDeliver(2);

        // The dispatcher refuses the cleanup that the disposing thread posts.
        host.Dispatcher.Mode = PostMode.Refuses;
        OtherThread.Run(host.Dispose);

        try
        {
            source.Set(new Paused(2, () => { }));

            Assert.Equal(1, host.Dispatcher.Refusals);
            Assert.Equal(0, host.Dispatcher.PostedCount);
            Assert.Equal(0, input.Observers);
            Assert.Equal([2], valuesSeenByDisposer);
            Assert.Equal([2], observer.Values);
            Assert.Empty(host.Sink.Faults);
        }
        finally
        {
            replacement?.Dispose();
            replacement?.Dispatcher.RunPosted();
        }
    }

    [Fact]
    public void A_refused_post_during_a_custom_inputs_delivery_releases_nothing_inside_the_post()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var observer = new RecordingObserver<int>();
        using var subscription = OahuState.Derive(input, value => value * 2).Subscribe(observer);
        var workRan = false;
        host.Loop.Post(() => workRan = true);
        host.Dispatcher.BeforePost = () =>
        {
            host.Dispatcher.BeforePost = null;
            OtherThread.Run(host.Dispose);
            var source = new StateSource<Paused>(new Paused(1, host.Dispatcher.RunNext));
            source.Set(new Paused(1, () => { }));
            host.Dispatcher.Mode = PostMode.Refuses;
        };

        input.SetAndDeliver(2, snapshot: false);

        Assert.False(workRan);
        Assert.Equal([2], observer.Values);

        // Only the turn's post was refused. Nothing was released inside it, where the input was still delivering.
        Assert.Equal(1, host.Dispatcher.Refusals);
        Assert.Equal(1, input.Observers);
        host.Dispose();
        Assert.Equal(0, input.Observers);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_bound_source_change_inside_custom_delivery_releases_the_ended_loops_watch_when_it_is_over()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        using var sourceSubscription = source.Subscribe(observer);
        var input = new HandWrittenState<int>(0);
        using var sibling = input.Subscribe(new RecordingObserver<int>(then: value =>
        {
            source.Set(value);
            // Check before the derived watcher can drop the same queued work.
            Assert.Equal(0, host.Loop.QueuedCount);
        }));
        var derived = OahuState.Derive(input, static value => value * 2);
        using var derivedSubscription = derived.Subscribe(new RecordingObserver<int>());

        source.Set(1);
        OtherThread.Run(host.Dispose);
        Assert.Equal(1, host.Loop.QueuedCount);

        // The input lets a subscription be disposed while it delivers, as every stream must. The change of the bound
        // source, made from its delivery, released the ended loop's watch when it was over.
        input.SetAndDeliverWithSafeRemoval(2);

        Assert.Equal(2, source.Current);
        Assert.Equal([0], observer.Values);
        Assert.Equal(1, input.Observers);

        // The watch that was removed during the delivery was not called.
        Assert.Equal(1, input.SafeDeliveries);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_nested_dispatcher_pass_during_custom_delivery_releases_the_idle_loops_watches()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        using var sourceSubscription = source.Subscribe(new RecordingObserver<int>());
        var input = new HandWrittenState<int>(0);
        using var setter = input.Subscribe(new RecordingObserver<int>(then: source.Set));
        using var pump = input.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value != 0)
                host.Dispatcher.RunPosted();
        }));
        var derived = OahuState.Derive(input, static value => value * 2);
        using var derivedSubscription = derived.Subscribe(new RecordingObserver<int>());

        // The disposing thread posted the cleanup.
        OtherThread.Run(host.Dispose);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        var ranNestedWork = false;
        Assert.True(host.Dispatcher.TryPost(() => ranNestedWork = true));

        // The input lets a subscription be disposed while it delivers, as every stream must, and does not call an
        // observer that was removed: the two observers were called, and the derived state's watch was not.
        input.SetAndDeliverWithSafeRemoval(1);

        Assert.True(ranNestedWork);
        Assert.Equal(1, source.Current);
        Assert.Equal(2, input.Observers);
        Assert.Equal(2, input.SafeDeliveries);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_custom_input_delivery_drops_queued_work_after_disposal_on_another_thread()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var doubled = OahuState.Derive(input, value => value * 2);
        var observer = new RecordingObserver<int>();
        using var subscription = doubled.Subscribe(observer);

        input.SetAndDeliver(2);
        OtherThread.Run(host.Dispose);
        Assert.Equal(1, host.Loop.QueuedCount);

        // The turn, and the cleanup that the disposing thread posted.
        Assert.Equal(2, host.Dispatcher.PostedCount);

        input.SetAndDeliver(3, snapshot: false);

        Assert.Equal(1, input.Observers);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(2, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
        Assert.Equal([2], observer.Values);
        Assert.Equal(6, doubled.Current);

        host.Dispatcher.RunNext();
        Assert.Equal(0, input.Observers);
        Assert.Equal([2], observer.Values);
    }

    [Fact]
    public void A_function_that_throws_on_a_read_throws_to_the_reader()
    {
        var count = new StateSource<int>(0);
        var inverse = OahuState.Derive(count, value => 10 / value);

        Assert.Throws<DivideByZeroException>(() => inverse.Current);
        count.Set(5);
        Assert.Equal(2, inverse.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_failed_evaluation_discards_derived_values_computed_before_the_failure(bool handWritten)
    {
        var source = new StateSource<int>(0);
        var written = new HandWrittenState<int>(0);
        IOahuState<int> count = handWritten ? written : source;
        var shared = OahuState.Derive(count, value => value);
        var doubled = OahuState.Derive(shared, value => value * 2);
        var inverse = OahuState.Derive(shared, value => 10 / value);
        var result = OahuState.Derive(doubled, inverse, (first, second) => first + second);

        Assert.Throws<DivideByZeroException>(() => result.Current);

        source.Set(5);
        written.Value = 5;
        Assert.Equal(12, result.Current);
    }

    [Fact]
    public void A_function_that_throws_during_a_subscribe_throws_to_the_subscriber_and_subscribes_nothing()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(0);
        var inverse = OahuState.Derive(input, value => 10 / value);
        var observer = new RecordingObserver<int>();

        Assert.Throws<DivideByZeroException>(() => inverse.Subscribe(observer));

        Assert.Equal(0, input.Observers);
        Assert.Empty(observer.Values);
        Assert.Empty(host.Sink.Faults);

        // And it can be subscribed to once the function succeeds.
        input.SetAndDeliver(5);
        using var subscription = inverse.Subscribe(observer);
        Assert.Equal([2], observer.Values);
    }

    [Fact]
    public void A_function_that_throws_during_a_subscribe_is_what_the_subscriber_is_thrown_even_if_the_cleanup_throws()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(0) { DisposeThrows = true };
        var inverse = OahuState.Derive(input, value => 10 / value);

        Assert.Throws<DivideByZeroException>(() => inverse.Subscribe(new RecordingObserver<int>()));

        // The cleanup's exception is a fault of its own.
        Assert.Equal(0, input.Observers);
        Assert.Equal("The subscription could not be disposed.", Assert.Single(host.Sink.Faults).Message);
    }

    [Fact]
    public void An_input_whose_subscription_throws_when_disposed_is_a_fault_and_the_other_inputs_are_still_released()
    {
        using var host = new LoopHarness();
        var first = new HandWrittenState<int>(1) { DisposeThrows = true };
        var second = new HandWrittenState<int>(2);
        var sum = OahuState.Derive(first, second, (x, y) => x + y);
        var subscription = sum.Subscribe(new RecordingObserver<int>());

        subscription.Dispose();

        Assert.Equal("The subscription could not be disposed.", Assert.Single(host.Sink.Faults).Message);
        Assert.Equal(0, first.Observers);
        Assert.Equal(0, second.Observers);
    }

    [Fact]
    public void The_end_of_the_app_during_the_replay_is_what_the_subscriber_is_thrown_even_if_the_cleanup_throws()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1) { DisposeThrows = true };
        var doubled = OahuState.Derive(input, value => value * 2);
        var broke = new InvalidOperationException("Something broke.");

        // The observer pumps a nested run loop, as a modal dialog does, and the end of the app runs there.
        var thrown = Assert.Throws<OahuFaultException>(() => doubled.Subscribe(new RecordingObserver<int>(then: _ =>
        {
            host.Loop.RaiseFault(broke);
            host.Dispatcher.RunPosted();
        })));

        Assert.Same(broke, thrown.InnerException);
        Assert.Equal(0, input.Observers);
        Assert.Equal(2, host.Sink.Faults.Count);
    }

    [Fact]
    public void A_subscribe_from_inside_an_inputs_own_subscribe_throws_and_nothing_stays_watched()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var doubled = OahuState.Derive(input, value => value * 2);
        var inner = new RecordingObserver<int>();
        var outer = new RecordingObserver<int>();
        input.Subscribing = () => doubled.Subscribe(inner);

        var thrown = Assert.Throws<InvalidOperationException>(() => doubled.Subscribe(outer));

        Assert.IsNotType<OahuFaultException>(thrown);
        Assert.Contains("starting or stopping to watch", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(0, input.Observers);
        Assert.Empty(inner.Values);
        Assert.Empty(outer.Values);
        Assert.Empty(host.Sink.Faults);

        // And it works again once the input behaves.
        input.Subscribing = null;
        using var subscription = doubled.Subscribe(outer);
        Assert.Equal([2], outer.Values);
        Assert.Equal(1, input.Observers);
    }

    [Fact]
    public void A_subscribe_from_inside_an_inputs_own_dispose_is_refused_and_is_a_fault()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var doubled = OahuState.Derive(input, value => value * 2);
        var inner = new RecordingObserver<int>();
        var subscription = doubled.Subscribe(new RecordingObserver<int>());
        input.Disposing = () => doubled.Subscribe(inner);

        subscription.Dispose();

        var fault = Assert.IsType<InvalidOperationException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("starting or stopping to watch", fault.Message, StringComparison.Ordinal);
        Assert.Equal(0, input.Observers);
        Assert.Empty(inner.Values);
    }

    [Fact]
    public void A_function_that_throws_during_a_subscribe_leaves_the_other_observers_watching()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(5);
        var inverse = OahuState.Derive(input, value => 10 / value);
        var observer = new RecordingObserver<int>();
        using var subscription = inverse.Subscribe(observer);

        input.Value = 0;
        Assert.Throws<DivideByZeroException>(() => inverse.Subscribe(new RecordingObserver<int>()));

        Assert.Equal(1, input.Observers);
        input.SetAndDeliver(10);
        host.Dispatcher.RunPosted();
        Assert.Equal([2, 1], observer.Values);
    }

    [Fact]
    public void A_function_that_throws_in_a_delivery_is_a_fault_and_no_observer_receives_a_value()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(5);
        var inverse = OahuState.Derive(count, value => 10 / value);
        var observer = new RecordingObserver<int>();
        using var subscription = inverse.Subscribe(observer);

        count.Set(0);
        host.Dispatcher.RunNext();

        Assert.IsType<DivideByZeroException>(Assert.Single(host.Sink.Faults));
        Assert.Equal([2], observer.Values);
    }

    [Fact]
    public void A_subscribe_on_a_thread_with_no_loop_throws_and_watches_and_binds_nothing()
    {
        var input = new HandWrittenState<int>(1);
        var doubled = OahuState.Derive(input, value => value * 2);

        var thrown = Assert.Throws<InvalidOperationException>(() => doubled.Subscribe(new RecordingObserver<int>()));

        Assert.IsNotType<OahuFaultException>(thrown);
        Assert.Contains("derived state", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(0, input.Observers);

        // Not bound: a loop made later on this thread is the one it binds to.
        using var host = new LoopHarness();
        var observer = new RecordingObserver<int>();
        using var subscription = doubled.Subscribe(observer);
        Assert.Equal([2], observer.Values);
    }

    [Fact]
    public void A_subscribe_off_the_loops_thread_is_a_fault_and_subscribes_nothing()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var doubled = OahuState.Derive(input, value => value * 2);
        using var subscription = doubled.Subscribe(new RecordingObserver<int>());
        var observer = new RecordingObserver<int>();

        var thrown = OtherThread.Catch(() => doubled.Subscribe(observer));

        var fault = Assert.IsType<OahuFaultException>(thrown);
        Assert.Contains("derived state was subscribed to off", fault.Message, StringComparison.Ordinal);
        Assert.Single(host.Sink.Faults);
        Assert.Empty(observer.Values);
    }

    [Fact]
    public void Disposing_a_subscription_off_the_loops_thread_is_a_fault_and_disposes_nothing()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var observer = new RecordingObserver<int>();
        var subscription = doubled.Subscribe(observer);

        var thrown = OtherThread.Catch(subscription.Dispose);

        var fault = Assert.IsType<OahuFaultException>(thrown);
        Assert.Contains("subscription to a derived state", fault.Message, StringComparison.Ordinal);
        Assert.Single(host.Sink.Faults);
    }

    [Fact]
    public void An_input_bound_to_another_threads_loop_refuses_the_watch_and_no_input_stays_watched()
    {
        using var foreign = new ForeignLoop();
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var sum = OahuState.Derive(input, foreign.Source, (x, y) => x + y);
        var observer = new RecordingObserver<int>();

        Assert.Throws<OahuFaultException>(() => sum.Subscribe(observer));

        Assert.Equal(0, input.Observers);
        Assert.Empty(observer.Values);
        Assert.Single(foreign.Harness.Sink.Faults);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_first_subscription_after_the_loop_stops_checks_builtin_input_threads(bool nested)
    {
        using var foreign = new ForeignLoop();
        using var host = new LoopHarness();
        var customSubscriptions = 0;
        var custom = new HandWrittenState<int>(1) { Subscribing = () => customSubscriptions++ };
        var builtIn = nested ? OahuState.Derive(foreign.Source, value => value * 2) : foreign.Source;
        var sum = OahuState.Derive(custom, builtIn, (x, y) => x + y);
        var observer = new RecordingObserver<int>();
        host.Dispatcher.Mode = PostMode.Refuses;
        host.Loop.Post(static () => { });
        Assert.True(host.Loop.IsStopped);

        Assert.Throws<OahuFaultException>(() => sum.Subscribe(observer));

        Assert.Equal(0, customSubscriptions);
        Assert.Empty(observer.Values);
        Assert.Single(foreign.Harness.Sink.Faults);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_observer_that_throws_is_a_fault_and_the_others_still_receive_the_value()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var failure = new InvalidOperationException("No.");
        var observer = new RecordingObserver<int>();
        using var first = doubled.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value == 4)
                throw failure;
        }));
        using var second = doubled.Subscribe(observer);

        count.Set(2);
        host.Dispatcher.RunNext();

        Assert.Same(failure, Assert.Single(host.Sink.Faults));
        Assert.Equal([2, 4], observer.Values);
    }

    [Fact]
    public void An_observer_can_set_the_input_during_its_callback()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var observer = new RecordingObserver<int>(then: value =>
        {
            if (value == 4)
                count.Set(5);
        });
        using var subscription = doubled.Subscribe(observer);

        count.Set(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([2, 4, 10], observer.Values);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void Disposing_the_loop_during_a_derived_delivery_still_reaches_later_observers()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var first = new RecordingObserver<int>(then: value =>
        {
            if (value == 4)
                host.Loop.Dispose();
        });
        var second = new RecordingObserver<int>();
        using var firstSubscription = doubled.Subscribe(first);
        using var secondSubscription = doubled.Subscribe(second);

        count.Set(2);
        host.Dispatcher.RunNext();

        Assert.Equal([2, 4], first.Values);
        Assert.Null(OahuLoop.ForCurrentThread);
        Assert.Equal([2, 4], second.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_derived_delivery_already_queued_runs_after_an_earlier_entry_faults()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var wasFaultedDuringDelivery = false;
        var observer = new RecordingObserver<int>(then: value =>
        {
            if (value == 4)
                wasFaultedDuringDelivery = host.Loop.IsFaulted;
        });
        using var subscription = doubled.Subscribe(observer);
        var failure = new InvalidOperationException("The earlier entry faulted.");

        host.Loop.Enqueue(new LoggingEntry("faulting entry", [], () => throw failure));
        count.Set(2);
        host.Dispatcher.RunNext();

        Assert.True(host.Loop.IsFaulted);
        Assert.Same(failure, Assert.Single(host.Sink.Faults));
        Assert.Equal([2, 4], observer.Values);
        Assert.True(wasFaultedDuringDelivery);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_subscribe_after_the_loop_ends_replays_the_current_computed_value(bool faulted)
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var existing = new RecordingObserver<int>();
        using var existingSubscription = doubled.Subscribe(existing);

        if (faulted)
            host.Loop.RaiseFault(new InvalidOperationException("The loop faulted."));
        else
            host.Loop.Dispose();

        count.Set(2);
        var observer = new RecordingObserver<int>();
        using var subscription = doubled.Subscribe(observer);

        Assert.Equal([4], observer.Values);
        Assert.Equal([2], existing.Values);
        Assert.Equal(0, host.Loop.QueuedCount);
        // Faulting posts the end of the app, and neither path posts a delivery turn.
        Assert.Equal(faulted ? 1 : 0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void Once_its_loop_is_disposed_it_still_computes_and_delivers_nothing()
    {
        var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var observer = new RecordingObserver<int>();
        using var subscription = doubled.Subscribe(observer);

        host.Dispose();
        count.Set(2);

        Assert.Equal(4, doubled.Current);
        Assert.Equal([2], observer.Values);
        Assert.Equal(0, host.Loop.QueuedCount);
    }

    [Fact]
    public void A_change_of_a_source_whose_loop_has_ended_delivers_nothing_through_a_derived_state_on_a_newer_loop()
    {
        var ended = new LoopHarness();
        var old = new StateSource<int>(1);
        old.Subscribe(new RecordingObserver<int>()).Dispose();
        ended.Dispose();

        using var host = new LoopHarness();
        var live = new StateSource<int>(10);
        var doubled = OahuState.Derive(old, value => value * 2);
        var sum = OahuState.Derive(old, live, (x, y) => x + y);
        var doubledObserver = new RecordingObserver<int>();
        var sumObserver = new RecordingObserver<int>();
        using var first = doubled.Subscribe(doubledObserver);
        using var second = sum.Subscribe(sumObserver);

        old.Set(2);

        // The old source follows its own loop, which delivers nothing more.
        Assert.Equal(4, doubled.Current);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal([2], doubledObserver.Values);

        // A change of the live input still delivers, computed from both.
        live.Set(20);
        host.Dispatcher.RunPosted();
        Assert.Equal([2], doubledObserver.Values);
        Assert.Equal([11, 22], sumObserver.Values);
    }

    [Fact]
    public void A_function_runs_at_the_next_read_after_its_inputs_changed_and_not_again_until_they_change()
    {
        // An edit needs a loop; a set and a read do not.
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var name = new EditableSource<string>("a");
        var unrelated = new StateSource<int>(0);
        var calls = 0;
        var label = OahuState.Derive(count, name, (number, text) =>
        {
            calls++;
            return $"{text}{number}";
        });

        Assert.Equal("a1", label.Current);
        Assert.Equal("a1", label.Current);
        Assert.Equal(1, calls);

        // A change of a source it is not computed from runs nothing.
        unrelated.Set(1);
        Assert.Equal("a1", label.Current);
        Assert.Equal(1, calls);

        count.Set(2);
        Assert.Equal("a2", label.Current);
        Assert.Equal("a2", label.Current);
        Assert.Equal(2, calls);

        name.Edit("b");
        Assert.Equal("b2", label.Current);
        name.Set("c");
        Assert.Equal("c2", label.Current);
        Assert.Equal("c2", label.Current);
        Assert.Equal(4, calls);

        // A set to the value a source already has is no change.
        count.Set(2);
        Assert.Equal("c2", label.Current);
        Assert.Equal(4, calls);

        // Several changes before the next read run it once, with the latest values.
        count.Set(3);
        count.Set(4);
        name.Set("d");
        Assert.Equal("d4", label.Current);
        Assert.Equal(5, calls);
    }

    [Fact]
    public void A_graph_with_many_paths_computes_each_state_once_for_a_change_and_nothing_for_a_second_read()
    {
        var count = new StateSource<int>(1);
        var calls = 0;
        TResult Counted<TResult>(TResult value)
        {
            calls++;
            return value;
        }

        // Forty layers of two paths each: about a million million paths lead to the first state, so this ends only
        // if neither the functions nor the checks are repeated for each path.
        var result = OahuState.Derive(count, value => Counted(value));
        for (var layer = 0; layer < 40; layer++)
        {
            var left = OahuState.Derive(result, value => Counted(value + 1));
            var right = OahuState.Derive(result, value => Counted(value - 1));
            result = OahuState.Derive(left, right, (x, y) => Counted(Math.Max(x, y)));
        }

        Assert.Equal(41, result.Current);
        Assert.Equal(121, calls);
        Assert.Equal(41, result.Current);
        Assert.Equal(121, calls);

        count.Set(2);
        Assert.Equal(42, result.Current);
        Assert.Equal(242, calls);
    }

    [Fact]
    public void A_chain_in_which_every_state_has_an_observer_computes_each_state_once_for_a_change()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(0);
        var calls = 0;
        var observers = new List<RecordingObserver<int>>();
        IOahuState<int> last = count;
        for (var i = 0; i < 100; i++)
        {
            last = OahuState.Derive(last, value =>
            {
                calls++;
                return value + 1;
            });
            var observer = new RecordingObserver<int>();
            observers.Add(observer);
            last.Subscribe(observer);
        }

        calls = 0;
        count.Set(1);
        host.Dispatcher.RunPosted();

        Assert.Equal(100, calls);
        Assert.Equal([100, 101], observers[^1].Values);
        Assert.Equal([1, 2], observers[0].Values);
    }

    [Fact]
    public void A_result_equal_to_the_one_before_runs_nothing_computed_from_it()
    {
        var account = new StateSource<string?>(null);
        var innerCalls = 0;
        var outerCalls = 0;
        var isSignedOut = OahuState.Derive(account, value =>
        {
            innerCalls++;
            return value is null;
        });
        var title = OahuState.Derive(isSignedOut, signedOut =>
        {
            outerCalls++;
            return signedOut ? "Sign in" : "Account";
        });
        Assert.Equal("Sign in", title.Current);

        account.Set("ada");
        Assert.Equal("Account", title.Current);
        account.Set("grace");
        Assert.Equal("Account", title.Current);
        account.Set("alan");
        Assert.Equal("Account", title.Current);

        Assert.Equal(4, innerCalls);
        Assert.Equal(2, outerCalls);
    }

    [Fact]
    public void A_function_that_throws_keeps_nothing_so_the_next_read_runs_it_again_and_never_gives_the_old_value()
    {
        var count = new StateSource<int>(5);
        var calls = 0;
        var inverse = OahuState.Derive(count, value =>
        {
            calls++;
            return 10 / value;
        });
        var plusOne = OahuState.Derive(inverse, value => value + 1);
        Assert.Equal(3, plusOne.Current);

        count.Set(0);
        Assert.Throws<DivideByZeroException>(() => plusOne.Current);
        Assert.Throws<DivideByZeroException>(() => plusOne.Current);
        Assert.Throws<DivideByZeroException>(() => inverse.Current);
        Assert.Equal(4, calls);

        count.Set(5);
        Assert.Equal(3, plusOne.Current);
        Assert.Equal(2, inverse.Current);
        Assert.Equal(5, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_input_that_throws_as_it_is_brought_up_to_date_does_not_leave_the_old_value_in_place(bool throwsFirst)
    {
        var number = new StateSource<int>(1);
        var divisor = new StateSource<int>(1);
        var inverse = OahuState.Derive(divisor, value => 10 / value);
        var positive = OahuState.Derive(inverse, value => value > 0);

        // The input that changes is checked before the one that throws, or after it.
        var result = throwsFirst
            ? OahuState.Derive(positive, number, (ok, x) => ok ? x : -x)
            : OahuState.Derive(number, positive, (x, ok) => ok ? x : -x);
        Assert.Equal(1, result.Current);

        number.Set(2);
        divisor.Set(0);
        Assert.Throws<DivideByZeroException>(() => result.Current);

        // The input that threw, two states up, computes again, and the state between gets the value it had before:
        // its version does not move, so only the changed source can tell the result to compute again.
        divisor.Set(1);
        Assert.Equal(2, result.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void After_a_function_or_an_input_throws_the_next_value_is_not_compared_with_the_one_kept_before(bool inputThrows)
    {
        var count = new StateSource<int>(1);
        Touchy Make(int value) =>
            value == 2 ? throw new InvalidOperationException("The function threw.") : new Touchy(value, Throws: value == 3);

        // The function that throws is this state's own, or that of the state it is computed from.
        var touchy = inputThrows
            ? OahuState.Derive(OahuState.Derive(count, value => value == 2 ? 10 / (value - 2) : value), Make)
            : OahuState.Derive(count, Make);
        Assert.Equal(1, touchy.Current.Number);

        count.Set(2);
        Assert.ThrowsAny<Exception>(() => touchy.Current);

        // The value for 3 cannot be compared with anything. Nothing was kept, so it is not compared, and is given.
        count.Set(3);
        Assert.Equal(3, touchy.Current.Number);
    }

    [Fact]
    public void A_function_that_throws_at_the_bottom_of_a_deep_graph_throws_to_the_reader_on_a_small_stack()
    {
        // The exception passes through every level. A stack overflow here would end the test run.
        Exception? thrown = null;
        var thread = new Thread(
            () =>
            {
                var count = new StateSource<int>(1);
                IOahuState<int> last = OahuState.Derive(count, value => 10 / (value - 2));
                for (var level = 1; level < StateWatch.MaxDepth; level++)
                    last = OahuState.Derive(last, static value => value + 1);
                GC.KeepAlive(last.Current);

                count.Set(2);
                thrown = Record.Exception(() => last.Current);
            },
            512 * 1024);
        thread.Start();
        thread.Join();

        Assert.IsType<DivideByZeroException>(thrown);
    }

    [Fact]
    public void A_value_whose_Equals_throws_on_a_read_throws_to_the_reader_and_keeps_nothing()
    {
        var count = new StateSource<int>(1);
        var calls = 0;
        var touchy = OahuState.Derive(count, value =>
        {
            calls++;
            return new Touchy(value, Throws: value == 2);
        });
        Assert.Equal(1, touchy.Current.Number);

        // The new value is compared with the one before, and its Equals throws.
        count.Set(2);
        Assert.Throws<InvalidOperationException>(() => touchy.Current);
        Assert.Equal(2, calls);

        // Nothing was kept, so there is nothing to compare with now.
        Assert.Equal(2, touchy.Current.Number);
        Assert.Equal(2, touchy.Current.Number);
        Assert.Equal(3, calls);
    }

    [Fact]
    public void A_set_made_on_a_thread_with_no_loop_before_the_source_is_bound_is_seen_by_the_next_read()
    {
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        Assert.Equal(2, doubled.Current);

        OtherThread.Run(() => count.Set(4));

        Assert.Equal(8, doubled.Current);
    }

    // Best-effort stress coverage. StateSourcePublicationTests checks how StateSource publishes and reads its version.
    [Fact]
    public void A_first_read_racing_an_unbound_set_does_not_keep_a_stale_value_after_the_set()
    {
        const int Iterations = 3_000;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var race = new Barrier(2);
        StateSource<int>? count = null;
        Exception? setterFailure = null;
        var setter = new Thread(() =>
        {
            try
            {
                for (var i = 0; i < Iterations; i++)
                {
                    race.SignalAndWait(stop.Token);
                    try
                    {
                        count!.Set(4);
                    }
                    catch (Exception exception)
                    {
                        setterFailure = exception;
                    }

                    race.SignalAndWait(stop.Token);
                    if (setterFailure is not null)
                        return;
                }
            }
            catch (OperationCanceledException)
            {
                // Cancellation lets the setter exit if the reader fails before it reaches the barrier.
            }
        })
        {
            IsBackground = true,
        };
        setter.Start();

        try
        {
            for (var i = 0; i < Iterations; i++)
            {
                count = new StateSource<int>(1);
                var doubled = OahuState.Derive(count, value => value * 2);

                race.SignalAndWait(stop.Token);
                _ = doubled.Current;
                race.SignalAndWait(stop.Token);

                if (setterFailure is not null)
                    ExceptionDispatchInfo.Throw(setterFailure);

                Assert.Equal(8, doubled.Current);
            }
        }
        finally
        {
            stop.Cancel();
            setter.Join();
        }
    }

    [Fact]
    public void Over_a_state_that_is_not_Oahus_own_nothing_is_kept_between_reads_at_any_height()
    {
        var input = new HandWrittenState<int>(1);
        var source = new StateSource<int>(10);
        var keptCalls = 0;
        var kept = OahuState.Derive(source, value =>
        {
            keptCalls++;
            return value;
        });
        var freshCalls = 0;
        var fresh = OahuState.Derive(input, kept, (x, y) =>
        {
            freshCalls++;
            return x + y;
        });
        var above = OahuState.Derive(fresh, value => value * 2);

        Assert.Equal(22, above.Current);

        // The input changes without telling anyone, as only a state that is not Oahu's own can.
        input.Value = 2;
        Assert.Equal(24, above.Current);
        Assert.Equal(12, fresh.Current);

        Assert.Equal(3, freshCalls);
        Assert.Equal(1, keptCalls);
    }

    [Fact]
    public void A_delivery_and_a_read_after_it_compute_the_value_once_between_them()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var calls = 0;
        var doubled = OahuState.Derive(count, value =>
        {
            calls++;
            return value * 2;
        });
        var seen = new List<int>();
        using var subscription = doubled.Subscribe(new RecordingObserver<int>(then: _ => seen.Add(doubled.Current)));
        calls = 0;

        count.Set(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([2, 4], seen);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Custom_input_delivers_through_live_paths_only()
    {
        var original = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var doubled = OahuState.Derive(input, value => value * 2);
        var intermediate = new RecordingObserver<int>();
        using var first = doubled.Subscribe(intermediate);
        original.Dispose();

        using var replacement = new LoopHarness();
        var live = new StateSource<int>(0);
        var tripled = OahuState.Derive(doubled, live, (value, offset) => value * 3 + offset);
        var direct = OahuState.Derive(input, value => value * 10);
        var downstream = new RecordingObserver<int>();
        var sibling = new RecordingObserver<int>();
        using var second = tripled.Subscribe(downstream);
        using var third = direct.Subscribe(sibling);

        replacement.Loop.Enqueue(new LoggingEntry("input", [], () => input.SetAndDeliver(2)));
        replacement.Dispatcher.RunPosted();

        Assert.Equal(12, tripled.Current);
        Assert.Equal([2], intermediate.Values);
        Assert.Equal([10, 20], sibling.Values);
        Assert.Equal([6], downstream.Values);

        live.Set(1);
        replacement.Dispatcher.RunPosted();
        Assert.Equal([6, 13], downstream.Values);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_ended_loop_does_not_notify_watchers_while_still_registered(bool faulted)
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var derived = OahuState.Derive(input, value => value * 2);
        var watcher = new ChangeRecorder();
        Assert.Null(((IOahuWatchedState)derived).TryWatch(watcher, out var subscription));
        using var watching = subscription;

        host.Loop.Enqueue(new LoggingEntry("live input", [], () => input.SetAndDeliver(2)));
        host.Dispatcher.RunPosted();
        Assert.Equal(1, watcher.Changes);

        if (faulted)
        {
            host.Loop.RaiseFault(new InvalidOperationException("The loop faulted."));
        }
        else
        {
            host.Dispatcher.Mode = PostMode.Refuses;
            host.Loop.Enqueue(new LoggingEntry("refused", []));
        }

        Assert.Equal(faulted, host.Loop.IsFaulted);
        Assert.Equal(!faulted, host.Loop.IsStopped);
        Assert.Same(host.Loop, OahuLoop.ForCurrentThread);

        var postsBeforeDelivery = host.Dispatcher.PostedCount;
        var faultsBeforeDelivery = host.Sink.Faults.Count;
        Assert.Equal(faulted ? 1 : 0, faultsBeforeDelivery);

        input.SetAndDeliver(3);
        Assert.Equal(6, derived.Current);

        OtherThread.Run(() => input.SetAndDeliver(4));

        Assert.Equal(8, derived.Current);
        Assert.Equal(1, watcher.Changes);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(postsBeforeDelivery, host.Dispatcher.PostedCount);
        Assert.Equal(faultsBeforeDelivery, host.Sink.Faults.Count);
    }

    private sealed class ChangeRecorder : IOahuStateWatcher
    {
        public int Depth => 2;

        public int Changes { get; private set; }

        public void Collect(List<IOahuStateWatcher> changed, long change) => Changes++;

        public void QueueDelivery()
        {
        }

        public void InputDelivered()
        {
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_graph_at_the_depth_limit_works_on_a_small_stack(bool fold)
    {
        // 512 KB, the smallest stack a platform gives a thread by default. A stack overflow here ends the test run.
        OnSmallStack(() =>
        {
            using var host = new LoopHarness();
            var source = new StateSource<int>(1);
            var last = Deep(source, StateWatch.MaxDepth, fold);
            var expected = fold ? StateWatch.MaxDepth : StateWatch.MaxDepth + 1;
            Assert.Equal(expected, last.Current);

            var observer = new RecordingObserver<int>();
            var subscription = last.Subscribe(observer);
            source.Set(2);
            host.Dispatcher.RunPosted();
            subscription.Dispose();

            Assert.Equal([expected, fold ? expected * 2 : expected + 1], observer.Values);
            Assert.Equal(0, source.WatcherCount);
            Assert.Empty(host.Sink.Faults);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_derived_state_deeper_than_the_limit_is_refused_where_it_is_made(bool fold)
    {
        var source = new StateSource<int>(1);
        var deepest = Deep(source, StateWatch.MaxDepth, fold);

        var thrown = Assert.Throws<InvalidOperationException>(() => OahuState.Derive(deepest, value => value));
        Assert.Contains("at most 256 derived states deep", thrown.Message, StringComparison.Ordinal);

        // One input at the limit is enough, whichever of the inputs it is.
        var a = source;
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(deepest, a, (x, y) => x));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(a, deepest, (x, y) => x));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(deepest, a, a, (x, y, z) => x));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(a, deepest, a, (x, y, z) => x));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(a, a, deepest, (x, y, z) => x));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(deepest, a, a, a, (x, y, z, w) => x));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(a, deepest, a, a, (x, y, z, w) => x));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(a, a, deepest, a, (x, y, z, w) => x));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(a, a, a, deepest, (x, y, z, w) => x));

        // A refusal changes nothing: the states made before still work, and one more at the limit can be made.
        var below = Deep(source, StateWatch.MaxDepth - 1, fold);
        var beside = OahuState.Derive(below, source, (x, y) => x);
        Assert.Equal(below.Current, beside.Current);
        Assert.Equal(fold ? StateWatch.MaxDepth : StateWatch.MaxDepth + 1, deepest.Current);
    }

    [Fact]
    public void An_input_that_is_not_Oahus_own_counts_as_a_source_for_the_depth()
    {
        var input = new HandWrittenState<int>(1);
        var last = Deep(input, StateWatch.MaxDepth, fold: false);

        Assert.Equal(StateWatch.MaxDepth + 1, last.Current);
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(last, value => value));
    }

    // A chain, or a left-deep fold that adds one leaf at each level, with the last state at the given depth.
    private static IOahuState<int> Deep(IOahuState<int> source, int depth, bool fold)
    {
        var last = fold
            ? OahuState.Derive(source, static value => value)
            : OahuState.Derive(source, static value => value + 1);
        for (var level = 1; level < depth; level++)
        {
            last = fold
                ? OahuState.Derive(last, source, static (sum, value) => sum + value)
                : OahuState.Derive(last, static value => value + 1);
        }

        return last;
    }

    private static void OnSmallStack(Action action) => OnThread(512, action);

    [Theory]
    [InlineData(false, 512)]
    [InlineData(false, 1024)]
    [InlineData(true, 512)]
    [InlineData(true, 1024)]
    public void A_graph_too_deep_for_its_values_throws_where_it_would_overflow_the_stack(bool handWritten, int stackKb)
    {
        // 256 levels that each hold a 4 KiB value, the largest allowed, need more than either stack, however a platform
        // lays out its frames. A stack overflow here would end the test run, so reaching the assertions is the first
        // thing checked.
        OnThread(stackKb, () =>
        {
            using var host = new LoopHarness();
            var source = new StateSource<Huge>(default);
            var written = new HandWrittenState<Huge>(default);
            IOahuState<Huge> last = handWritten ? written : source;
            for (var level = 0; level < 256; level++)
                last = OahuState.Derive(last, static value => value);

            Assert.Throws<InsufficientExecutionStackException>(() => last.Current);

            // It keeps nothing from the read that failed, and fails the same way again.
            source.Set(Huge.Of(1));
            written.Value = Huge.Of(1);
            var thrown = Assert.Throws<InsufficientExecutionStackException>(() => last.Current);
            Assert.Contains("ran out of stack", thrown.Message, StringComparison.Ordinal);

            // A subscribe computes the value to replay, fails the same way, and leaves nothing subscribed or watched.
            Assert.Throws<InsufficientExecutionStackException>(() => last.Subscribe(new RecordingObserver<Huge>()));
            Assert.Equal(0, source.WatcherCount);
            Assert.Equal(0, written.Observers);
            Assert.Empty(host.Sink.Faults);
        });
    }

    [Fact]
    public void A_struct_value_larger_than_4_KiB_is_refused_where_the_state_is_made_at_any_type_position()
    {
        var big = new StateSource<TooLarge>(default);
        var small = new StateSource<int>(0);
        var largest = new StateSource<Huge>(default);

        // As the value of an input, in every position.
        var thrown = Assert.Throws<InvalidOperationException>(() => OahuState.Derive(big, _ => 0));
        Assert.Contains("at most 4,096 bytes", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("4,104", thrown.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(big, small, (_, _) => 0));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(small, big, (_, _) => 0));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(big, small, small, (_, _, _) => 0));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(small, big, small, (_, _, _) => 0));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(small, small, big, (_, _, _) => 0));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(big, small, small, small, (_, _, _, _) => 0));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(small, big, small, small, (_, _, _, _) => 0));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(small, small, big, small, (_, _, _, _) => 0));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(small, small, small, big, (_, _, _, _) => 0));

        // As the value of the derived state, for every number of inputs.
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(small, _ => default(TooLarge)));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(small, small, (_, _) => default(TooLarge)));
        Assert.Throws<InvalidOperationException>(
            () => OahuState.Derive(small, small, small, (_, _, _) => default(TooLarge)));
        Assert.Throws<InvalidOperationException>(
            () => OahuState.Derive(small, small, small, small, (_, _, _, _) => default(TooLarge)));

        // A nullable one is larger still, and a reference to one is not a struct at all.
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(small, _ => (Huge?)null));
        Assert.Equal(0, OahuState.Derive(new StateSource<object>(default(TooLarge)), _ => 0).Current);

        // A struct of exactly 4 KiB is allowed, as an input's value and as the state's own.
        Assert.Equal(0.0, OahuState.Derive(largest, value => value).Current[0]);
    }

    [Theory]
    [InlineData(false, 512)]
    [InlineData(false, 1024)]
    [InlineData(true, 512)]
    [InlineData(true, 1024)]
    public void A_deep_graph_with_four_inputs_of_the_largest_values_throws_and_does_not_overflow(
        bool handWritten, int stackKb)
    {
        // The most a level can carry: four inputs and a result that are all structs of the largest size, with the
        // deep input read last, so that the other three are on the stack as the read goes a level deeper.
        OnThread(stackKb, () =>
        {
            IOahuState<Huge> Leaf() =>
                handWritten ? new HandWrittenState<Huge>(default) : new StateSource<Huge>(default);

            var last = Leaf();
            for (var level = 0; level < StateWatch.MaxDepth; level++)
                last = OahuState.Derive(Leaf(), Leaf(), Leaf(), last, static (a, b, c, deep) => deep);

            Assert.Throws<InsufficientExecutionStackException>(() => last.Current);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_shallow_graph_with_four_inputs_of_the_largest_values_works_with_little_stack_left(bool handWritten)
    {
        // Read from 128 KiB above the depth where the runtime stops calling the stack safe. One level of the largest
        // values must fit there, so the read works and does not throw.
        const int MarginBytes = 128 * 1024;
        OnThread(1024, () =>
        {
            IOahuState<Huge> Leaf() =>
                handWritten ? new HandWrittenState<Huge>(Huge.Of(1)) : new StateSource<Huge>(Huge.Of(1));

            var last = OahuState.Derive(Leaf(), Leaf(), Leaf(), Leaf(), static (a, b, c, d) => d);

            // Descend to where the check fails, and measure there how much stack the frames of this recursion took.
            // A frame's size differs between a Debug and a Release build. From it, how many frames make up the margin.
            var outcome = "nothing";
            long used = 0;
            Span<byte> none = stackalloc byte[1];
            var deepest = Descend(0, readAt: -1, ref none[0]);
            var frames = (int)Math.Ceiling(MarginBytes / ((double)used / deepest));
            Assert.InRange(frames, 1, deepest - 1);

            // At that depth a read is refused, so the limit is where the descent found it.
            Descend(0, readAt: deepest, ref none[0]);
            Assert.Equal(nameof(InsufficientExecutionStackException), outcome);

            // And above it by the margin, measured in bytes of stack and not taken from the thread's size.
            outcome = "nothing";
            Descend(0, readAt: deepest - frames, ref none[0]);
            Assert.Equal("read", outcome);

            // Returns the depth at which the runtime's check first fails, or the depth it read at. Where the check
            // fails, sets how many bytes of stack lie between the first frame and that one.
            int Descend(int depth, int readAt, ref byte first)
            {
                Span<byte> padding = stackalloc byte[1024];
                padding[depth % padding.Length] = 1;
                if (depth == readAt)
                {
                    try
                    {
                        outcome = last.Current[0] == 1.0 ? "read" : "wrong";
                    }
                    catch (InsufficientExecutionStackException)
                    {
                        outcome = nameof(InsufficientExecutionStackException);
                    }

                    return depth;
                }

                ref var top = ref depth == 0 ? ref padding[0] : ref first;
                if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                {
                    used = Math.Abs(System.Runtime.CompilerServices.Unsafe.ByteOffset(ref top, ref padding[0]));
                    return depth;
                }

                var deepestBelow = Descend(depth + 1, readAt, ref top);
                GC.KeepAlive(padding[0]);
                return deepestBelow;
            }
        });
    }

    [Fact]
    public void A_read_that_runs_out_of_stack_keeps_nothing_to_compare_the_next_value_with()
    {
        OnThread(1024, () =>
        {
            // The value for 3 cannot be compared with any other.
            var count = new StateSource<int>(1);
            var touchy = OahuState.Derive(count, static value => new Touchy(value, Throws: value == 3));
            Assert.Equal(1, touchy.Current.Number);

            // Read where the runtime no longer calls the stack safe: the read throws before the function runs.
            count.Set(3);
            Exception? thrown = null;
            ReadWhereStackRunsLow(0);
            Assert.IsType<InsufficientExecutionStackException>(thrown);

            // Back where there is stack. Nothing was kept, so the value is not compared with the one for 1.
            Assert.Equal(3, touchy.Current.Number);

            void ReadWhereStackRunsLow(int depth)
            {
                Span<byte> padding = stackalloc byte[1024];
                padding[depth % padding.Length] = 1;
                if (System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                {
                    ReadWhereStackRunsLow(depth + 1);
                    GC.KeepAlive(padding[0]);
                    return;
                }

                thrown = Record.Exception(() => touchy.Current);
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_shallow_graph_of_large_values_works_on_a_small_stack(bool handWritten)
    {
        OnThread(512, () =>
        {
            using var host = new LoopHarness();
            var source = new StateSource<Large>(Large.Of(1));
            var written = new HandWrittenState<Large>(Large.Of(1));
            IOahuState<Large> last = handWritten ? written : source;
            for (var level = 0; level < 16; level++)
                last = OahuState.Derive(last, static value => value);
            var observer = new RecordingObserver<Large>();

            using var subscription = last.Subscribe(observer);
            source.Set(Large.Of(2));
            written.SetAndDeliver(Large.Of(2));
            host.Dispatcher.RunPosted();

            Assert.Equal([1.0, 2.0], observer.Values.Select(static value => value[0]));
            Assert.Empty(host.Sink.Faults);
        });
    }

    [Fact]
    public void Subscribing_changing_and_releasing_with_little_stack_left_throw_or_work_and_never_overflow()
    {
        // A chain of small values, used from deeper and deeper in the stack until almost none is left. A subscribe
        // works or throws the stack exception, a delivery arrives or is a fault, and the process is still here.
        OnThread(512, () =>
        {
            using var host = new LoopHarness();
            var source = new StateSource<int>(1);
            IOahuState<int> last = source;
            for (var level = 0; level < 256; level++)
                last = OahuState.Derive(last, static value => value + 1);

            var outcomes = new HashSet<string>();
            UseFromDeeper(0);
            Assert.Contains("worked", outcomes);
            Assert.True(
                outcomes.Contains(nameof(InsufficientExecutionStackException)) || outcomes.Contains("fault"),
                "The stack never ran low.");

            static void AssertOutOfStack(IReadOnlyList<Exception> faults) =>
                Assert.All(faults, static fault => Assert.IsType<InsufficientExecutionStackException>(fault));

            void UseFromDeeper(int depth)
            {
                // Padding makes each level of this recursion take a known amount of stack.
                Span<byte> padding = stackalloc byte[2048];
                padding[depth % padding.Length] = 1;
                var value = source.Current + 1;
                try
                {
                    var observer = new RecordingObserver<int>();
                    var subscription = last.Subscribe(observer);
                    try
                    {
                        // The change is delivered here, from this depth, before the subscription is released.
                        source.Set(value);
                        host.Dispatcher.RunPosted();
                    }
                    finally
                    {
                        subscription.Dispose();
                    }

                    // The delivery arrived, or it ran out of stack, which is a fault and ends the loop.
                    if (host.Sink.Faults.Count > 0)
                    {
                        AssertOutOfStack(host.Sink.Faults);
                        outcomes.Add("fault");
                        return;
                    }

                    Assert.Equal(value + 256, observer.Values[^1]);
                    outcomes.Add("worked");
                }
                catch (InsufficientExecutionStackException)
                {
                    outcomes.Add(nameof(InsufficientExecutionStackException));
                    return;
                }
                catch (OahuFaultException) when (host.Sink.Faults.Count > 0)
                {
                    // The loop's end of the app, after a delivery that ran out of stack.
                    AssertOutOfStack(host.Sink.Faults);
                    outcomes.Add("fault");
                    return;
                }

                if (depth < 400)
                    UseFromDeeper(depth + 1);
                GC.KeepAlive(padding[0]);
            }
        });
    }

    [Theory]
    [InlineData(512)]
    [InlineData(1024)]
    public void An_input_that_refuses_at_the_bottom_of_a_deep_graph_throws_to_the_subscriber(int stackKb)
    {
        // The refusal passes back through every level, each of which releases what it had watched. A stack overflow
        // here would end the test run.
        OnThread(stackKb, () =>
        {
            using var host = new LoopHarness();
            var source = new StateSource<int>(1);
            var refusing = new HandWrittenState<int>(1);
            refusing.Subscribing = () => throw new InvalidOperationException("The input refused.");
            IOahuState<int> last = OahuState.Derive(source, refusing, static (x, y) => x + y);
            for (var level = 1; level < StateWatch.MaxDepth; level++)
                last = OahuState.Derive(source, last, static (x, y) => x + y);

            var thrown = Assert.Throws<InvalidOperationException>(() => last.Subscribe(new RecordingObserver<int>()));

            Assert.Equal("The input refused.", thrown.Message);
            Assert.Equal(0, source.WatcherCount);
            Assert.Equal(0, refusing.Observers);
            Assert.Empty(host.Sink.Faults);
        });
    }

    [Fact]
    public void Watching_a_graph_too_deep_for_the_stack_throws_and_leaves_nothing_watched()
    {
        // 2,000 derived states of small values, more than the depth limit allows without states that are not Oahu's
        // own in between. Watching them takes more than this stack, and computing is not reached.
        OnThread(512, () =>
        {
            using var host = new LoopHarness();
            var source = new StateSource<int>(1);
            var last = DeepThroughOtherStates(source, levels: 2000);

            var thrown = Assert.Throws<InsufficientExecutionStackException>(
                () => last.Subscribe(new RecordingObserver<int>()));

            // The refusal was handed back as a value from where the stack ran out, and still says where that was.
            Assert.Contains("WatchInputs", thrown.StackTrace, StringComparison.Ordinal);
            Assert.Equal(0, source.WatcherCount);
            Assert.Empty(host.Sink.Faults);
        });
    }

    [Theory]
    [InlineData(2000, 200)]
    [InlineData(600, 1)]
    public void Releasing_a_deep_graph_with_little_stack_left_releases_all_of_it(int levels, int otherStateEvery)
    {
        // With a state that is not Oahu's own after every 200 derived states, and after every one: 600 of them in a
        // row, each handing on the subscription it was given.
        OnThread(4096, () =>
        {
            using var host = new LoopHarness();
            var source = new StateSource<int>(1);
            var last = DeepThroughOtherStates(source, levels, otherStateEvery);
            var subscription = last.Subscribe(new RecordingObserver<int>());
            Assert.Equal(1, source.WatcherCount);

            // Disposed from as deep in the stack as the runtime calls safe, where 2,000 levels of calls would not fit.
            Exception? thrown = null;
            DisposeWhereStackRunsLow(0);

            Assert.Null(thrown);
            Assert.Equal(0, source.WatcherCount);
            Assert.Empty(host.Sink.Faults);

            // Nothing was left half released: the graph can be subscribed to and released again.
            last.Subscribe(new RecordingObserver<int>()).Dispose();
            Assert.Equal(0, source.WatcherCount);

            void DisposeWhereStackRunsLow(int depth)
            {
                Span<byte> padding = stackalloc byte[1024];
                padding[depth % padding.Length] = 1;
                if (System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                {
                    DisposeWhereStackRunsLow(depth + 1);
                    GC.KeepAlive(padding[0]);
                    return;
                }

                try
                {
                    subscription.Dispose();
                }
                catch (Exception exception)
                {
                    thrown = exception;
                }
            }
        });
    }

    [Fact]
    public void An_inputs_own_dispose_can_subscribe_to_an_input_released_before_it()
    {
        // The left input is a derived state, released first. The right one is not Oahu's own, and its dispose
        // subscribes to the left one, which by then must be released and not still in the middle of it.
        using var host = new LoopHarness();
        var source = new StateSource<int>(1);
        var left = OahuState.Derive(source, static value => value * 2);
        var right = new HandWrittenState<int>(10);
        var sum = OahuState.Derive(left, right, static (x, y) => x + y);
        var subscription = sum.Subscribe(new RecordingObserver<int>());

        var late = new RecordingObserver<int>();
        IDisposable? lateSubscription = null;
        right.Disposing = () => lateSubscription = left.Subscribe(late);
        subscription.Dispose();

        Assert.Empty(host.Sink.Faults);
        Assert.Equal([2], late.Values);
        Assert.Equal(1, source.WatcherCount);
        Assert.Equal(0, right.Observers);

        lateSubscription!.Dispose();
        Assert.Equal(0, source.WatcherCount);
    }

    [Fact]
    public void An_inputs_own_dispose_finds_a_state_it_released_ready_to_use_again()
    {
        // An input that is not Oahu's own holds a subscription to a derived state. Its dispose releases that
        // subscription and at once subscribes to the same state again.
        using var host = new LoopHarness();
        var source = new StateSource<int>(1);
        var inner = OahuState.Derive(OahuState.Derive(source, static value => value + 1), static value => value * 2);
        var holder = new HandWrittenState<int>(0);
        var held = inner.Subscribe(new RecordingObserver<int>());
        var outer = OahuState.Derive(holder, static value => value);
        var subscription = outer.Subscribe(new RecordingObserver<int>());

        var again = new RecordingObserver<int>();
        IDisposable? againSubscription = null;
        holder.Disposing = () =>
        {
            held.Dispose();
            Assert.Equal(0, source.WatcherCount);
            againSubscription = inner.Subscribe(again);
        };
        subscription.Dispose();

        Assert.Empty(host.Sink.Faults);
        Assert.Equal([4], again.Values);
        Assert.Equal(1, source.WatcherCount);

        againSubscription!.Dispose();
        Assert.Equal(0, source.WatcherCount);
    }

    [Fact]
    public void A_loop_ended_during_a_release_releases_its_other_watches_when_the_dispose_is_over()
    {
        // The first input ends the loop from another thread during disposal. Releasing the second still detaches
        // its own watch. The loop's other watches are not released in the middle of that, but when the dispose is
        // over.
        using var host = new LoopHarness();
        var source = new StateSource<int>(1);
        var inner = OahuState.Derive(source, static value => value + 1);
        var ending = new HandWrittenState<int>(0);
        var outer = OahuState.Derive(ending, inner, static (x, y) => x + y);
        var other = new HandWrittenState<int>(0);
        var elsewhere = OahuState.Derive(other, static value => value);
        using var subscription = outer.Subscribe(new RecordingObserver<int>());
        using var kept = elsewhere.Subscribe(new RecordingObserver<int>());

        ending.Disposing = () => OtherThread.Run(host.Dispose);
        subscription.Dispose();

        Assert.Equal(0, source.WatcherCount);
        Assert.Equal(0, other.Observers);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_watch_refused_for_want_of_stack_releases_what_was_watched_before_it()
    {
        // The second input is too deep to watch on this stack, after the first one, also deep, was watched.
        OnThread(512, () =>
        {
            using var host = new LoopHarness();
            var first = new StateSource<int>(1);
            var second = new StateSource<int>(1);
            var shallow = DeepThroughOtherStates(first, levels: 400);
            var deep = DeepThroughOtherStates(second, levels: 2000);
            var sum = OahuState.Derive(shallow, deep, static (x, y) => x + y);

            Assert.Throws<InsufficientExecutionStackException>(() => sum.Subscribe(new RecordingObserver<int>()));

            Assert.Equal(0, first.WatcherCount);
            Assert.Equal(0, second.WatcherCount);
            Assert.Empty(host.Sink.Faults);
        });
    }

    // A chain of derived states with a state that is not Oahu's own after every 200, or every so many, which starts
    // the depth count again, so that the chain can be deeper than the limit.
    private static IOahuState<int> DeepThroughOtherStates(IOahuState<int> source, int levels, int every = 200)
    {
        var last = source;
        for (var level = 1; level <= levels; level++)
        {
            last = OahuState.Derive(last, static value => value + 1);
            if (level % every == 0)
                last = new PassThrough<int>(last);
        }

        return last;
    }

    /// <summary>A state that is not Oahu's own and hands everything on to another state.</summary>
    private sealed class PassThrough<T>(IOahuState<T> inner) : IOahuState<T>
    {
        public T Current => inner.Current;

        public IDisposable Subscribe(IObserver<T> observer) => inner.Subscribe(observer);
    }

    private static void OnThread(int stackKb, Action action)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? thrown = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    action();
                }
                catch (Exception exception)
                {
                    thrown = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception);
                }
            },
            stackKb * 1024);
        thread.Start();
        thread.Join();
        thrown?.Throw();
    }

    /// <summary>A struct one field larger than a derived state may carry: 513 doubles held inline.</summary>
    private struct TooLarge
    {
        private Doubles _doubles;

        public double First
        {
            readonly get => _doubles[0];
            set => _doubles[0] = value;
        }

        [System.Runtime.CompilerServices.InlineArray(513)]
        private struct Doubles
        {
            private double _first;
        }
    }

    /// <summary>A struct of 4 KiB, the largest a derived state may carry: 512 doubles held inline.</summary>
    private struct Huge : IEquatable<Huge>
    {
        private Doubles _doubles;

        public readonly double this[int index] => _doubles[index];

        public static Huge Of(double first)
        {
            var huge = default(Huge);
            huge._doubles[0] = first;
            return huge;
        }

        public readonly bool Equals(Huge other) => _doubles[0].Equals(other._doubles[0]);

        public override readonly bool Equals(object? obj) => obj is Huge other && Equals(other);

        public override readonly int GetHashCode() => _doubles[0].GetHashCode();

        [System.Runtime.CompilerServices.InlineArray(512)]
        private struct Doubles
        {
            private double _first;
        }
    }

    /// <summary>A struct of 1 KiB: 128 doubles held inline.</summary>
    private struct Large : IEquatable<Large>
    {
        private Doubles _doubles;

        public double this[int index] => _doubles[index];

        public static Large Of(double first)
        {
            var large = default(Large);
            large._doubles[0] = first;
            return large;
        }

        public readonly bool Equals(Large other) =>
            ((ReadOnlySpan<double>)_doubles).SequenceEqual(other._doubles);

        public override readonly bool Equals(object? obj) => obj is Large other && Equals(other);

        public override readonly int GetHashCode() => _doubles[0].GetHashCode();

        [System.Runtime.CompilerServices.InlineArray(128)]
        private struct Doubles
        {
            private double _first;
        }
    }

    [Fact]
    public void Reads_on_another_thread_never_change_what_the_writing_thread_reads()
    {
        var source = new StateSource<int>(0);
        var boxed = OahuState.Derive(source, value => new Boxed(value));
        var doubled = OahuState.Derive(source, value => value * 2);
        var both = OahuState.Derive(boxed, doubled, (box, twice) => (Box: box, Twice: twice));
        var above = OahuState.Derive(both, pair => pair.Box.Number + pair.Twice);

        // The other thread only reads, which is not checked and may give it stale values. It ignores what it reads.
        var stop = false;
        Exception? readerFailure = null;
        var reader = new Thread(() =>
        {
            try
            {
                while (!Volatile.Read(ref stop))
                {
                    GC.KeepAlive(above.Current);
                    GC.KeepAlive(both.Current);
                    GC.KeepAlive(boxed.Current);
                }
            }
            catch (Exception exception)
            {
                readerFailure = exception;
            }
        });
        reader.Start();
        try
        {
            // This thread sets and reads, as the loop's thread does. Each read must give the value just set.
            for (var value = 1; value <= 200_000; value++)
            {
                source.Set(value);
                var (box, twice) = both.Current;
                if (box is null || box.Number != value || twice != value * 2 || above.Current != value * 3)
                    Assert.Fail($"After a set of {value}: box {box?.Number.ToString() ?? "null"}, twice {twice}.");
            }
        }
        finally
        {
            Volatile.Write(ref stop, true);
            reader.Join();
        }

        Assert.Null(readerFailure);
    }

    [Fact]
    public void A_read_on_another_thread_that_waits_in_a_values_Equals_cannot_deadlock_with_a_read_under_that_lock()
    {
        var token = TestContext.Current.CancellationToken;
        var source = new StateSource<int>(1);
        var guarded = OahuState.Derive(source, value => new Guarded(value / 10));
        Assert.Equal(0, guarded.Current.Number);
        source.Set(2);

        using var holding = new ManualResetEventSlim();
        Guarded.Waiting.Reset();
        var read = -1;

        // One thread holds the lock the value's Equals takes, as code that guards the value would, and reads Current
        // once the other thread is waiting for that lock inside Equals.
        var holder = new Thread(() =>
        {
            lock (Guarded.Gate)
            {
                holding.Set();
                Guarded.Waiting.Wait(token);
                read = guarded.Current.Number;
            }
        })
        {
            IsBackground = true,
        };

        // The other thread reads after the change: the new value is compared with the kept one.
        var reader = new Thread(() =>
        {
            holding.Wait(token);
            GC.KeepAlive(guarded.Current);
        })
        {
            IsBackground = true,
        };
        holder.Start();
        reader.Start();

        // If the reader held the state's lock while it waited in Equals, the holder would wait for the reader and the
        // reader for the holder.
        Assert.True(holder.Join(TimeSpan.FromSeconds(30)), "The two reads deadlocked.");
        Assert.True(reader.Join(TimeSpan.FromSeconds(30)), "The reader never finished.");
        Assert.Equal(0, read);
        Assert.Equal(0, guarded.Current.Number);
    }

    [Fact]
    public void A_slow_computation_does_not_replace_a_value_stored_after_it_started()
    {
        var token = TestContext.Current.CancellationToken;
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        using var paused = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        Thread? slow = null;
        var calls = 0;

        // The value for 1 cannot be compared with any other, so that a comparison with it would show.
        var touchy = OahuState.Derive(source, value =>
        {
            Interlocked.Increment(ref calls);
            if (ReferenceEquals(Thread.CurrentThread, slow))
            {
                paused.Set();
                resume.Wait(token);
            }

            return new Touchy(value, Throws: value == 1);
        });
        var observer = new RecordingObserver<Touchy>();
        using var subscription = touchy.Subscribe(observer);

        // The slow thread starts to compute for a source of 1.
        source.Set(1);
        Touchy? slowRead = null;
        Exception? slowFailure = null;
        slow = new Thread(() => slowFailure = Record.Exception(() => slowRead = touchy.Current))
        {
            IsBackground = true,
        };
        slow.Start();
        paused.Wait(token);

        // Meanwhile the loop's thread sets the source to 2 and reads, which stores the value for 2.
        source.Set(2);
        Assert.Equal(2, touchy.Current.Number);
        var callsBefore = Volatile.Read(ref calls);

        // The slow thread's result, for 1, is discarded. It reads again and is given the kept value, for 2.
        resume.Set();
        Assert.True(slow.Join(TimeSpan.FromSeconds(30)));
        Assert.Null(slowFailure);
        Assert.Equal(2, slowRead!.Number);

        // The delivery gives the kept value: nothing is computed again, and nothing is compared with the result for 1.
        host.Dispatcher.RunPosted();
        Assert.Equal(callsBefore, Volatile.Read(ref calls));
        Assert.Empty(host.Sink.Faults);
        Assert.Equal([0, 2], observer.Values.Select(static value => value.Number));
        Assert.Equal(2, touchy.Current.Number);
    }

    [Fact]
    public void A_result_is_not_stored_if_another_was_stored_while_it_was_being_compared()
    {
        var token = TestContext.Current.CancellationToken;
        var source = new StateSource<int>(0);
        using var paused = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        Thread? slow = null;
        var calls = 0;

        // A value whose Equals pauses on the slow thread: the last moment before a result is stored.
        var slowToCompare = OahuState.Derive(source, value =>
        {
            Interlocked.Increment(ref calls);
            return new Paused(value, () =>
            {
                if (ReferenceEquals(Thread.CurrentThread, slow))
                {
                    paused.Set();
                    resume.Wait(token);
                }
            });
        });
        Assert.Equal(0, slowToCompare.Current.Number);

        // The slow thread computes for a source of 1 and stops in the comparison with the kept value.
        source.Set(1);
        Paused? slowRead = null;
        slow = new Thread(() => slowRead = slowToCompare.Current)
        {
            IsBackground = true,
        };
        slow.Start();
        paused.Wait(token);

        // Meanwhile this thread stores the value for 2.
        source.Set(2);
        Assert.Equal(2, slowToCompare.Current.Number);
        var callsBefore = Volatile.Read(ref calls);

        // The slow thread's result is not stored over it. It reads again and is given the kept value.
        resume.Set();
        Assert.True(slow.Join(TimeSpan.FromSeconds(30)));
        Assert.Equal(2, slowRead!.Number);
        Assert.Equal(2, slowToCompare.Current.Number);
        Assert.Equal(callsBefore, Volatile.Read(ref calls));
    }

    /// <summary>A value whose Equals runs what the test gives it first.</summary>
    private sealed class Paused(int number, Action comparing) : IEquatable<Paused>
    {
        public int Number { get; } = number;

        public bool Equals(Paused? other)
        {
            comparing();
            return other is not null && Number == other.Number;
        }

        public override bool Equals(object? obj) => Equals(obj as Paused);

        public override int GetHashCode() => Number;
    }

    [Fact]
    public void A_read_that_fails_does_not_drop_a_value_another_thread_has_stored_since()
    {
        var token = TestContext.Current.CancellationToken;
        var source = new StateSource<int>(1);
        using var paused = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        Thread? slow = null;
        var calls = 0;
        var doubled = OahuState.Derive(source, value =>
        {
            Interlocked.Increment(ref calls);
            if (ReferenceEquals(Thread.CurrentThread, slow))
            {
                paused.Set();
                resume.Wait(token);
                throw new InvalidOperationException("The slow read failed.");
            }

            return value * 2;
        });
        Assert.Equal(2, doubled.Current);

        // The slow thread starts to compute for a source of 2, and will fail.
        source.Set(2);
        Exception? failure = null;
        slow = new Thread(() => failure = Record.Exception(() => doubled.Current))
        {
            IsBackground = true,
        };
        slow.Start();
        paused.Wait(token);

        // Meanwhile this thread computes and stores the value.
        Assert.Equal(4, doubled.Current);
        var callsBefore = Volatile.Read(ref calls);

        resume.Set();
        Assert.True(slow.Join(TimeSpan.FromSeconds(30)));
        Assert.IsType<InvalidOperationException>(failure);

        // The stored value is still kept: reading it runs nothing.
        Assert.Equal(4, doubled.Current);
        Assert.Equal(callsBefore, Volatile.Read(ref calls));
    }

    /// <summary>A value whose Equals takes a lock, as one that guards what it compares would.</summary>
    private sealed class Guarded(int number) : IEquatable<Guarded>
    {
        public static readonly Lock Gate = new();

        public static readonly ManualResetEventSlim Waiting = new();

        public int Number { get; } = number;

        public bool Equals(Guarded? other)
        {
            Waiting.Set();
            lock (Gate)
                return other is not null && Number == other.Number;
        }

        public override bool Equals(object? obj) => Equals(obj as Guarded);

        public override int GetHashCode() => Number;
    }

    private sealed record Boxed(int Number);

    [Fact]
    public void A_release_the_end_of_the_app_interrupts_is_finished_for_every_state_when_the_dispose_is_over()
    {
        var host = new LoopHarness();
        var source = new StateSource<int>(1);
        var ending = new HandWrittenState<int>(0);
        var inner = OahuState.Derive(ending, static value => value);

        // The outer state has only inputs of Oahu's own: the inner state, released first, and a source.
        var outer = OahuState.Derive(inner, source, static (x, y) => x + y);
        var subscription = outer.Subscribe(new RecordingObserver<int>());

        // The inner state's input runs the loop's end of the app as it is disposed, the first time only.
        var ended = false;
        ending.Disposing = () =>
        {
            if (ended)
                return;

            ended = true;
            host.Loop.RaiseFault(new InvalidOperationException("Something broke."));
            host.Dispatcher.RunPosted();
        };

        // The end of the app comes out of the dispose. It interrupted the release with the outer state's watch of
        // the source not yet released, and the loop, which has ended, finished the release as the dispose ended.
        Assert.Throws<OahuFaultException>(subscription.Dispose);
        Assert.Equal(0, source.WatcherCount);
        host.Dispose();
        Assert.Equal(0, ending.Observers);
    }

    [Fact]
    public void Null_arguments_are_refused()
    {
        var state = new StateSource<int>(0);

        Assert.Throws<ArgumentNullException>("input", () => OahuState.Derive<int, int>(null!, x => x));
        Assert.Throws<ArgumentNullException>("compute", () => OahuState.Derive<int, int>(state, null!));
        Assert.Throws<ArgumentNullException>("first", () => OahuState.Derive<int, int, int>(null!, state, (x, y) => x));
        Assert.Throws<ArgumentNullException>("second", () => OahuState.Derive<int, int, int>(state, null!, (x, y) => x));
        Assert.Throws<ArgumentNullException>("compute", () => OahuState.Derive<int, int, int>(state, state, null!));
        Assert.Throws<ArgumentNullException>(
            "third", () => OahuState.Derive<int, int, int, int>(state, state, null!, (x, y, z) => x));
        Assert.Throws<ArgumentNullException>(
            "compute", () => OahuState.Derive<int, int, int, int>(state, state, state, null!));
        Assert.Throws<ArgumentNullException>(
            "fourth", () => OahuState.Derive<int, int, int, int, int>(state, state, state, null!, (x, y, z, w) => x));
        Assert.Throws<ArgumentNullException>(
            "compute", () => OahuState.Derive<int, int, int, int, int>(state, state, state, state, null!));
        Assert.Throws<ArgumentNullException>(
            "observer", () => OahuState.Derive(state, x => x).Subscribe(null!));
    }

    /// <summary>A value whose <see cref="Equals(Touchy?)"/> throws when either side says so.</summary>
    private sealed record Touchy(int Number, bool Throws)
    {
        public bool Equals(Touchy? other) =>
            Throws || other is { Throws: true }
                ? throw new InvalidOperationException("Equals threw.")
                : other is not null && Number == other.Number;

        public override int GetHashCode() => Number;
    }

    private sealed class BindingValue(Action? onBinding = null) : IEquatable<BindingValue>, IOahuKeyed
    {
        public string Key
        {
            get
            {
                onBinding?.Invoke();
                return "row";
            }
        }

        public bool Equals(BindingValue? other)
        {
            onBinding?.Invoke();
            return ReferenceEquals(this, other);
        }

        public override bool Equals(object? obj) => obj is BindingValue value && Equals(value);

        public override int GetHashCode() => 0;
    }

    private sealed class ExporterOfOneStream(IObservable<int> stream) : OahuExporter
    {
        protected override IDisposable OpenStream(int number) =>
            number == 0 ? Forward(number, stream, static (writer, value) => writer.WriteInt(value)) : throw UnknownStream(number);
    }

    private sealed class CallbackSink(Action onReceive) : IOahuSink
    {
        public void Receive(int stream, ReadOnlySpan<byte> message) => onReceive();
    }

    private sealed class ExporterWithNoStreams : OahuExporter
    {
        protected override IDisposable OpenStream(int stream) => throw UnknownStream(stream);
    }

    /// <summary>
    /// A state that is not one of Oahu's own: it replays during a subscribe, and delivers to its observers at once
    /// when the test tells it to, on whatever thread that is.
    /// </summary>
    private sealed class HandWrittenState<T>(T initial) : IOahuState<T>
    {
        private readonly List<IObserver<T>> _observers = [];

        public T Value { get; set; } = initial;

        public bool DisposeThrows { get; set; }

        /// <summary>Runs inside <see cref="Subscribe"/>, before the observer is added.</summary>
        public Action? Subscribing { get; set; }

        /// <summary>Runs inside a subscription's dispose, after the observer is removed.</summary>
        public Action? Disposing { get; set; }

        public T Current => Value;

        public int Observers => _observers.Count;

        public void DeliverLive() => Deliver(_observers, Value);

        /// <summary>How many times <see cref="DeliverWithSafeRemoval"/> has called an observer.</summary>
        public int SafeDeliveries { get; private set; }

        /// <summary>
        /// Delivers as the contract requires: an observer whose subscription was disposed during the delivery is
        /// not called.
        /// </summary>
        public void DeliverWithSafeRemoval()
        {
            var value = Value;
            foreach (var observer in _observers.ToArray())
            {
                if (!_observers.Contains(observer))
                    continue;

                SafeDeliveries++;
                observer.OnNext(value);
            }
        }

        public void SetAndDeliverWithSafeRemoval(T value)
        {
            Value = value;
            DeliverWithSafeRemoval();
        }

        public void SetAndDeliver(T value, bool snapshot = true)
        {
            Value = value;
            Deliver(snapshot ? _observers.ToArray() : _observers, value);
        }

        private static void Deliver(IEnumerable<IObserver<T>> observers, T value)
        {
            foreach (var observer in observers)
                observer.OnNext(value);
        }

        public IDisposable Subscribe(IObserver<T> observer)
        {
            Subscribing?.Invoke();
            _observers.Add(observer);
            observer.OnNext(Value);
            return new Subscription(this, observer);
        }

        private sealed class Subscription(HandWrittenState<T> state, IObserver<T> observer) : IDisposable
        {
            public void Dispose()
            {
                state._observers.Remove(observer);
                state.Disposing?.Invoke();
                if (state.DisposeThrows)
                    throw new InvalidOperationException("The subscription could not be disposed.");
            }
        }
    }
}

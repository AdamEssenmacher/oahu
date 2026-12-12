using System.Reflection;
using System.Runtime.ExceptionServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Wire;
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
        Allocations.AssertNoBackgroundCollection();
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
        Allocations.AssertNoBackgroundCollection();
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

    [Theory]
    [InlineData(true, false, "source:1, double:2, event:7")]
    [InlineData(false, false, "double:2, event:7")]
    [InlineData(false, true, "double:2, triple:3, event:7")]
    public void An_event_published_inside_TryPost_follows_every_delivery_queued_by_the_change(
        bool observeSource, bool observeTriple, string expected)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var source = new StateSource<int>(0);
        var doubled = OahuState.Derive(source, value => value * 2);
        var tripled = OahuState.Derive(source, value => value * 3);
        var events = new EventSource<int>();
        using var a = observeSource ? source.Subscribe(new RecordingObserver<int>("source", log)) : null;
        using var b = doubled.Subscribe(new RecordingObserver<int>("double", log));
        using var c = observeTriple ? tripled.Subscribe(new RecordingObserver<int>("triple", log)) : null;
        using var e = events.Subscribe(new RecordingObserver<int>("event", log));
        log.Clear();
        host.Dispatcher.AfterQueue = () =>
        {
            host.Dispatcher.AfterQueue = null;
            events.Publish(7);
        };

        source.Set(1);

        Assert.Empty(log);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal(expected, string.Join(", ", log));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_event_published_inside_TryPost_follows_every_derived_state_in_a_chain(bool handWritten)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var handWrittenInput = new HandWrittenState<int>(0);
        var source = new StateSource<int>(0);
        IOahuState<int> input = handWritten ? handWrittenInput : source;
        var doubled = OahuState.Derive(input, value => value * 2);
        var plusOne = OahuState.Derive(doubled, value => value + 1);
        var events = new EventSource<int>();
        using var a = doubled.Subscribe(new RecordingObserver<int>("double", log));
        using var b = plusOne.Subscribe(new RecordingObserver<int>("plus", log));
        using var e = events.Subscribe(new RecordingObserver<int>("event", log));
        log.Clear();
        host.Dispatcher.AfterQueue = () =>
        {
            host.Dispatcher.AfterQueue = null;
            events.Publish(7);
        };

        if (handWritten)
            handWrittenInput.SetAndDeliver(1);
        else
            source.Set(1);

        Assert.Empty(log);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal("double:2, plus:3, event:7", string.Join(", ", log));
    }

    // A set inside TryPost queues the deliveries of its own change. It must neither get ahead of the first change's
    // derived states nor lose any of them, whether or not either source has observers of its own.
    [Theory]
    [InlineData(true, "first:1, double:2, triple:3, second:10, half:5, quarter:2")]
    [InlineData(false, "double:2, triple:3, half:5, quarter:2")]
    public void A_state_set_inside_TryPost_follows_every_delivery_queued_by_the_change(
        bool observeSources, string expected)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var first = new StateSource<int>(0);
        var doubled = OahuState.Derive(first, value => value * 2);
        var tripled = OahuState.Derive(first, value => value * 3);
        var second = new StateSource<int>(0);
        var half = OahuState.Derive(second, value => value / 2);
        var quarter = OahuState.Derive(half, value => value / 2);
        using var a = observeSources ? first.Subscribe(new RecordingObserver<int>("first", log)) : null;
        using var b = doubled.Subscribe(new RecordingObserver<int>("double", log));
        using var c = tripled.Subscribe(new RecordingObserver<int>("triple", log));
        using var d = observeSources ? second.Subscribe(new RecordingObserver<int>("second", log)) : null;
        using var e = half.Subscribe(new RecordingObserver<int>("half", log));
        using var f = quarter.Subscribe(new RecordingObserver<int>("quarter", log));
        log.Clear();
        host.Dispatcher.AfterQueue = () =>
        {
            host.Dispatcher.AfterQueue = null;
            second.Set(10);
        };

        first.Set(1);

        Assert.Empty(log);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal(expected, string.Join(", ", log));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_replacement_loop_is_given_nothing_to_do_for_the_loop_before_it(bool bindBeforeReplacement)
    {
        using var host = new LoopHarness();
        var releaseThreads = new List<int>();
        var input = new HandWrittenState<int>(1)
        {
            Disposing = () => releaseThreads.Add(Environment.CurrentManagedThreadId),
        };
        var derived = OahuState.Derive(input, value => value * 2);
        var subscription = derived.Subscribe(new RecordingObserver<int>());
        Assert.Equal(1, input.Observers);

        host.Dispose();
        if (bindBeforeReplacement)
            new StateSource<int>(0).Set(1);

        using var next = new LoopHarness();

        Assert.Equal(0, next.Dispatcher.PostedCount);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(1, input.Observers);
        Assert.Empty(releaseThreads);
        Assert.Same(next.Loop, OahuLoop.ForCurrentThread);

        // The subscription is still the observer's to dispose, on the thread of the loop the state was bound to.
        subscription.Dispose();

        Assert.Equal([Environment.CurrentManagedThreadId], releaseThreads);
        Assert.Equal(0, input.Observers);
        Assert.Same(next.Loop, OahuLoop.ForCurrentThread);
        Assert.Equal(0, next.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
        Assert.Empty(next.Sink.Faults);
    }

    /// <summary>How a loop ends, and on which thread.</summary>
    public enum LoopEnding
    {
        OwnerDisposes,
        WorkerStops,
        DispatcherRefuses,
        Faults,
    }

    [Theory]
    [InlineData(LoopEnding.OwnerDisposes)]
    [InlineData(LoopEnding.WorkerStops)]
    [InlineData(LoopEnding.DispatcherRefuses)]
    [InlineData(LoopEnding.Faults)]
    public void A_loop_that_ends_releases_no_watch_and_the_last_observer_leaving_still_does(LoopEnding end)
    {
        using var host = new LoopHarness();
        var releaseThreads = new List<int>();
        var input = new HandWrittenState<int>(1)
        {
            Disposing = () => releaseThreads.Add(Environment.CurrentManagedThreadId),
        };
        var source = new StateSource<int>(1);
        var derived = OahuState.Derive(input, source, static (x, y) => x + y);
        var subscription = derived.Subscribe(new RecordingObserver<int>());

        switch (end)
        {
            case LoopEnding.OwnerDisposes:
                host.Dispose();
                break;
            case LoopEnding.WorkerStops:
                host.StopOnAWorker();
                break;
            case LoopEnding.DispatcherRefuses:
                host.Dispatcher.Mode = PostMode.Refuses;
                input.SetAndDeliver(2, snapshot: false);
                Assert.True(host.Loop.IsStopped);
                break;
            case LoopEnding.Faults:
                host.Loop.RaiseFault(new InvalidOperationException("Something broke."));
                host.Sink.TakeEnd();
                break;
        }

        // Everything the loop's thread can still do with the loop, and with a source bound to it.
        host.Loop.Drain();
        host.Dispatcher.RunPosted();
        source.Set(2);
        host.Dispose();
        host.Dispose();

        Assert.Empty(releaseThreads);
        Assert.Equal(1, input.Observers);
        Assert.Equal(1, source.WatcherCount);
        Assert.Equal(0, host.Dispatcher.PostedCount);

        subscription.Dispose();

        Assert.Equal([Environment.CurrentManagedThreadId], releaseThreads);
        Assert.Equal(0, input.Observers);
        Assert.Equal(0, source.WatcherCount);
        Assert.Equal(end == LoopEnding.Faults ? 1 : 0, host.Sink.Faults.Count);
    }

    [Fact]
    public void Disposing_the_loop_leaves_custom_inputs_watched_and_later_subscriptions_only_replay()
    {
        using var host = new LoopHarness();
        var releases = 0;
        var input = new HandWrittenState<int>(1) { Disposing = () => releases++ };
        var doubled = OahuState.Derive(input, value => value * 2);
        var result = OahuState.Derive(doubled, value => value + 1);
        using var subscription = result.Subscribe(new RecordingObserver<int>());
        Assert.Equal(1, input.Observers);

        host.Dispose();
        Assert.Equal(1, input.Observers);
        Assert.Equal(0, releases);

        input.Value = 3;
        var observer = new RecordingObserver<int>();
        var replay = doubled.Subscribe(observer);
        Assert.Equal([6], observer.Values);
        Assert.Equal(7, result.Current);
        Assert.Equal(1, input.Observers);

        // The input stays watched for as long as a state computed from it has an observer, and no longer.
        subscription.Dispose();
        Assert.Equal(0, releases);
        replay.Dispose();
        Assert.Equal(1, releases);
        Assert.Equal(0, input.Observers);
        Assert.Empty(host.Sink.Faults);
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
        Assert.Equal(1, input.Observers);
        Assert.Equal(0, host.Loop.QueuedCount);
        // The fault posts nothing, and the replay posts no delivery turn.
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Same(failure, host.Sink.TakeEnd());
        Assert.Equal(1, input.Observers);
        Assert.Same(failure, Assert.Single(host.Sink.Faults));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_refused_post_during_a_source_change_stops_the_loop_and_leaves_the_custom_watch(bool derivedDelivery)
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
        Assert.Equal(1, input.Observers);

        // Nothing the loop's thread does afterwards releases the watch: only the observer leaving does.
        host.Loop.Drain();
        Assert.Equal(1, input.Observers);
        derivedSubscription.Dispose();
        Assert.Equal(0, input.Observers);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_fault_drops_queued_derived_delivery_and_leaves_its_subscription_owned()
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

        Assert.Equal([2], observer.Values);
        Assert.Equal(0, observersDuringDelivery);
        Assert.Equal(1, input.Observers);
        Assert.Same(failure, Assert.Single(host.Sink.Faults));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_refused_attachment_that_ended_the_loop_leaves_nothing_watched_and_posts_nothing(bool partialAttach)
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
    public void A_watch_started_as_the_loop_ended_stays_until_its_observer_leaves()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1) { Subscribing = host.Dispose };
        var derived = OahuState.Derive(input, value => value * 2);
        var observer = new RecordingObserver<int>();

        var subscription = derived.Subscribe(observer);

        Assert.Equal([2], observer.Values);
        Assert.Equal(1, input.Observers);

        host.Dispose();
        Assert.Equal(1, input.Observers);

        subscription.Dispose();
        Assert.Equal(0, input.Observers);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_custom_input_delivery_off_thread_after_loop_disposal_is_ignored()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var doubled = OahuState.Derive(input, value => value * 2);
        var observer = new RecordingObserver<int>();
        using var subscription = doubled.Subscribe(observer);
        host.Dispose();
        Assert.Equal(1, input.Observers);

        OtherThread.Run(() => input.SetAndDeliver(2));

        Assert.Empty(host.Sink.Faults);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal([2], observer.Values);
        Assert.Equal(4, doubled.Current);
        Assert.Equal(1, input.Observers);

        Assert.Null(OahuLoop.ForCurrentThread);
        host.Dispose();
        Assert.Equal(1, input.Observers);
        subscription.Dispose();
        Assert.Equal(0, input.Observers);
    }

    [Fact]
    public void A_bound_source_change_inside_custom_delivery_after_a_worker_stopped_the_loop_drops_the_queued_work()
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
        host.StopOnAWorker();
        Assert.Equal(1, host.Loop.QueuedCount);

        input.SetAndDeliver(2, snapshot: false);

        Assert.Equal(2, source.Current);
        Assert.Equal([0], observer.Values);
        Assert.Equal(2, input.Observers);

        // The turn the change posted.
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal(2, input.Observers);
        Assert.Equal([0], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_custom_input_delivery_drops_queued_work_after_the_loop_is_stopped_on_another_thread()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var doubled = OahuState.Derive(input, value => value * 2);
        var observer = new RecordingObserver<int>();
        using var subscription = doubled.Subscribe(observer);

        input.SetAndDeliver(2);
        host.StopOnAWorker();
        Assert.Equal(1, host.Loop.QueuedCount);

        // The turn the change posted.
        Assert.Equal(1, host.Dispatcher.PostedCount);

        input.SetAndDeliver(3, snapshot: false);

        Assert.Equal(1, input.Observers);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
        Assert.Equal([2], observer.Values);
        Assert.Equal(6, doubled.Current);

        host.Dispatcher.RunPosted();
        Assert.Equal(1, input.Observers);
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
    public void A_derived_state_whose_release_an_exception_left_is_not_busy_and_finishes_the_release_the_next_time()
    {
        using var host = new LoopHarness();
        var first = new HandWrittenState<int>(1) { DisposeThrows = true };
        var second = new HandWrittenState<int>(2);
        var sum = OahuState.Derive(first, second, (a, b) => a + b);
        var subscription = sum.Subscribe(new RecordingObserver<int>());

        // The first input's dispose throws, which is a fault. The sink throws as it handles it, and the end of the
        // process, which does not return outside the tests, throws here: that leaves the release.
        host.Sink.Throws = true;
        host.Loop.FailFast = _ => throw new TimeoutException("Nothing expects this.");
        Assert.IsType<TimeoutException>(Record.Exception(subscription.Dispose));
        Assert.Equal(1, second.Observers);

        // The state is not left busy. The input the release had not reached is still watched, and the next release
        // reaches it.
        first.DisposeThrows = false;
        var observer = new RecordingObserver<int>();
        var again = sum.Subscribe(observer);
        Assert.Equal(1, second.Observers);
        again.Dispose();
        Assert.Equal(0, second.Observers);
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
    public void A_fault_raised_during_the_replay_is_not_thrown_to_the_subscriber_who_stays_subscribed()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var doubled = OahuState.Derive(input, value => value * 2);
        var broke = new InvalidOperationException("Something broke.");

        // The observer raises a fault and pumps a nested run loop, as a modal dialog does. Nothing is posted there.
        var observer = new RecordingObserver<int>(then: _ =>
        {
            host.Loop.RaiseFault(broke);
            host.Dispatcher.RunPosted();
        });
        using var subscription = doubled.Subscribe(observer);

        Assert.Same(broke, Assert.Single(host.Sink.Faults));
        Assert.Same(broke, host.Sink.TakeEnd());
        Assert.Equal([2], observer.Values);
        Assert.Equal(1, input.Observers);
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
    public void A_throwing_observer_stops_delivery_to_the_remaining_observers()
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
        Assert.Equal([2], observer.Values);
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
    public void A_worker_fault_during_the_derived_read_skips_the_observers_comparison()
    {
        using var host = new LoopHarness();
        var source = new HandWrittenState<int>(0);
        var fault = new InvalidOperationException("Worker fault");
        var graph = OahuState.Derive(source, value =>
        {
            if (value == 1)
                OtherThread.Run(() => host.Loop.RaiseFault(fault));
            return new Touchy(value, Throws: true);
        });
        var observer = new RecordingObserver<Touchy>();
        using var subscription = graph.Subscribe(observer);

        source.SetAndDeliver(1);
        host.Dispatcher.RunPosted();

        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.Equal(0, Assert.Single(observer.Values).Number);
    }

    [Fact]
    public void A_queued_derived_delivery_is_dropped_after_an_earlier_entry_faults()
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
        Assert.Equal([2], observer.Values);
        Assert.False(wasFaultedDuringDelivery);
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
        // Neither path posts anything: a fault ends the app by a call, and no delivery turn is posted.
        Assert.Equal(0, host.Dispatcher.PostedCount);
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
    public void An_observer_disposed_by_a_new_subscribers_comparison_leaves_the_inputs_watched_for_it()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var hook = new OnceHook();
        var hooked = OahuState.Derive(count, value => new Hooked(value, hook));
        var first = new RecordingObserver<Hooked>();
        var second = new RecordingObserver<Hooked>();
        var firstSubscription = hooked.Subscribe(first);

        // The new subscriber's value is compared with the one before, and that comparison disposes the only other
        // observer. The state is not left unused: the new subscriber is about to be added.
        count.Set(2);
        hook.Action = firstSubscription.Dispose;
        using var secondSubscription = hooked.Subscribe(second);
        host.Dispatcher.RunPosted();
        count.Set(3);
        host.Dispatcher.RunPosted();

        Assert.Null(hook.Action);
        Assert.Equal([1], Numbers(first));
        Assert.Equal([2, 3], Numbers(second));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_watcher_released_by_a_new_subscribers_comparison_leaves_the_inputs_watched_for_it()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var hook = new OnceHook();
        var hooked = OahuState.Derive(count, value => new Hooked(value, hook));
        var above = OahuState.Derive(hooked, value => value.Number * 10);
        var aboveObserver = new RecordingObserver<int>();
        var observer = new RecordingObserver<Hooked>();
        var aboveSubscription = above.Subscribe(aboveObserver);

        // The comparison releases the only state over this one, which was all that used it.
        count.Set(2);
        hook.Action = aboveSubscription.Dispose;
        using var subscription = hooked.Subscribe(observer);
        host.Dispatcher.RunPosted();
        count.Set(3);
        host.Dispatcher.RunPosted();

        Assert.Null(hook.Action);
        Assert.Equal([10], aboveObserver.Values);
        Assert.Equal([2, 3], Numbers(observer));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_observer_disposed_while_a_state_that_keeps_nothing_computes_a_new_subscribers_value_leaves_its_inputs_watched()
    {
        using var host = new LoopHarness();
        var input = new HandWrittenState<int>(1);
        var count = new StateSource<int>(1);
        var hook = new OnceHook();
        var hooked = OahuState.Derive(count, value => new Hooked(value, hook));

        // Over a state that is not Oahu's own, this state keeps nothing: the subscriber's value is a fresh
        // evaluation, and the comparison runs in the kept input below it.
        var combined = OahuState.Derive(input, hooked, (x, y) => (x * 100) + y.Number);
        var first = new RecordingObserver<int>();
        var second = new RecordingObserver<int>();
        var firstSubscription = combined.Subscribe(first);
        host.Dispatcher.RunPosted();

        count.Set(2);
        hook.Action = firstSubscription.Dispose;
        using var secondSubscription = combined.Subscribe(second);
        host.Dispatcher.RunPosted();
        count.Set(3);
        host.Dispatcher.RunPosted();
        input.SetAndDeliver(2);
        host.Dispatcher.RunPosted();

        Assert.Null(hook.Action);
        Assert.Equal([101], first.Values);
        Assert.Equal([102, 103, 203], second.Values);
        Assert.Equal(1, input.Observers);
        Assert.Equal(1, count.WatcherCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_change_made_by_a_new_subscribers_comparison_after_it_left_the_state_unused_reaches_the_subscriber()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var hook = new OnceHook();
        var hooked = OahuState.Derive(count, value => new Hooked(value, hook));
        var above = OahuState.Derive(hooked, value => value.Number * 10);
        var aboveObserver = new RecordingObserver<int>();
        var observer = new RecordingObserver<Hooked>();
        var aboveSubscription = above.Subscribe(aboveObserver);

        // This state has no observer of its own, so the change before the subscribe queued only the state over it.
        // The change made in the comparison comes after the subscriber's value was computed, and is delivered later.
        count.Set(2);
        hook.Action = () =>
        {
            aboveSubscription.Dispose();
            count.Set(3);
        };
        using var subscription = hooked.Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.Null(hook.Action);
        Assert.Equal([10], aboveObserver.Values);
        Assert.Equal([2, 3], Numbers(observer));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_subscribe_made_by_a_new_subscribers_comparison_after_it_disposed_the_other_observer_is_followed_too()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var hook = new OnceHook();
        var hooked = OahuState.Derive(count, value => new Hooked(value, hook));
        var first = new RecordingObserver<Hooked>();
        var second = new RecordingObserver<Hooked>();
        var third = new RecordingObserver<Hooked>();
        var firstSubscription = hooked.Subscribe(first);
        IDisposable? thirdSubscription = null;

        count.Set(2);
        hook.Action = () =>
        {
            firstSubscription.Dispose();
            thirdSubscription = hooked.Subscribe(third);
        };
        using var secondSubscription = hooked.Subscribe(second);
        host.Dispatcher.RunPosted();
        count.Set(3);
        host.Dispatcher.RunPosted();

        Assert.Equal([1], Numbers(first));
        Assert.Equal([2, 3], Numbers(second));
        Assert.Equal([2, 3], Numbers(third));
        Assert.Empty(host.Sink.Faults);

        // Each subscriber keeps the inputs watched until it leaves.
        thirdSubscription!.Dispose();
        Assert.Equal(1, count.WatcherCount);
        secondSubscription.Dispose();
        Assert.Equal(0, count.WatcherCount);
    }

    [Fact]
    public void A_subscribe_made_and_left_inside_a_new_subscribers_comparison_leaves_the_inputs_watched_for_it()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var hook = new OnceHook();
        var hooked = OahuState.Derive(count, value => new Hooked(value, hook));
        var first = new RecordingObserver<Hooked>();
        var second = new RecordingObserver<Hooked>();
        var third = new RecordingObserver<Hooked>();
        var firstSubscription = hooked.Subscribe(first);

        // The inner subscribe finishes, and its observer leaves, while the outer one is still computing its value:
        // the outer subscriber still counts.
        count.Set(2);
        hook.Action = () =>
        {
            firstSubscription.Dispose();
            hooked.Subscribe(third).Dispose();
        };
        using var secondSubscription = hooked.Subscribe(second);
        host.Dispatcher.RunPosted();
        count.Set(3);
        host.Dispatcher.RunPosted();

        Assert.Null(hook.Action);
        Assert.Equal([1], Numbers(first));
        Assert.Equal([2, 3], Numbers(second));
        Assert.Equal([2], Numbers(third));
        Assert.Equal(1, count.WatcherCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_new_subscribers_comparison_that_disposes_the_other_observer_and_throws_leaves_nothing_watched()
    {
        using var host = new LoopHarness();
        var count = new StateSource<int>(1);
        var hook = new OnceHook();
        var hooked = OahuState.Derive(count, value => new Hooked(value, hook));
        var first = new RecordingObserver<Hooked>();
        var second = new RecordingObserver<Hooked>();
        var firstSubscription = hooked.Subscribe(first);

        count.Set(2);
        hook.Action = () =>
        {
            firstSubscription.Dispose();
            throw new InvalidOperationException("Equals threw.");
        };
        var thrown = Assert.Throws<InvalidOperationException>(() => hooked.Subscribe(second));
        host.Dispatcher.RunPosted();

        Assert.Equal("Equals threw.", thrown.Message);
        Assert.Equal([1], Numbers(first));
        Assert.Empty(second.Values);
        Assert.Equal(0, count.WatcherCount);
        Assert.Empty(host.Sink.Faults);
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

        public IOahuLoopEntry? TakeDelivery() => null;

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

    [Fact]
    public void A_screen_checks_the_available_stack_before_descending_to_a_retained_input()
    {
        OnSmallStack(() =>
        {
            var input = new StateSource<int>(1);
            using (var first = new LoopHarness())
                input.Set(2);

            using var replacement = new LoopHarness();
            var state = (IOahuExporterSource<int>)Deep(input, depth: 8, fold: false);
            var stream = new ExporterStream(replacement.Loop, 0);
            var observer = new RecordingObserver<int>();

            Assert.Throws<InsufficientExecutionStackException>(() => SubscribeWhereStackRunsLow());
            var fault = Assert.Throws<OahuFaultException>(() => state.SubscribeToExporter(observer, stream));
            Assert.Contains("different loop", fault.Message, StringComparison.Ordinal);
            Assert.Empty(observer.Values);

            void SubscribeWhereStackRunsLow()
            {
                Span<byte> padding = stackalloc byte[1024];
                padding[0] = 1;
                if (System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                    SubscribeWhereStackRunsLow();
                else
                    state.SubscribeToExporter(observer, stream).Dispose();
                GC.KeepAlive(padding[0]);
            }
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
    public void Forwarding_adapters_preserve_depth_between_derivations()
    {
        var source = new StateSource<int>(0);
        IOahuState<int> last = source;
        for (var depth = 1; depth <= StateWatch.MaxDepth; depth++)
            last = OahuState.Derive(new Adapter<int>(last), static value => value + 1);

        var limit = new Adapter<int>(new Adapter<int>(last));
        Assert.Equal(StateWatch.MaxDepth, last.Current);
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(limit, x => x));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(source, limit, (a, b) => b));
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(source, source, limit, (a, b, c) => c));
        Assert.Throws<InvalidOperationException>(() =>
            OahuState.Derive(source, source, source, limit, (a, b, c, d) => d));
    }

    [Fact]
    public void A_forwarding_adapter_preserves_caching_and_delivery_order()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var source = new StateSource<string>("a");
        var backing = new TitleAdapterWithObjectState(source, new StateSource<object>(42));
        IOahuState<object> widened = new Adapter<string>(backing);
        var calls = 0;
        var derived = OahuState.Derive(widened, value =>
        {
            calls++;
            return value;
        });
        var events = new EventSource<int>();
        using var stateSubscription = derived.Subscribe(new RecordingObserver<object>("state", log));
        using var eventSubscription = events.Subscribe(new RecordingObserver<int>("event", log));
        Assert.Equal("a", derived.Current);
        Assert.Equal(1, calls);
        log.Clear();

        source.Set("b");
        events.Publish(1);
        host.Dispatcher.RunPosted();

        Assert.Equal(["state:b", "event:1"], log);
        Assert.Equal("b", derived.Current);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Deriving_from_a_state_with_two_interfaces_uses_the_selected_value_and_subscription()
    {
        using var host = new LoopHarness();
        var title = new StateSource<string>("draft");
        var count = new StateSource<object>(42);
        var state = new TitleAdapterWithObjectState(title, count);
        IOahuState<string> titleView = state;
        IOahuState<object> countView = state;
        var derivedTitle = OahuState.Derive(titleView, static value => value);
        var derivedCount = OahuState.Derive(countView, static value => value);

        Assert.Equal("draft", derivedTitle.Current);
        Assert.Equal(42, derivedCount.Current);
        var titles = new RecordingObserver<string>();
        var counts = new RecordingObserver<object>();
        using var titleWatch = derivedTitle.Subscribe(titles);
        using var countWatch = derivedCount.Subscribe(counts);

        title.Set("published");
        host.Dispatcher.RunPosted();
        Assert.Equal(["draft", "published"], titles.Values);
        Assert.Equal([42], counts.Values);

        count.Set(43);
        host.Dispatcher.RunPosted();
        Assert.Equal(43, derivedCount.Current);
        Assert.Equal([42, 43], counts.Values);
        Assert.Equal(["draft", "published"], titles.Values);
    }

    [Fact]
    public void A_widened_adapter_reads_and_subscribes_to_its_declared_backing_view()
    {
        using var host = new LoopHarness();
        var title = new StateSource<string>("draft");
        var count = new StateSource<object>(42);
        IOahuState<object> widened = new Adapter<string>(new TitleAndCountState(title, count));
        var derived = OahuState.Derive(widened, static value => value);
        var observer = new RecordingObserver<object>();

        Assert.Equal("draft", derived.Current);
        using var subscription = derived.Subscribe(observer);
        count.Set(43);
        host.Dispatcher.RunPosted();
        Assert.Equal(["draft"], observer.Values);

        title.Set("published");
        host.Dispatcher.RunPosted();
        Assert.Equal("published", derived.Current);
        Assert.Equal(["draft", "published"], observer.Values);
    }

    [Fact]
    public void Each_widened_adapter_of_the_same_type_supplies_its_own_backing()
    {
        IOahuState<object> first = new Adapter<string>(new StateSource<string>("first"));
        IOahuState<object> missing = new Adapter<string>(null!);
        IOahuState<object> second = new Adapter<string>(new StateSource<string>("second"));

        Assert.Equal("first", OahuState.Derive(first, static value => value).Current);
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(missing, static value => value));
        Assert.Equal("second", OahuState.Derive(second, static value => value).Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void State_proxies_can_be_created_and_used_as_derived_inputs(bool forwards)
    {
        IOahuState<object> input = forwards
            ? DispatchProxy.Create<IOahuStateAdapter<string>, TitleProxy>()
            : DispatchProxy.Create<IOahuState<string>, TitleProxy>();
        var proxy = (TitleProxy)input;
        var calls = 0;
        var derived = OahuState.Derive(input, value =>
        {
            calls++;
            return value;
        });

        Assert.Equal("draft", input.Current);
        Assert.Equal(input.Current, derived.Current);
        Assert.Equal(input.Current, derived.Current);
        Assert.Equal(forwards ? 1 : 2, calls);
        proxy.Title.Set("published");
        Assert.Equal("published", derived.Current);
    }

    public class TitleProxy : DispatchProxy
    {
        internal StateSource<string> Title { get; } = new("draft");

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_Current" => Title.Current,
            "get_BackingState" => Title,
            _ => throw new NotSupportedException(),
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_widened_input_with_two_compatible_views_preserves_direct_reads_and_subscriptions(bool wrapped)
    {
        using var host = new LoopHarness();
        var title = new StateSource<string>("draft");
        var count = new StateSource<Count>(new Count(42));
        IOahuState<object> input = new TitleAndCountAdapter(title, count);
        var derived = OahuState.Derive(wrapped ? new Adapter<object>(input) : input, static value => value);
        var direct = new RecordingObserver<object>();
        var observed = new RecordingObserver<object>();

        Assert.Equal(input.Current, derived.Current);
        using var directWatch = input.Subscribe(direct);
        using var derivedWatch = derived.Subscribe(observed);
        title.Set("published");
        host.Dispatcher.RunPosted();
        Assert.Equal(direct.Values, observed.Values);
        count.Set(new Count(43));
        host.Dispatcher.RunPosted();
        Assert.Equal(input.Current, derived.Current);
        Assert.Equal(2, direct.Values.Count);
        Assert.Equal(direct.Values, observed.Values);
    }

    private sealed record Count(int Value);

    private interface IForwardTitle : IOahuStateAdapter<string>
    {
        string IOahuState<string>.Current => BackingState.Current;
        IDisposable IObservable<string>.Subscribe(IObserver<string> observer) => BackingState.Subscribe(observer);
    }

    private sealed class TitleAndCountAdapter(IOahuState<string> title, IOahuState<Count> count)
        : IForwardTitle, IOahuState<Count>
    {
        public IOahuState<string> BackingState => title;
        public Count Current => count.Current;
        public IDisposable Subscribe(IObserver<Count> observer) => count.Subscribe(observer);
    }

    private sealed class TitleAdapterWithObjectState(IOahuState<string> title, IOahuState<object> count)
        : TitleAndCountState(title, count), IOahuStateAdapter<string>
    {
        public IOahuState<string> BackingState { get; } = title;
    }

    private class TitleAndCountState(IOahuState<string> title, IOahuState<object> count)
        : IOahuState<string>, IOahuState<object>
    {
        string IOahuState<string>.Current => title.Current;
        object IOahuState<object>.Current => count.Current;

        IDisposable IObservable<string>.Subscribe(IObserver<string> observer) => title.Subscribe(observer);
        IDisposable IObservable<object>.Subscribe(IObserver<object> observer) => count.Subscribe(observer);
    }

    [Fact]
    public void A_missing_or_cyclic_backing_state_is_refused_at_construction()
    {
        var first = new Adapter<int>(null!);
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(first, x => x));

        var second = new Adapter<int>(first);
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(second, x => x));

        first.BackingState = second;
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(first, x => x));
    }

    [Fact]
    public void A_backing_chain_accepts_256_adapters_and_refuses_one_more()
    {
        IOahuState<int> input = new StateSource<int>(42);
        for (var i = 0; i < StateWatch.MaxDepth; i++)
            input = new Adapter<int>(input);

        Assert.Equal(42, OahuState.Derive(input, static value => value).Current);
        var tooDeep = new Adapter<int>(input);
        Assert.Throws<InvalidOperationException>(() => OahuState.Derive(tooDeep, static value => value));
    }

    private sealed class Adapter<T>(IOahuState<T> backing) : IOahuStateAdapter<T>
    {
        public IOahuState<T> BackingState { get; set; } = backing;

        public T Current => BackingState.Current;

        public IDisposable Subscribe(IObserver<T> observer) => BackingState.Subscribe(observer);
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
        // 256 levels that each hold a 4 KiB value, the largest allowed. Whether a read of them fits on a thread is not
        // fixed: optimised code can take much less stack for a level than the value's size, and a thread can be given
        // more stack than it asked for. What is promised is that a read never overflows the stack: it returns the
        // value, or throws where it would overflow and keeps nothing. A stack overflow here would end the test run, so
        // reaching the assertions is the first thing checked.
        OnThread(stackKb, () =>
        {
            using var host = new LoopHarness();
            var source = new StateSource<Huge>(Huge.Of(1));
            var written = new HandWrittenState<Huge>(Huge.Of(1));
            IOahuState<Huge> last = handWritten ? written : source;
            for (var level = 0; level < 256; level++)
                last = OahuState.Derive(last, static value => value);

            ReadsOrRunsOutOfStack(last, 1.0);

            // Where the runtime's check already fails, the read is refused before it goes a level deeper, however
            // little stack a level takes, and so is a subscribe, which computes the value to replay. Each keeps
            // nothing, and leaves nothing subscribed or watched.
            source.Set(Huge.Of(2));
            written.Value = Huge.Of(2);
            var thrown = Assert.IsType<InsufficientExecutionStackException>(WhereStackRunsLow(() => _ = last.Current));
            Assert.Contains("ran out of stack", thrown.Message, StringComparison.Ordinal);
            var refused = new RecordingObserver<Huge>();
            Assert.IsType<InsufficientExecutionStackException>(WhereStackRunsLow(() => last.Subscribe(refused)));
            Assert.Empty(refused.Values);
            Assert.Equal(0, source.WatcherCount);
            Assert.Equal(0, written.Observers);

            // So a read with the thread's stack gives the new value or runs out again, and a subscribe that runs out
            // leaves nothing subscribed or watched either.
            ReadsOrRunsOutOfStack(last, 2.0);
            var observer = new RecordingObserver<Huge>();
            IDisposable? subscription = null;
            var failure = Record.Exception(() => subscription = last.Subscribe(observer));
            if (failure is null)
            {
                Assert.Equal(2.0, Assert.Single(observer.Values)[0]);
                subscription!.Dispose();
            }
            else
            {
                Assert.IsType<InsufficientExecutionStackException>(failure);
                Assert.Empty(observer.Values);
            }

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
        // deep input read last, so that the other three are on the stack as the read goes a level deeper. As with one
        // input, whether a read fits is not fixed, and what is promised is that it never overflows the stack.
        OnThread(stackKb, () =>
        {
            IOahuState<Huge> Leaf() =>
                handWritten ? new HandWrittenState<Huge>(Huge.Of(1)) : new StateSource<Huge>(Huge.Of(1));

            var last = Leaf();
            for (var level = 0; level < StateWatch.MaxDepth; level++)
                last = OahuState.Derive(Leaf(), Leaf(), Leaf(), last, static (a, b, c, deep) => deep);

            // Before anything is kept: where the runtime's check already fails, the read is refused.
            Assert.IsType<InsufficientExecutionStackException>(WhereStackRunsLow(() => _ = last.Current));
            ReadsOrRunsOutOfStack(last, 1.0);
        });
    }

    // Reads with the stack the thread has. Whether a deep graph of large values fits depends on how much stack a
    // level takes, which differs between platforms and with how the runtime compiled the code, and on the stack the
    // thread was given, which can be more than it asked for: on Linux a thread can reuse a stack left by one that
    // ended, up to four times the size asked for. So the read returns the value or runs out of stack.
    private static void ReadsOrRunsOutOfStack(IOahuState<Huge> state, double expected)
    {
        var value = default(Huge);
        var failed = Record.Exception(() => value = state.Current);
        if (failed is null)
            Assert.Equal(expected, value[0]);
        else
            Assert.Contains(
                "ran out of stack",
                Assert.IsType<InsufficientExecutionStackException>(failed).Message,
                StringComparison.Ordinal);
    }

    // Runs the action from the first frame at which the runtime's check fails, and returns what it threw. A read or a
    // subscribe started there is refused before it goes a level deeper, however little stack a level takes and
    // whatever stack the thread was given.
    private static Exception? WhereStackRunsLow(Action action)
    {
        Span<byte> padding = stackalloc byte[1024];
        padding[0] = 1;
        var thrown = System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? WhereStackRunsLow(action)
            : Record.Exception(action);
        GC.KeepAlive(padding[0]);
        return thrown;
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

                // Only the subscribe may be refused for want of stack, and then it delivers and watches nothing.
                var observer = new RecordingObserver<int>();
                IDisposable subscription;
                try
                {
                    subscription = last.Subscribe(observer);
                }
                catch (InsufficientExecutionStackException)
                {
                    Assert.Empty(observer.Values);
                    Assert.Equal(0, source.WatcherCount);
                    outcomes.Add(nameof(InsufficientExecutionStackException));
                    return;
                }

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

                // Until the stack runs low, however much the thread was given: a subscribe from a frame where the
                // runtime's check fails is refused before it goes a level deeper.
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
        // Derived states of small values, far more than the depth limit allows without states that are not Oahu's
        // own in between. Watching them takes more than this stack, and computing is not reached.
        OnThread(512, () =>
        {
            using var host = new LoopHarness();
            var source = new StateSource<int>(1);
            var last = DeepThroughOtherStates(source, TooDeepFor512Kb);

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
    public void A_release_goes_on_after_a_worker_stops_the_loop_and_leaves_other_watches_alone()
    {
        // The first input stops the loop from another thread during disposal. Releasing the second still detaches
        // its own watch, and the watches of a state that still has an observer are left alone.
        using var host = new LoopHarness();
        var source = new StateSource<int>(1);
        var inner = OahuState.Derive(source, static value => value + 1);
        var ending = new HandWrittenState<int>(0);
        var outer = OahuState.Derive(ending, inner, static (x, y) => x + y);
        var other = new HandWrittenState<int>(0);
        var elsewhere = OahuState.Derive(other, static value => value);
        using var subscription = outer.Subscribe(new RecordingObserver<int>());
        using var kept = elsewhere.Subscribe(new RecordingObserver<int>());

        ending.Disposing = host.StopOnAWorker;
        subscription.Dispose();

        Assert.Equal(0, source.WatcherCount);
        Assert.Equal(1, other.Observers);
        host.Dispose();
        Assert.Equal(1, other.Observers);
        kept.Dispose();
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

            // The base of the first input counts each time it is attached.
            var first = new HandWrittenState<int>(1);
            var attached = 0;
            first.Subscribing = () => attached++;
            var second = new StateSource<int>(1);
            var shallow = DeepThroughOtherStates(first, levels: 250);
            var deep = DeepThroughOtherStates(second, TooDeepFor512Kb);
            var sum = OahuState.Derive(shallow, deep, static (x, y) => x + y);

            // The first input does fit: watched alone on this stack, it works.
            using (shallow.Subscribe(new RecordingObserver<int>()))
                Assert.Equal(1, first.Observers);
            Assert.Equal(0, first.Observers);
            Assert.Equal(1, attached);

            Assert.Throws<InsufficientExecutionStackException>(() => sum.Subscribe(new RecordingObserver<int>()));

            // The first input was attached before the second was refused, and that watch was released. Without the
            // attachment, the refusal could have come before anything was watched, and nothing here would show it.
            Assert.Equal(2, attached);
            Assert.Equal(0, first.Observers);
            Assert.Equal(0, second.WatcherCount);
            Assert.Empty(host.Sink.Faults);
        });
    }

    // A depth whose watch cannot fit the stack of a thread that asked for 512 KiB, whatever code the runtime compiles
    // for it and wherever the runtime stops calling the stack safe. Watching a level is at least one call that is
    // really made: a derived state's WatchInputs calls the next level's through its WatchInput delegate,
    // StateWatch.Attach and IOahuWatchedState.TryWatch, and that cycle comes back to WatchInputs, so it cannot all be
    // inlined. A call that makes another takes at least 16 bytes of stack on a 64-bit platform. So 160,000 levels
    // take at least 2,560,000 bytes. The thread can be given more stack than it asked for: on Linux it can reuse a
    // stack left by a thread that ended, of up to four times the size asked for, which is 2,097,152 bytes.
    //
    // It is not a depth that was measured to be enough. 2,000 levels were, and fitted once the runtime had compiled
    // the watch a second time: a level took 496 bytes as first compiled and 193 after, where it was measured.
    private const int TooDeepFor512Kb = 160_000;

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
    public void A_failing_outer_read_keeps_the_result_stored_by_a_nested_read()
    {
        using var host = new LoopHarness();
        var input = new StateSource<int>(0);
        var computations = 0;
        Action? computing = null;
        var graph = OahuState.Derive(input, value =>
        {
            computations++;
            computing?.Invoke();
            return value;
        });
        Assert.Equal(0, graph.Current);

        var failure = new InvalidOperationException("Outer computation failed.");
        input.Set(1);
        computing = () =>
        {
            computing = null;
            input.Set(2);
            Assert.Equal(2, graph.Current);
            throw failure;
        };

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => graph.Current));
        Assert.Equal(2, graph.Current);
        Assert.Equal(3, computations);
    }

    [Fact]
    public void Neither_owner_can_read_a_graph_over_inputs_bound_on_different_threads()
    {
        using var first = new LoopHarness();
        var left = new StateSource<int>(1);
        var right = new StateSource<int>(2);
        using var leftSubscription = left.Subscribe(new RecordingObserver<int>());
        var graph = OahuState.Derive(left, right, (a, b) => a + b);
        Assert.Equal(3, graph.Current);

        OtherThread.Run(() =>
        {
            using var second = new LoopHarness();
            using var rightSubscription = right.Subscribe(new RecordingObserver<int>());
            Assert.Throws<InvalidOperationException>(() => graph.Current);
            Assert.Empty(second.Sink.Faults);
        });

        Assert.Throws<InvalidOperationException>(() => graph.Current);
        Assert.Empty(first.Sink.Faults);
    }

    [Fact]
    public void First_replay_keeps_the_newer_value_when_equality_reenters_the_graph()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        Action? duringComparison = null;
        var graph = OahuState.Derive(source, value => new StateSourceTests.Compared(value, () => duringComparison?.Invoke()));
        Assert.Equal(0, graph.Current.Value);
        source.Set(1);
        duringComparison = () =>
        {
            duringComparison = null;
            source.Set(2);
            Assert.Equal(2, graph.Current.Value);
        };

        var observer = new RecordingObserver<StateSourceTests.Compared>();
        using var subscription = graph.Subscribe(observer);
        host.Loop.Drain();

        Assert.Equal([2], observer.Values.Select(value => value.Value));
        Assert.Equal(2, graph.Current.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_original_reader_rechecks_ownership_after_an_unobserved_input_binds(bool bindBySet)
    {
        var source = new StateSource<int>(1);
        var graph = OahuState.Derive(source, value => value + 1);
        Assert.Equal(2, graph.Current);

        OtherThread.Run(() =>
        {
            using var worker = new LoopHarness();
            if (bindBySet)
                source.Set(2);
            else
                source.Subscribe(new RecordingObserver<int>()).Dispose();
        });

        Assert.Throws<InvalidOperationException>(() => graph.Current);
    }

    [Fact]
    public void A_formerly_watched_chain_checks_its_owner_once_on_a_cache_hit()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(1);
        var graph = OahuState.Derive(OahuState.Derive(source, value => value + 1), value => value + 1);
        graph.Subscribe(new RecordingObserver<int>()).Dispose();
        var checks = 0;
        host.Dispatcher.CheckingThread = () => checks++;
        Assert.Equal(3, graph.Current);
        host.Dispatcher.CheckingThread = null;
        Assert.Equal(1, checks);
    }

    [Fact]
    public void A_worker_can_prepare_an_unbound_graph_before_the_UI_subscribes()
    {
        using var host = new LoopHarness();
        IOahuState<int>? graph = null;
        StateSource<int>? source = null;
        OtherThread.Run(() =>
        {
            source = new StateSource<int>(1);
            graph = OahuState.Derive(source, value => 2 * value);
            Assert.Equal(2, graph.Current);
            source.Set(3);
        });

        var observer = new RecordingObserver<int>();
        using var subscription = graph!.Subscribe(observer);
        Assert.Equal([6], observer.Values);
        source!.Set(4);
        host.Dispatcher.RunNext();
        Assert.Equal([6, 8], observer.Values);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_worker_cannot_read_a_warm_graph_after_an_input_binds(bool observeGraph)
    {
        using var host = new LoopHarness();
        var source = new EditableSource<int>(1);
        var calls = 0;
        var nested = OahuState.Derive(source, value =>
        {
            calls++;
            return value * 2;
        });
        var graph = OahuState.Derive(nested, value => value + 1);
        Assert.Equal(3, graph.Current);
        var observer = new RecordingObserver<int>();
        using var subscription = observeGraph ? graph.Subscribe(observer) : source.Subscribe(observer);

        OtherThread.Run(() => Assert.Throws<InvalidOperationException>(() => graph.Current));
        Assert.Equal(1, calls);
        Assert.Empty(host.Sink.Faults);
        source.Set(2);
        host.Dispatcher.RunNext();
        Assert.Equal(5, graph.Current);
        Assert.Equal(observeGraph ? 5 : 2, observer.Values[^1]);
    }

    [Fact]
    public void A_bound_input_on_a_later_branch_is_checked_before_an_earlier_branch_computes()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(2);
        using var subscription = source.Subscribe(new RecordingObserver<int>());
        var calls = 0;
        var first = OahuState.Derive(new HandWrittenState<int>(3), value =>
        {
            calls++;
            return value * 2;
        });
        var graph = OahuState.Derive(first, source, (left, right) => left + right);

        OtherThread.Run(() => Assert.Throws<InvalidOperationException>(() => graph.Current));

        Assert.Equal(0, calls);
        Assert.Equal(8, graph.Current);
        Assert.Equal(1, calls);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_fault_raised_inside_an_inputs_dispose_does_not_interrupt_the_release()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(1);
        var ending = new HandWrittenState<int>(0);
        var remaining = new HandWrittenState<int>(0);
        var inner = OahuState.Derive(ending, remaining, static (x, y) => x + y);

        // The outer state has only inputs of Oahu's own: the inner state, released first, and a source.
        var outer = OahuState.Derive(inner, source, static (x, y) => x + y);
        var subscription = outer.Subscribe(new RecordingObserver<int>());
        Assert.Equal(1, remaining.Observers);

        // The inner state's first input raises a fault as it is disposed, and pumps the run loop.
        ending.Disposing = () =>
        {
            host.Loop.RaiseFault(new InvalidOperationException("Something broke."));
            host.Dispatcher.RunPosted();
        };

        // A fault unwinds nothing, so the release goes on to the end: the inner state's other input, and the outer
        // state's watch of the source.
        subscription.Dispose();

        Assert.Equal(0, ending.Observers);
        Assert.Equal(0, remaining.Observers);
        Assert.Equal(0, source.WatcherCount);
        Assert.Single(host.Sink.Faults);
        host.Sink.TakeEnd();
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

    private static int[] Numbers(RecordingObserver<Hooked> observer) =>
        observer.Values.Select(static value => value.Number).ToArray();

    /// <summary>An action that runs once, the next time a <see cref="Hooked"/> is compared.</summary>
    private sealed class OnceHook
    {
        public Action? Action { get; set; }

        public void Run()
        {
            var action = Action;
            Action = null;
            action?.Invoke();
        }
    }

    /// <summary>A value whose <see cref="Equals(Hooked?)"/> first runs its hook's action, if it has one.</summary>
    private sealed record Hooked(int Number, OnceHook Hook)
    {
        public bool Equals(Hooked? other)
        {
            Hook.Run();
            return other is not null && Number == other.Number;
        }

        public override int GetHashCode() => Number;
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

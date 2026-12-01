using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

public sealed class EditableSourceTests
{
    [Fact]
    public void It_is_a_state_a_new_observer_receives_the_value_and_a_set_reaches_it_in_a_later_turn()
    {
        using var host = new LoopHarness();
        var source = new EditableSource<string>("Plan");
        IOahuState<object> state = source;
        var observer = new RecordingObserver<object>();

        using var subscription = state.Subscribe(observer);
        source.Set("Plan B");

        Assert.Equal("Plan B", source.Current);
        Assert.Equal(["Plan"], observer.Values);
        host.Dispatcher.RunPosted();
        Assert.Equal(["Plan", "Plan B"], observer.Values);
    }

    [Fact]
    public void Without_an_accept_function_an_edit_sets_the_proposed_value()
    {
        using var host = new LoopHarness();
        var source = new EditableSource<int>(0);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        source.Edit(1);

        // Settled when Edit returns; delivered in a later turn, as a set is.
        Assert.Equal(1, source.Current);
        Assert.Equal([0], observer.Values);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal([0, 1], observer.Values);
    }

    [Fact]
    public void An_edit_sets_what_the_accept_function_returns_for_the_current_and_the_proposed_value()
    {
        using var host = new LoopHarness();
        var calls = new List<(string Current, string Proposed)>();
        var source = new EditableSource<string>("Plan", (current, proposed) =>
        {
            calls.Add((current, proposed));
            return proposed.TrimEnd();
        });
        var observer = new RecordingObserver<string>();
        using var subscription = source.Subscribe(observer);

        source.Edit("Plans  ");

        Assert.Equal([("Plan", "Plans  ")], calls);
        Assert.Equal("Plans", source.Current);
        host.Dispatcher.RunPosted();
        Assert.Equal(["Plan", "Plans"], observer.Values);
    }

    [Fact]
    public void An_edit_that_is_refused_changes_nothing_and_queues_nothing()
    {
        using var host = new LoopHarness();
        var source = new EditableSource<int>(5, (current, _) => current);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        source.Edit(9);

        Assert.Equal(5, source.Current);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal([5], observer.Values);
    }

    [Fact]
    public void An_edit_changed_back_to_the_current_value_changes_nothing_and_queues_nothing()
    {
        using var host = new LoopHarness();
        var source = new EditableSource<string>("Plan", (_, proposed) => proposed.TrimEnd());
        var observer = new RecordingObserver<string>();
        using var subscription = source.Subscribe(observer);

        source.Edit("Plan ");

        Assert.Equal("Plan", source.Current);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(["Plan"], observer.Values);
    }

    [Fact]
    public void A_set_does_not_call_the_accept_function()
    {
        using var host = new LoopHarness();
        var source = new EditableSource<int>(0, (_, _) => throw new InvalidOperationException("Not for a set."));

        source.Set(3);

        Assert.Equal(3, source.Current);
    }

    [Fact]
    public void An_exception_from_the_accept_function_goes_to_the_caller_and_its_result_is_not_set()
    {
        using var host = new LoopHarness();
        var source = new EditableSource<int>(0, (_, _) => throw new ArgumentException("No."));
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        Assert.Throws<ArgumentException>(() => source.Edit(1));

        Assert.Equal(0, source.Current);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_edit_off_the_loops_thread_is_a_fault_before_the_accept_function_runs_even_if_it_would_be_refused()
    {
        using var host = new LoopHarness();
        var accepts = 0;
        var source = new EditableSource<int>(0, (current, _) =>
        {
            accepts++;
            return current;
        });
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        var thrown = OtherThread.Catch(() => source.Edit(1));

        var caught = Assert.IsType<OahuFaultException>(thrown);
        Assert.Equal(caught.Message, Assert.Single(host.Sink.Faults).Message);
        Assert.Contains("edited", caught.Message);
        Assert.Equal(0, accepts);
        Assert.Equal(0, source.Current);
    }

    [Fact]
    public void An_edit_on_a_thread_with_no_loop_before_binding_throws_before_the_accept_function_runs()
    {
        var accepts = 0;
        var source = new EditableSource<int>(0, (_, proposed) =>
        {
            accepts++;
            return proposed;
        });

        var thrown = OtherThread.Catch(() => source.Edit(2));

        Assert.IsType<InvalidOperationException>(thrown);
        Assert.Equal(0, accepts);
        Assert.Equal(0, source.Current);
    }

    [Fact]
    public void An_edit_binds_the_source_even_when_it_is_refused()
    {
        using var host = new LoopHarness();
        var source = new EditableSource<int>(0, (current, _) => current);

        source.Edit(1);
        var thrown = OtherThread.Catch(() => source.Set(2));

        // Bound by the edit: a set on another thread is a fault now, and changes nothing.
        Assert.IsType<OahuFaultException>(thrown);
        Assert.Single(host.Sink.Faults);
        Assert.Equal(0, source.Current);
    }

    [Fact]
    public void An_edit_from_an_observer_is_delivered_later_in_the_same_turn()
    {
        using var host = new LoopHarness();
        EditableSource<int>? source = null;
        source = new EditableSource<int>(0);
        var observer = new RecordingObserver<int>(then: value =>
        {
            if (value == 1)
                source.Edit(2);
        });
        using var subscription = source.Subscribe(observer);

        source.Edit(1);
        host.Dispatcher.RunPosted();

        Assert.Equal([0, 1, 2], observer.Values);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void What_the_accept_function_returns_is_set_after_anything_it_set_itself()
    {
        using var host = new LoopHarness();
        EditableSource<int>? source = null;
        source = new EditableSource<int>(0, (_, proposed) =>
        {
            source!.Set(5);
            return proposed;
        });

        source.Edit(9);

        Assert.Equal(9, source.Current);
    }
}

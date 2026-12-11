using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

public sealed class LoopDisposalTests
{
    private readonly List<string> _log = [];

    [Fact]
    public void Disposing_a_loop_drops_what_is_queued_and_the_posted_turn_then_does_nothing()
    {
        var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log));

        host.Dispose();
        host.Dispatcher.RunPosted();

        Assert.Empty(_log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_disposed_loop_drops_work_it_is_given_without_throwing()
    {
        var host = new LoopHarness();
        host.Dispose();

        host.Loop.Enqueue(new LoggingEntry("a", _log));
        host.Loop.Drain();

        Assert.Empty(_log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Draining_a_disposed_loop_does_nothing()
    {
        var host = new LoopHarness();
        host.Dispose();

        host.Loop.Drain();

        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_turn_stops_after_the_entry_that_disposes_its_loop()
    {
        var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, host.Dispose));
        host.Loop.Enqueue(new LoggingEntry("b", _log));

        host.Dispatcher.RunPosted();

        Assert.Equal(["a"], _log);
        Assert.Null(OahuLoop.ForCurrentThread);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_entry_that_disposes_its_loop_finds_the_rest_of_the_queue_dropped_at_once()
    {
        var host = new LoopHarness();
        var queuedAfterDispose = -1;
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Dispose();
            queuedAfterDispose = host.Loop.QueuedCount;
        }));
        host.Loop.Enqueue(new LoggingEntry("b", _log));

        host.Dispatcher.RunPosted();

        Assert.Equal(0, queuedAfterDispose);
        Assert.Equal(["a"], _log);
    }

    [Fact]
    public void Queuing_on_a_loop_another_thread_stopped_drops_what_was_queued_before_too()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log));
        host.StopOnAWorker();
        Assert.Equal(1, host.Loop.QueuedCount);

        host.Loop.Enqueue(new LoggingEntry("b", _log));

        Assert.Equal(0, host.Loop.QueuedCount);
        host.Dispatcher.RunPosted();
        Assert.Empty(_log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_fault_raised_after_a_loop_is_disposed_still_ends_the_app()
    {
        var host = new LoopHarness();
        host.Dispose();
        var fault = new InvalidOperationException("Late.");

        OtherThread.Run(() => host.Loop.RaiseFault(fault));

        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.Same(fault, host.Sink.TakeEnd());
    }

    [Fact]
    public void A_turn_stops_after_the_entry_during_which_another_thread_stops_the_loop()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, host.StopOnAWorker));
        host.Loop.Enqueue(new LoggingEntry("b", _log));

        host.Dispatcher.RunPosted();

        Assert.Equal(["a"], _log);
        Assert.True(host.Loop.IsStopped);
        Assert.Equal(0, host.Loop.QueuedCount);
    }

    [Fact]
    public void A_faulted_loop_can_be_disposed_and_its_thread_reused()
    {
        var host = new LoopHarness();
        host.Loop.RaiseFault(new InvalidOperationException("Broken."));
        Assert.Same(host.Loop, OahuLoop.ForCurrentThread);

        host.Dispose();

        using var next = new LoopHarness();
        Assert.Same(next.Loop, OahuLoop.ForCurrentThread);
        Assert.False(next.Loop.IsFaulted);
    }

    [Fact]
    public void IsDisposed_is_false_on_a_new_loop_and_true_after_Dispose_and_a_second_Dispose()
    {
        var host = new LoopHarness();
        Assert.False(host.Loop.IsDisposed);

        host.Dispose();
        Assert.True(host.Loop.IsDisposed);

        host.Loop.Dispose();
        Assert.True(host.Loop.IsDisposed);
    }

    [Fact]
    public void A_stopped_loop_is_not_disposed()
    {
        using var host = new LoopHarness();

        host.StopOnAWorker();

        Assert.True(host.Loop.IsStopped);
        Assert.False(host.Loop.IsDisposed);
    }

    [Fact]
    public void A_faulted_loop_is_not_disposed_until_it_is_disposed()
    {
        var host = new LoopHarness();
        host.Loop.RaiseFault(new InvalidOperationException("Broken."));
        Assert.False(host.Loop.IsDisposed);

        host.Dispose();

        Assert.True(host.Loop.IsDisposed);
    }

    [Fact]
    public void IsDisposed_reads_the_same_on_another_thread()
    {
        var host = new LoopHarness();
        var before = false;
        var after = false;

        OtherThread.Run(() => before = host.Loop.IsDisposed);
        host.Dispose();
        OtherThread.Run(() => after = host.Loop.IsDisposed);

        Assert.False(before);
        Assert.True(after);
    }
}

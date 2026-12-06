using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Sources;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

/// <summary>
/// What a loop holds when it ends: the loop's thread drops it wherever it finds the loop ended, and a loop disposed
/// from another thread asks its thread to look.
/// </summary>
public sealed class LoopShutdownTests
{
    private readonly List<string> _log = [];

    // A posted turn that a nested run loop reaches inside a turn, after a worker disposed the loop, drops what the loop
    // holds there and then: before, it returned at the running turn and left it all until the outer turn ended.
    [Fact]
    public void A_posted_turn_pumped_inside_a_turn_after_a_worker_disposed_the_loop_drops_what_the_loop_holds()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var second = new CountingEntry();
        var heldAfterPump = -1;
        var queuedAfterPump = -1;

        host.Loop.Enqueue(new LoggingEntry("first", _log, () =>
        {
            OtherThread.Run(host.Dispose);
            host.Dispatcher.RunNext();
            heldAfterPump = holding.HeldCount;
            queuedAfterPump = host.Loop.QueuedCount;
        }));
        host.Loop.Enqueue(second);
        host.Loop.Drain();

        Assert.Equal(0, heldAfterPump);
        Assert.Equal(0, queuedAfterPump);
        Assert.Equal(0, second.Runs);
        Assert.Empty(host.Sink.Faults);
    }

    // The first subscription moves what the source held to its pending occurrences and posts their release. A worker
    // that disposes the loop while they move leaves Post to find the loop ended, and the occurrences go there. However
    // late the worker is, they are gone once the thread has run what was posted: the release, or the worker's drop.
    // Before, Post returned and nothing was posted, so all of them stayed.
    [Fact]
    public void A_worker_that_disposes_the_loop_while_the_first_subscription_takes_the_held_occurrences_leaves_none_held()
    {
        const int Held = 500_000;
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: Held);
        for (var i = 0; i < Held; i++)
            source.Publish(i);

        var started = new ManualResetEventSlim();
        var worker = new Thread(() =>
        {
            started.Set();
            // The move has begun once the first occurrence is pending: dispose while the rest are moving.
            var spin = new SpinWait();
            while (source.PendingCount == 0)
                spin.SpinOnce(sleep1Threshold: -1);
            host.Dispose();
        });
        worker.Start();
        started.Wait(TestContext.Current.CancellationToken);

        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);
        worker.Join();
        host.Dispatcher.RunPosted();

        Assert.Equal(0, source.PendingCount);
        Assert.Equal(0, source.HeldCount);
        Assert.Empty(observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    // Post on the loop's thread is one of the loop's operations there: on a loop a worker ended, it drops what the loop
    // holds, as every other operation on that thread does.
    [Fact]
    public void Post_on_the_loops_thread_after_a_worker_disposed_the_loop_drops_what_the_loop_holds()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var entry = new CountingEntry();
        host.Loop.Enqueue(entry);
        OtherThread.Run(host.Dispose);

        host.Loop.Post(() => _log.Add("posted"));

        Assert.Equal(0, holding.HeldCount);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Empty(_log);
        Assert.Empty(host.Sink.Faults);
    }

    // The dispatcher's TryPost is code of the app's: a worker can end the loop while it runs. The end is checked after
    // it, so what the loop holds goes before Post returns.
    [Fact]
    public void Post_on_the_loops_thread_drops_what_the_loop_holds_when_a_worker_disposes_the_loop_inside_TryPost()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var entry = new DroppingEntry();
        host.Loop.Enqueue(entry);
        host.Dispatcher.BeforePost = () =>
        {
            host.Dispatcher.BeforePost = null;
            OtherThread.Run(host.Dispose);
        };

        host.Loop.Post(() => _log.Add("posted"));

        Assert.Equal(0, holding.HeldCount);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(1, entry.Drops);

        host.Dispatcher.RunPosted();
        Assert.Empty(_log);
        Assert.Equal(0, entry.Runs);
        Assert.Empty(host.Sink.Faults);
    }

    // Value code that pumps the run loop reaches the posted turn as a run does: a loop a worker ended drops its queue
    // there, and the turn runs nothing.
    [Fact]
    public void A_posted_turn_pumped_inside_value_code_after_a_worker_disposed_the_loop_drops_the_queue()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(1);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);
        source.Set(2);
        var queuedAfterPump = -1;

        host.Loop.EnterNativeCall();
        using (host.Loop.EnterValueCode())
        {
            OtherThread.Run(host.Dispose);
            host.Dispatcher.RunNext();
            queuedAfterPump = host.Loop.QueuedCount;
        }

        host.Loop.ExitNativeCall(drain: false);

        Assert.Equal(0, queuedAfterPump);
        Assert.DoesNotContain(2, observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    // A worker's Dispose asks the loop's thread to drop what it holds: the thread need not use Oahu again for that.
    [Fact]
    public void A_worker_that_disposes_the_loop_posts_a_drop_that_lets_go_of_what_the_loop_holds()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);

        OtherThread.Run(host.Dispose);

        // The worker cannot touch what the loop's thread holds. It posted one drop, which the thread runs.
        Assert.Equal(1, holding.HeldCount);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunNext();
        Assert.Equal(0, holding.HeldCount);
        Assert.Empty(host.Sink.Faults);
    }

    // The drop runs where the thread is, even inside a turn: dropping delivers nothing. The entry that pumped finishes;
    // the next is dropped, and never runs.
    [Fact]
    public void A_drop_that_a_nested_run_loop_reaches_inside_a_turn_drops_the_queue_and_the_turn_runs_nothing_more()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var second = new DroppingEntry();
        var heldAfterPump = -1;
        var queuedAfterPump = -1;
        var droppedAfterPump = -1;
        host.Loop.Enqueue(new LoggingEntry("first", _log, () =>
        {
            OtherThread.Run(host.Dispose);
            host.Dispatcher.RunNext();
            heldAfterPump = holding.HeldCount;
            queuedAfterPump = host.Loop.QueuedCount;
            droppedAfterPump = second.Drops;
            _log.Add("first returns");
        }));
        host.Loop.Enqueue(second);

        host.Dispatcher.RunNext();

        Assert.Equal(["first", "first returns"], _log);
        Assert.Equal(0, heldAfterPump);
        Assert.Equal(0, queuedAfterPump);
        Assert.Equal(1, droppedAfterPump);
        Assert.Equal(0, second.Runs);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    // Inside value code too, which a turn or a native call always surrounds.
    [Fact]
    public void A_drop_that_value_code_reaches_by_pumping_drops_what_the_loop_holds_there()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var heldAfterPump = -1;

        host.Loop.EnterNativeCall();
        using (host.Loop.EnterValueCode())
        {
            OtherThread.Run(host.Dispose);
            host.Dispatcher.RunNext();
            heldAfterPump = holding.HeldCount;
        }

        host.Loop.ExitNativeCall(drain: false);

        Assert.Equal(0, heldAfterPump);
        Assert.Empty(host.Sink.Faults);
    }

    // The first subscription posts the source's release, and a dispatcher may run older work inside that TryPost: a
    // drop there is no fault, since it delivers nothing, and the source then holds and delivers nothing.
    [Fact]
    public void A_drop_the_dispatcher_runs_inside_the_first_subscriptions_TryPost_leaves_the_source_holding_nothing()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 2);
        source.Publish(1);
        source.Publish(2);
        var pendingAfterDrop = -1;
        host.Dispatcher.BeforePost = () =>
        {
            host.Dispatcher.BeforePost = null;
            OtherThread.Run(host.Dispose);
            host.Dispatcher.RunNext();
            pendingAfterDrop = source.PendingCount;
        };
        var observer = new RecordingObserver<int>();

        using var subscription = source.Subscribe(observer);

        // The drop ran there and dropped them, and the post went through: nothing threw out of TryPost to look like a
        // refusal.
        Assert.Equal(0, pendingAfterDrop);
        Assert.Equal(0, host.Dispatcher.Refusals);
        Assert.False(host.Loop.IsStopped);
        Assert.Equal(0, source.PendingCount);
        Assert.Equal(0, source.HeldCount);
        Assert.Empty(host.Sink.Faults);
        host.Dispatcher.RunPosted();
        Assert.Empty(observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    // The turn takes the actions that wait for its end before it runs them. A drop one of them reaches by pumping
    // calls in place of their run the dropped of those given since, and leaves the rest to run: each looks for itself
    // whether the loop still takes work.
    [Fact]
    public void A_drop_reached_while_the_actions_waiting_for_a_delivery_run_drops_those_given_since_and_the_others_still_run()
    {
        using var host = new LoopHarness();
        var dropped = new List<string>();
        var droppedInA = -1;
        var cSawTheEnd = false;
        host.Loop.Enqueue(new LoggingEntry("entry", _log, () =>
        {
            host.Loop.WhenDelivered(
                () =>
                {
                    _log.Add("A");
                    host.Loop.WhenDelivered(() => _log.Add("B"), () => dropped.Add("B"));
                    OtherThread.Run(host.Dispose);
                    host.Dispatcher.RunNext();
                    droppedInA = dropped.Count;
                },
                () => dropped.Add("A"));
            host.Loop.WhenDelivered(
                () =>
                {
                    _log.Add("C");
                    cSawTheEnd = !host.Loop.TakesWork;
                },
                () => dropped.Add("C"));
        }));

        host.Dispatcher.RunNext();

        Assert.Equal(["entry", "A", "C"], _log);
        Assert.Equal(["B"], dropped);
        Assert.Equal(1, droppedInA);
        Assert.True(cSawTheEnd);
        Assert.Empty(host.Sink.Faults);
    }

    // Work the dispatcher reached during a run waits, and is posted again, one by one, as the run ends. A drop reached
    // inside one of those posts clears what still waits, and the posting stops there.
    [Fact]
    public void A_drop_reached_while_waiting_work_is_posted_again_stops_the_posting_and_none_of_it_runs()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("entry", _log, () =>
        {
            // The posted work the dispatcher reaches inside the turn waits for it to end.
            host.Dispatcher.RunNext();
            host.Dispatcher.RunNext();
            host.Dispatcher.BeforePost = () =>
            {
                host.Dispatcher.BeforePost = null;
                OtherThread.Run(host.Dispose);
                host.Dispatcher.RunNext();
            };
        }));
        host.Loop.Post(() => _log.Add("w1"));
        host.Loop.Post(() => _log.Add("w2"));

        host.Dispatcher.RunNext();

        // w1 was being posted again when the drop ran; w2 never was. Nothing threw out of TryPost.
        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.False(host.Loop.IsStopped);
        host.Dispatcher.RunPosted();
        Assert.Equal(["entry"], _log);
        Assert.Empty(host.Sink.Faults);
    }

    // The loop has ended whatever the dispatcher does with the drop: a refusal or a throw is not the stop of a
    // dispatcher that refused work, and Dispose throws nothing for it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_worker_Dispose_whose_drop_the_dispatcher_refuses_or_throws_on_returns_and_does_not_stop_the_loop(
        bool throws)
    {
        using var host = new LoopHarness();
        host.Dispatcher.Mode = throws ? PostMode.Throws : PostMode.Refuses;

        var thrown = OtherThread.Catch(host.Dispose);

        Assert.Null(thrown);
        Assert.Equal(1, host.Dispatcher.Refusals);
        Assert.False(host.Loop.IsStopped);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_loop_disposed_twice_from_workers_posts_one_drop()
    {
        using var host = new LoopHarness();

        OtherThread.Run(host.Dispose);
        OtherThread.Run(host.Dispose);

        Assert.Equal(1, host.Dispatcher.PostedCount);
    }

    // On the loop's thread Dispose drops at once, so it posts nothing, and a later Dispose from a worker posts nothing
    // either.
    [Fact]
    public void A_loop_disposed_on_its_thread_posts_no_drop_and_neither_does_a_later_worker_Dispose()
    {
        using var host = new LoopHarness();

        host.Dispose();
        OtherThread.Run(host.Dispose);

        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    // A dispatcher that runs the drop off the loop's thread, later or inside the worker's TryPost, breaks the rule for
    // every posted action: it is the same fault, and nothing is dropped there.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_drop_run_off_the_loops_thread_is_the_fault_of_posted_work_run_there_and_drops_nothing(bool inline)
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        if (inline)
        {
            host.Dispatcher.Mode = PostMode.RunsInline;
            OtherThread.Run(host.Dispose);
        }
        else
        {
            OtherThread.Run(host.Dispose);
            OtherThread.Run(host.Dispatcher.RunNext);
        }

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("ran work posted to an Oahu loop off the loop's thread", fault.Message, StringComparison.Ordinal);
        Assert.Equal(1, holding.HeldCount);
    }

    private sealed class DroppingEntry : IOahuLoopEntry
    {
        public int Runs { get; private set; }

        public int Drops { get; private set; }

        public void Run() => Runs++;

        public void Drop() => Drops++;
    }
}

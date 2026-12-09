using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Sources;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

/// <summary>
/// What a loop holds when it ends: the loop's thread drops it wherever it finds the loop ended. Another thread can stop
/// or fault the loop, and the loop's thread finds that at its next check.
/// </summary>
public sealed class LoopShutdownTests
{
    private readonly List<string> _log = [];

    // A posted turn that a nested run loop reaches inside a turn, after a worker stopped the loop, drops what the loop
    // holds there and then: before, it returned at the running turn and left it all until the outer turn ended.
    [Fact]
    public void A_posted_turn_pumped_inside_a_turn_after_a_worker_stopped_the_loop_drops_what_the_loop_holds()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var second = new CountingEntry();
        var heldAfterPump = -1;
        var queuedAfterPump = -1;

        host.Loop.Enqueue(new LoggingEntry("first", _log, () =>
        {
            host.StopOnAWorker();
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
    // that ends the loop while the dispatcher takes that post leaves Post to find the loop ended as it returns, and the
    // occurrences go there, before the thread has run anything posted. Before, Post returned and they stayed.
    [Fact]
    public void A_worker_that_stops_the_loop_while_the_first_subscription_posts_its_release_leaves_nothing_held_when_Subscribe_returns()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 2);
        source.Publish(1);
        source.Publish(2);
        var pendingInsideTryPost = -1;
        host.Dispatcher.BeforePost = () =>
        {
            host.Dispatcher.BeforePost = null;
            pendingInsideTryPost = source.PendingCount;
            host.StopOnAWorker();
        };
        var observer = new RecordingObserver<int>();

        using var subscription = source.Subscribe(observer);

        Assert.Equal(2, pendingInsideTryPost);
        Assert.Equal(0, source.PendingCount);
        Assert.Equal(0, source.HeldCount);
        Assert.True(host.Loop.IsStopped);

        host.Dispatcher.RunPosted();
        Assert.Empty(observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    // Post on the loop's thread is one of the loop's operations there: on a loop a worker ended, it drops what the loop
    // holds, as every other operation on that thread does.
    [Fact]
    public void Post_on_the_loops_thread_after_a_worker_stopped_the_loop_drops_what_the_loop_holds()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var entry = new CountingEntry();
        host.Loop.Enqueue(entry);
        host.StopOnAWorker();

        host.Loop.Post(() => _log.Add("posted"));

        Assert.Equal(0, holding.HeldCount);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Empty(_log);
        Assert.Empty(host.Sink.Faults);
    }

    // The dispatcher's TryPost is code of the app's: a worker can end the loop while it runs. The end is checked after
    // it, so what the loop holds goes before Post returns.
    [Fact]
    public void Post_on_the_loops_thread_drops_what_the_loop_holds_when_a_worker_stops_the_loop_inside_TryPost()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var entry = new DroppingEntry();
        host.Loop.Enqueue(entry);
        host.Dispatcher.BeforePost = () =>
        {
            host.Dispatcher.BeforePost = null;
            host.StopOnAWorker();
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

    // Value code that pumps the run loop reaches the posted turn as a run does: a loop a worker stopped drops its queue
    // there, and the turn runs nothing.
    [Fact]
    public void A_posted_turn_pumped_inside_value_code_after_a_worker_stopped_the_loop_drops_the_queue()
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
            host.StopOnAWorker();
            host.Dispatcher.RunNext();
            queuedAfterPump = host.Loop.QueuedCount;
        }

        host.Loop.ExitNativeCall(drain: false);

        Assert.Equal(0, queuedAfterPump);
        Assert.DoesNotContain(2, observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    // A worker whose post the dispatcher refuses stops the loop, and a stop posts no drop. A lookup of the thread's loop
    // finds it ended, returns it, and drops what it holds.
    [Fact]
    public void A_lookup_of_the_threads_loop_after_a_worker_stopped_it_drops_what_the_loop_holds()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var entry = new DroppingEntry();
        host.Loop.Enqueue(entry);
        host.Dispatcher.Mode = PostMode.Refuses;

        OtherThread.Run(() => host.Loop.Post(() => _log.Add("posted")));

        Assert.True(host.Loop.IsStopped);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.Equal(1, holding.HeldCount);
        Assert.Equal(1, host.Loop.QueuedCount);

        Assert.Same(host.Loop, OahuLoop.ForCurrentThread);

        Assert.Equal(0, holding.HeldCount);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(1, entry.Drops);
        Assert.Empty(_log);
        Assert.Empty(host.Sink.Faults);
    }

    // A fault a worker raises is reported on the worker, which drops nothing of the loop's, and a fault posts no drop. A
    // lookup of the thread's loop finds it ended, returns it, and drops what it holds.
    [Fact]
    public void A_lookup_of_the_threads_loop_after_a_worker_faulted_it_drops_what_the_loop_holds()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var entry = new DroppingEntry();
        host.Loop.Enqueue(entry);

        OtherThread.Run(() => host.Loop.RaiseFault(new InvalidOperationException("Elsewhere.")));
        host.Sink.TakeEnd();

        Assert.True(host.Loop.IsFaulted);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.Equal(1, holding.HeldCount);
        Assert.Equal(1, host.Loop.QueuedCount);

        Assert.Same(host.Loop, OahuLoop.ForCurrentThread);

        Assert.Equal(0, holding.HeldCount);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(1, entry.Drops);
        Assert.Equal(0, host.Sink.EndsLeft);
    }

    // A fault during a run, which only a test's sink lets go on, leaves that run to deliver what was already queued and
    // to run what waits for its delivery. A lookup inside the run drops what sources hold, and keeps those.
    [Fact]
    public void A_lookup_inside_a_run_that_faulted_keeps_what_the_run_still_delivers_and_drops_what_sources_hold()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var queuedAfterLookup = -1;
        var heldAfterLookup = -1;
        host.Loop.Enqueue(new LoggingEntry("faults", _log, () =>
        {
            host.Loop.WhenDelivered(() => _log.Add("delivered"), () => _log.Add("dropped"));
            host.Loop.RaiseFault(new InvalidOperationException("In the run."));
            Assert.Same(host.Loop, OahuLoop.ForCurrentThread);
            queuedAfterLookup = host.Loop.QueuedCount;
            heldAfterLookup = holding.HeldCount;
        }));
        host.Loop.Enqueue(new LoggingEntry("queued before", _log));

        host.Dispatcher.RunNext();
        host.Sink.TakeEnd();

        Assert.True(host.Loop.IsFaulted);
        Assert.Equal(1, queuedAfterLookup);
        Assert.Equal(0, heldAfterLookup);
        Assert.Equal(["faults", "queued before", "delivered"], _log);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(0, host.Sink.EndsLeft);
    }

    // A bound source's operation looks for the end when it checks its thread, before the app's code it calls. A worker
    // that stops the loop inside that code, here a value's equality that finds the value unchanged, is not seen when the
    // set returns, and is seen at the thread's next check, here a lookup of its loop.
    [Fact]
    public void A_worker_that_stops_the_loop_inside_a_values_equality_during_a_bound_set_is_seen_at_the_next_check()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var source = new StateSource<Comparing>(new Comparing(1, host.StopOnAWorker));
        var observer = new RecordingObserver<Comparing>();
        using var subscription = source.Subscribe(observer);
        Assert.Equal(0, host.Dispatcher.PostedCount);

        source.Set(new Comparing(1));

        // The worker stopped the loop inside the comparison. The set had checked its thread before it, and returned at
        // the equal value, queuing nothing, with what the loop holds still there.
        Assert.True(host.Loop.IsStopped);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(1, holding.HeldCount);
        Assert.Same(host.Loop, OahuLoop.ForCurrentThread);
        Assert.Equal(0, holding.HeldCount);
        Assert.Single(observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    // When a run ends, the work that waited for it is posted again, one action at a time. A worker that stops the loop
    // while the dispatcher takes one of them leaves Post to find the loop ended as it returns: the rest are dropped
    // there and never posted, and what was posted drops itself when it runs.
    [Fact]
    public void A_worker_that_stops_the_loop_while_waiting_work_is_posted_again_stops_the_posting_and_none_of_it_runs()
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
                host.StopOnAWorker();
            };
        }));
        host.Loop.Post(() => _log.Add("w1"));
        host.Loop.Post(() => _log.Add("w2"));

        host.Dispatcher.RunNext();

        // w1 was posted again; w2 never was. Nothing threw out of TryPost.
        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.True(host.Loop.IsStopped);
        host.Dispatcher.RunPosted();
        Assert.Equal(["entry"], _log);
        Assert.Empty(host.Sink.Faults);
    }

    // Nothing is added to a loop that has ended. Inside a native call, as when the native side edits a value, a loop
    // that has ended is given an action for the end of the delivery, as an exporter gives it for an edit's settlement:
    // it drops the action at once, and drops what else it holds, as a thread that finds its loop ended does. The end
    // of the call then has nothing to run.
    [Theory]
    [InlineData("disposed on its thread")]
    [InlineData("stopped by a worker")]
    [InlineData("faulted")]
    public void An_action_for_the_end_of_a_delivery_given_to_a_loop_that_has_ended_is_dropped_at_once(string ended)
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var dropped = 0;
        host.Loop.EnterNativeCall();
        switch (ended)
        {
            case "disposed on its thread":
                host.Dispose();
                break;
            case "stopped by a worker":
                host.StopOnAWorker();
                break;
            default:
                host.Loop.RaiseFault(new InvalidOperationException("A fault."));
                break;
        }

        host.Loop.WhenDelivered(() => _log.Add("ran"), () => dropped++);
        var droppedAtOnce = dropped;
        var heldAfter = holding.HeldCount;
        host.Loop.ExitNativeCall(drain: false);

        Assert.Equal(1, droppedAtOnce);
        Assert.Equal(0, heldAfter);
        Assert.Equal(1, dropped);
        Assert.Empty(_log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(ended == "faulted" ? 1 : 0, host.Sink.Faults.Count);
    }

    private sealed class DroppingEntry : IOahuLoopEntry
    {
        public int Runs { get; private set; }

        public int Drops { get; private set; }

        public void Run() => Runs++;

        public void Drop() => Drops++;
    }

    // A value whose equality runs the app's code given to it, once.
    private sealed class Comparing(int value, Action? onEquals = null) : IEquatable<Comparing>
    {
        private Action? _onEquals = onEquals;

        public int Value { get; } = value;

        public bool Equals(Comparing? other)
        {
            var onEquals = _onEquals;
            _onEquals = null;
            onEquals?.Invoke();
            return other is not null && other.Value == Value;
        }

        public override bool Equals(object? obj) => Equals(obj as Comparing);

        public override int GetHashCode() => Value;
    }
}

using System.Reflection;
using System.Runtime.CompilerServices;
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
    // that ends the loop while the dispatcher takes that post leaves Post to find the loop ended as it returns, and the
    // occurrences go there, before the thread has run anything posted. Before, Post returned and they stayed.
    [Fact]
    public void A_worker_that_disposes_the_loop_while_the_first_subscription_posts_its_release_leaves_nothing_held_when_Subscribe_returns()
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
            OtherThread.Run(host.Dispose);
        };
        var observer = new RecordingObserver<int>();

        using var subscription = source.Subscribe(observer);

        Assert.Equal(2, pendingInsideTryPost);
        Assert.Equal(0, source.PendingCount);
        Assert.Equal(0, source.HeldCount);
        Assert.False(host.Loop.IsStopped);

        host.Dispatcher.RunPosted();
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

    // The drop also lets the loop go as the thread's loop, as a Dispose on that thread does: a thread that goes on
    // without looking for its loop again keeps nothing of it, its dispatcher or its sinks.
    [Fact]
    public void The_drop_a_worker_posts_leaves_the_thread_holding_nothing_of_the_loop()
    {
        var dispatcher = new FakeDispatcher();
        var (loop, sink) = MadeAndDisposedOnAWorker(dispatcher);

        dispatcher.RunNext();

        Assert.False(IsAliveAfterCollecting(loop));
        Assert.False(IsAliveAfterCollecting(sink));
    }

    // Reached inside a turn, the drop lets the loop go there too, as a Dispose inside the turn does. The rest of the turn
    // goes on as after that Dispose: a post on the thread and a bound source's change fault nothing and run nothing.
    [Fact]
    public void A_drop_that_a_nested_run_loop_reaches_inside_a_turn_lets_the_loop_go_and_the_turn_goes_on_as_after_a_dispose_there()
    {
        var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var registeredAfterPump = (object?)host.Loop;
        host.Loop.Enqueue(new LoggingEntry("first", _log, () =>
        {
            OtherThread.Run(host.Dispose);
            host.Dispatcher.RunPosted();
            registeredAfterPump = Registered();
            host.Loop.Post(() => _log.Add("posted"));
            holding.Publish(2);
            _log.Add("first returns");
        }));

        host.Dispatcher.RunPosted();

        Assert.Null(registeredAfterPump);
        Assert.Equal(["first", "first returns"], _log);
        Assert.Equal(0, holding.HeldCount);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
        using var next = new LoopHarness();
        Assert.Same(next.Loop, Registered());
    }

    // A thread that made another loop before the drop ran keeps that one: the drop lets go only of its own loop.
    [Fact]
    public void A_drop_that_runs_after_the_thread_made_another_loop_leaves_that_loop_the_threads()
    {
        var first = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        OtherThread.Run(first.Dispose);
        using var second = new LoopHarness();

        first.Dispatcher.RunNext();

        Assert.Same(second.Loop, Registered());
        Assert.Same(second.Loop, OahuLoop.ForCurrentThread);
        Assert.Empty(first.Sink.Faults);
        Assert.Empty(second.Sink.Faults);
    }

    // Nothing is added to a loop that has ended, so the thread holds nothing of a loop it has let go. Inside a native
    // call, as when the native side edits a value, a loop a worker disposed is given an action for the end of the
    // delivery, as an exporter gives it for an edit's settlement: it drops the action at once, whether the thread has
    // let the loop go by then or not, and drops what else the loop holds, as a thread that finds its loop ended does.
    // The drop the worker posted, and the end of the call, find nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_action_for_the_end_of_a_delivery_given_to_a_loop_that_has_ended_is_dropped_at_once(bool letGo)
    {
        var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var dropped = 0;
        host.Loop.EnterNativeCall();
        OtherThread.Run(host.Dispose);
        if (letGo)
            Assert.Null(OahuLoop.ForCurrentThread);
        var registeredBefore = Registered();
        var heldBefore = holding.HeldCount;

        host.Loop.WhenDelivered(() => _log.Add("ran"), () => dropped++);
        var droppedAtOnce = dropped;
        var heldAfter = holding.HeldCount;
        host.Dispatcher.RunNext();
        host.Loop.ExitNativeCall(drain: false);

        Assert.Equal(letGo ? null : host.Loop, registeredBefore);
        Assert.Equal(letGo ? 0 : 1, heldBefore);
        Assert.Equal(0, heldAfter);
        Assert.Equal(1, droppedAtOnce);
        Assert.Equal(1, dropped);
        Assert.Empty(_log);
        Assert.Null(Registered());
        Assert.Equal(0, host.Dispatcher.PostedCount);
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

    // A lookup of the thread's loop after a worker disposed it, before the drop the worker posted has run, finds no
    // loop, and drops what the loop holds as it clears the thread's registration.
    [Fact]
    public void A_lookup_of_the_threads_loop_after_a_worker_disposed_it_and_before_its_drop_runs_drops_what_the_loop_holds()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var entry = new DroppingEntry();
        host.Loop.Enqueue(entry);

        OtherThread.Run(host.Dispose);

        Assert.Equal(2, host.Dispatcher.PostedCount);
        Assert.Equal(1, holding.HeldCount);
        Assert.Equal(1, host.Loop.QueuedCount);

        Assert.Null(OahuLoop.ForCurrentThread);

        Assert.Equal(0, holding.HeldCount);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(1, entry.Drops);

        host.Dispatcher.RunPosted();
        Assert.Equal(0, entry.Runs);
        Assert.Equal(1, entry.Drops);
        Assert.Empty(host.Sink.Faults);
    }

    // A bound source's operation looks for the end when it checks its thread, before the app's code it calls. A worker
    // that ends the loop inside that code, here a value's equality that finds the value unchanged, is not seen when the
    // set returns, and is seen when the drop it posted runs.
    [Fact]
    public void A_worker_that_ends_the_loop_inside_a_values_equality_during_a_bound_set_is_seen_when_its_drop_runs()
    {
        using var host = new LoopHarness();
        var holding = new EventSource<int>(hold: 1);
        holding.Publish(1);
        var source = new StateSource<Comparing>(new Comparing(1, () => OtherThread.Run(host.Dispose)));
        var observer = new RecordingObserver<Comparing>();
        using var subscription = source.Subscribe(observer);
        Assert.Equal(0, host.Dispatcher.PostedCount);

        source.Set(new Comparing(1));

        // The worker disposed the loop inside the comparison, and posted its drop. The set had checked its thread before
        // it, and returned at the equal value, queuing nothing, with what the loop holds still there.
        Assert.False(host.Loop.TakesWork);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.Equal(1, holding.HeldCount);
        host.Dispatcher.RunPosted();
        Assert.Equal(0, holding.HeldCount);
        Assert.Single(observer.Values);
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

    // The first subscription posts the source's release. A dispatcher that runs older work inside that TryPost, here the
    // drop a worker's Dispose posted, breaks the rule for all posted work: it is the same fault, whose report drops what
    // the loop holds there, and the source then holds and delivers nothing.
    [Fact]
    public void A_drop_the_dispatcher_runs_inside_the_first_subscriptions_TryPost_is_the_fault_of_posted_work_run_there_and_drops_it_all()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>(hold: 2);
        source.Publish(1);
        source.Publish(2);
        var pendingAfterDrop = -1;
        var faultsAfterDrop = -1;
        host.Dispatcher.BeforePost = () =>
        {
            host.Dispatcher.BeforePost = null;
            OtherThread.Run(host.Dispose);
            host.Dispatcher.RunNext();
            pendingAfterDrop = source.PendingCount;
            faultsAfterDrop = host.Sink.Faults.Count;
        };
        var observer = new RecordingObserver<int>();

        using var subscription = source.Subscribe(observer);

        // The fault was raised and the occurrences dropped there, inside TryPost, and nothing threw out of it to look
        // like a refusal.
        Assert.Equal(1, faultsAfterDrop);
        Assert.Equal(0, pendingAfterDrop);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("before IOahuDispatcher.TryPost returned", fault.Message, StringComparison.Ordinal);
        Assert.True(host.Loop.IsFaulted);
        Assert.Equal(0, host.Dispatcher.Refusals);
        Assert.False(host.Loop.IsStopped);
        Assert.Equal(0, source.PendingCount);
        Assert.Equal(0, source.HeldCount);
        host.Dispatcher.RunPosted();
        Assert.Empty(observer.Values);
        Assert.Single(host.Sink.Faults);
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

    // When a run ends, the work that waited for it is posted again, one action at a time. A worker that ends the loop
    // while the dispatcher takes one of them leaves Post to find the loop ended as it returns: the rest are dropped
    // there and never posted, and what was posted drops itself when it runs.
    [Fact]
    public void A_worker_that_ends_the_loop_while_waiting_work_is_posted_again_stops_the_posting_and_none_of_it_runs()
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
            };
        }));
        host.Loop.Post(() => _log.Add("w1"));
        host.Loop.Post(() => _log.Add("w2"));

        host.Dispatcher.RunNext();

        // w1 was posted again, and the worker's drop after it; w2 never was. Nothing threw out of TryPost.
        Assert.Equal(2, host.Dispatcher.PostedCount);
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

    // The thread's registration, read as it is, without the lookup that would clear one that is disposed.
    private static OahuLoop? Registered() =>
        (OahuLoop?)typeof(OahuLoop).GetField("t_current", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null);

    // A loop made on this thread with its own sinks, and disposed on another thread, so that only the thread and the
    // drop posted to the dispatcher still refer to it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Loop, WeakReference Sink) MadeAndDisposedOnAWorker(FakeDispatcher dispatcher)
    {
        var sink = new RecordingFaultSink();
        var loop = new OahuLoop(dispatcher, sink, new RecordingFailureSink());
        OtherThread.Run(loop.Dispose);
        return (new WeakReference(loop), new WeakReference(sink));
    }

    private static bool IsAliveAfterCollecting(WeakReference reference)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return reference.IsAlive;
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

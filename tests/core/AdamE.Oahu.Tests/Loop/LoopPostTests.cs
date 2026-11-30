using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

/// <summary>Work posted to the loop's thread from any thread, outside delivery turns.</summary>
public sealed class LoopPostTests
{
    private readonly List<string> _log = [];

    public enum Ending
    {
        Disposed,
        Stopped,
        Faulted,
    }

    [Fact]
    public void Work_posted_on_the_loops_thread_runs_later_never_during_the_post_or_a_drain()
    {
        using var host = new LoopHarness();

        host.Loop.Post(() => _log.Add("posted"));
        host.Loop.Drain();

        Assert.Empty(_log);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal(["posted"], _log);
    }

    [Fact]
    public void Work_posted_from_another_thread_runs_on_the_loops_thread()
    {
        using var host = new LoopHarness();
        var ranOn = 0;

        OtherThread.Run(() => host.Loop.Post(() => ranOn = Environment.CurrentManagedThreadId));

        Assert.Equal(0, ranOn);
        host.Dispatcher.RunPosted();
        Assert.Equal(Environment.CurrentManagedThreadId, ranOn);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Work_posted_from_another_thread_may_run_before_that_threads_TryPost_returns()
    {
        using var host = new LoopHarness();
        using var queued = new ManualResetEventSlim();
        using var ran = new ManualResetEventSlim();
        host.Dispatcher.AfterQueued = () =>
        {
            queued.Set();
            ran.Wait(TimeSpan.FromSeconds(30));
        };

        var poster = new Thread(() => host.Loop.Post(() => _log.Add("posted")));
        poster.Start();
        Assert.True(queued.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        host.Dispatcher.AfterQueued = null;
        host.Dispatcher.RunNext();
        ran.Set();
        poster.Join();

        Assert.Equal(["posted"], _log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Work_posted_from_one_thread_runs_in_the_order_posted()
    {
        using var host = new LoopHarness();

        OtherThread.Run(() =>
        {
            host.Loop.Post(() => _log.Add("a"));
            host.Loop.Post(() => _log.Add("b"));
        });
        host.Loop.Post(() => _log.Add("c"));
        host.Loop.Post(() => _log.Add("d"));
        host.Dispatcher.RunPosted();

        Assert.Equal(["a", "b", "c", "d"], _log);
    }

    [Fact]
    public void Work_posted_from_many_threads_at_once_runs_once_each_on_the_loops_thread()
    {
        const int threads = 8;
        const int posts = 200;
        using var host = new LoopHarness();
        var runs = new int[threads * posts];
        var offThread = 0;
        using var start = new Barrier(threads);

        var posters = Enumerable.Range(0, threads).Select(thread => new Thread(() =>
        {
            start.SignalAndWait();
            for (var post = 0; post < posts; post++)
            {
                var index = thread * posts + post;
                host.Loop.Post(() =>
                {
                    if (!host.Loop.IsOnThread)
                        offThread++;
                    runs[index]++;
                });
            }
        })).ToList();
        posters.ForEach(poster => poster.Start());
        posters.ForEach(poster => poster.Join());
        host.Dispatcher.RunPosted();

        Assert.All(runs, count => Assert.Equal(1, count));
        Assert.Equal(0, offThread);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_refused_post_stops_the_loop_throws_nothing_and_the_action_never_runs(
        bool dispatcherThrows, bool fromAnotherThread)
    {
        using var host = new LoopHarness();
        host.Dispatcher.Mode = dispatcherThrows ? PostMode.Throws : PostMode.Refuses;

        var thrown = fromAnotherThread
            ? OtherThread.Catch(() => host.Loop.Post(() => _log.Add("posted")))
            : Record.Exception(() => host.Loop.Post(() => _log.Add("posted")));

        Assert.Null(thrown);
        Assert.True(host.Loop.IsStopped);
        Assert.False(host.Loop.IsFaulted);
        Assert.Empty(host.Sink.Faults);
        Assert.Empty(host.LastResorts);
        Assert.Empty(host.FailFasts);
        Assert.Equal(1, host.Dispatcher.Refusals);

        host.Dispatcher.Mode = PostMode.Queues;
        host.Dispatcher.RunPosted();
        Assert.Empty(_log);
    }

    [Fact]
    public void A_refused_post_drops_the_queue_and_the_pending_turn_runs_nothing()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log));

        host.Dispatcher.Mode = PostMode.Refuses;
        OtherThread.Run(() => host.Loop.Post(() => _log.Add("posted")));
        host.Dispatcher.Mode = PostMode.Queues;
        host.Dispatcher.RunPosted();

        Assert.Empty(_log);
        Assert.True(host.Loop.IsStopped);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_post_refused_during_a_turn_stops_it_after_the_entry_that_is_running()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Dispatcher.Mode = PostMode.Refuses;
            host.Loop.Post(() => _log.Add("posted"));
        }));
        host.Loop.Enqueue(new LoggingEntry("b", _log));

        host.Dispatcher.RunNext();

        Assert.Equal(["a"], _log);
        Assert.True(host.Loop.IsStopped);
        Assert.False(host.Loop.IsTurnRunning);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Posting_to_a_stopped_loop_does_nothing()
    {
        using var host = new LoopHarness();
        host.Dispatcher.Mode = PostMode.Refuses;
        host.Loop.Enqueue(new LoggingEntry("a", _log));
        host.Dispatcher.Mode = PostMode.Queues;

        host.Loop.Post(() => _log.Add("here"));
        OtherThread.Run(() => host.Loop.Post(() => _log.Add("there")));

        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(1, host.Dispatcher.Refusals);
        Assert.Empty(_log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Posting_to_a_faulted_loop_does_nothing()
    {
        using var host = new LoopHarness();
        host.Loop.RaiseFault(new InvalidOperationException("Broken."));

        host.Loop.Post(() => _log.Add("here"));
        OtherThread.Run(() => host.Loop.Post(() => _log.Add("there")));

        // Only the end of the app is posted.
        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext);
        Assert.Empty(_log);
        Assert.Single(host.Sink.Faults);
    }

    [Fact]
    public void Posting_to_a_disposed_loop_does_nothing()
    {
        var host = new LoopHarness();
        host.Dispose();

        host.Loop.Post(() => _log.Add("here"));
        OtherThread.Run(() => host.Loop.Post(() => _log.Add("there")));

        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(_log);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(Ending.Disposed)]
    [InlineData(Ending.Stopped)]
    [InlineData(Ending.Faulted)]
    public void Work_posted_before_the_loop_ends_does_not_run(Ending ending)
    {
        using var host = new LoopHarness();
        host.Loop.Post(() => _log.Add("posted"));

        switch (ending)
        {
            case Ending.Disposed:
                host.Loop.Dispose();
                break;
            case Ending.Stopped:
                host.Dispatcher.Mode = PostMode.Refuses;
                host.Loop.Enqueue(new LoggingEntry("a", _log));
                host.Dispatcher.Mode = PostMode.Queues;
                break;
            case Ending.Faulted:
                OtherThread.Run(() => host.Loop.RaiseFault(new InvalidOperationException("Elsewhere.")));
                break;
        }

        host.Dispatcher.RunNext();

        Assert.Empty(_log);
        Assert.Equal(ending == Ending.Faulted ? 1 : 0, host.Sink.Faults.Count);
    }

    [Fact]
    public void An_action_that_throws_is_a_fault_reported_with_that_exception()
    {
        using var host = new LoopHarness();
        var fault = new InvalidOperationException("The posted work broke.");
        host.Loop.Post(() => throw fault);
        host.Loop.Post(() => _log.Add("after"));

        var escaped = Record.Exception(host.Dispatcher.RunNext);

        Assert.Null(escaped);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.Equal(Environment.CurrentManagedThreadId, host.Sink.ThreadOf(fault));
        Assert.True(host.Loop.IsFaulted);

        // The faulted loop does not run the work posted after it; then the end of the app throws.
        host.Dispatcher.RunNext();
        Assert.Empty(_log);
        var end = Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext);
        Assert.Same(fault, end.InnerException);
    }

    [Fact]
    public void The_end_of_the_app_run_by_a_nested_run_loop_in_posted_work_goes_out_and_is_not_a_second_fault()
    {
        using var host = new LoopHarness();
        var fault = new InvalidOperationException("Broken.");
        host.Loop.Post(() =>
        {
            host.Loop.RaiseFault(fault);
            host.Dispatcher.RunPosted();
        });

        var end = Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext);

        Assert.Same(fault, end.InnerException);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void Posted_work_can_queue_an_entry_and_run_a_turn()
    {
        using var host = new LoopHarness();
        host.Loop.Post(() =>
        {
            host.Loop.Enqueue(new LoggingEntry("drained", _log));
            host.Loop.Drain();
            host.Loop.Enqueue(new LoggingEntry("posted turn", _log));
            _log.Add("work done");
        });

        host.Dispatcher.RunNext();
        Assert.Equal(["drained", "work done"], _log);

        host.Dispatcher.RunPosted();
        Assert.Equal(["drained", "work done", "posted turn"], _log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Work_posted_during_a_turn_runs_after_the_turn_has_emptied_the_queue()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Enqueue(new LoggingEntry("queued before the post", _log));
            host.Loop.Post(() => _log.Add("posted"));
            host.Loop.Enqueue(new LoggingEntry("queued after the post", _log));
        }));

        host.Dispatcher.RunNext();
        Assert.Equal(["a", "queued before the post", "queued after the post"], _log);

        host.Dispatcher.RunPosted();
        Assert.Equal(["a", "queued before the post", "queued after the post", "posted"], _log);
    }

    [Fact]
    public void Entries_queued_before_a_post_on_the_loops_thread_are_delivered_before_the_work_runs()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("before", _log));
        host.Loop.Post(() => _log.Add("posted"));

        // The turn already pending takes this entry too, so it is delivered before the work runs as well.
        host.Loop.Enqueue(new LoggingEntry("after, with a turn pending", _log));
        host.Dispatcher.RunPosted();

        Assert.Equal(["before", "after, with a turn pending", "posted"], _log);
    }

    [Fact]
    public void A_dispatcher_that_runs_posted_work_inside_TryPost_is_a_fault_and_the_work_does_not_run()
    {
        using var host = new LoopHarness();
        host.Dispatcher.Mode = PostMode.RunsInline;

        var thrown = Record.Exception(() => host.Loop.Post(() => _log.Add("posted")));

        Assert.Null(thrown);
        Assert.Empty(_log);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("before IOahuDispatcher.TryPost returned", fault.Message);
        Assert.Contains("MainThread.BeginInvokeOnMainThread", fault.Message);
        Assert.Contains(nameof(FakeDispatcher.TryPost), fault.StackTrace);
        Assert.True(host.Loop.IsFaulted);
    }

    [Fact]
    public void Posted_work_run_off_the_loops_thread_is_a_fault_and_does_not_run()
    {
        using var host = new LoopHarness();
        host.Loop.Post(() => _log.Add("posted"));

        OtherThread.Run(host.Dispatcher.RunNext);

        Assert.Empty(_log);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("off the loop's thread", fault.Message);
        Assert.Same(fault, Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext).InnerException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Work_a_nested_run_loop_runs_during_a_turn_is_held_until_the_turn_has_emptied_the_queue(bool drained)
    {
        // A nested run loop, such as a modal pumped from an entry, runs the posted work inside the turn.
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Enqueue(new LoggingEntry("b", _log));
            host.Loop.Post(() =>
            {
                _log.Add("posted");
                Assert.False(host.Loop.IsTurnRunning);
            });
            host.Dispatcher.RunPosted();
            _log.Add("pump returned");
        }));

        if (drained)
            host.Loop.Drain();
        else
            host.Dispatcher.RunNext();

        // Held work runs as the turn ends, before the call that ran the turn returns.
        Assert.Equal(["a", "pump returned", "b", "posted"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Held_work_runs_in_the_order_posted_and_what_it_posts_or_queues_runs_later()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() =>
            {
                _log.Add("first");
                host.Loop.Enqueue(new LoggingEntry("queued by the first", _log));
                host.Loop.Post(() => _log.Add("posted by the first"));
            });
            host.Loop.Post(() => _log.Add("second"));
            host.Dispatcher.RunPosted();
        }));

        host.Dispatcher.RunNext();
        Assert.Equal(["a", "first", "second"], _log);

        host.Dispatcher.RunPosted();
        Assert.Equal(["a", "first", "second", "queued by the first", "posted by the first"], _log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Held_work_can_run_a_turn_and_work_held_in_that_turn_runs_after_the_rest_of_the_held_work()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() =>
            {
                _log.Add("first");
                host.Loop.Enqueue(new LoggingEntry("drained", _log, () =>
                {
                    host.Loop.Post(() => _log.Add("held in the drain"));
                    host.Dispatcher.RunPosted();
                }));
                host.Loop.Drain();
                _log.Add("drain returned");
            });
            host.Loop.Post(() => _log.Add("second"));
            host.Dispatcher.RunPosted();
        }));

        host.Dispatcher.RunNext();

        Assert.Equal(["a", "first", "drained", "drain returned", "second", "held in the drain"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Work_a_nested_run_loop_in_held_work_runs_is_held_behind_the_rest_of_the_held_work()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() =>
            {
                _log.Add("first");
                host.Dispatcher.RunPosted();
                _log.Add("pump returned");
            });
            host.Loop.Post(() => _log.Add("second"));
            host.Dispatcher.RunPosted();
            host.Loop.Post(() => _log.Add("third"));
        }));

        host.Dispatcher.RunNext();

        Assert.Equal(["a", "first", "pump returned", "second", "third"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_turn_a_nested_run_loop_in_held_work_runs_waits_for_the_rest_of_the_held_work()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() =>
            {
                _log.Add("first");
                host.Loop.Enqueue(new LoggingEntry("queued by the first", _log));
                host.Dispatcher.RunPosted();
                _log.Add("pump returned");
            });
            host.Loop.Post(() => _log.Add("second"));
            host.Dispatcher.RunPosted();
        }));

        host.Dispatcher.RunNext();

        // The turn that delivers the entry still runs, in its place after the held work, so nothing is lost.
        Assert.Equal(["a", "first", "pump returned", "second", "queued by the first"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Turns_and_work_a_nested_run_loop_in_held_work_runs_keep_the_order_they_were_posted_in()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() =>
            {
                _log.Add("first");
                host.Loop.Enqueue(new LoggingEntry("queued by the first", _log));
                host.Loop.Post(() => _log.Add("posted by the first"));
                host.Dispatcher.RunPosted();
                host.Loop.Enqueue(new LoggingEntry("queued after the pump", _log));
            });
            host.Loop.Post(() => _log.Add("second"));
            host.Dispatcher.RunPosted();
        }));

        host.Dispatcher.RunNext();

        // The entry queued before the post is delivered before the posted work runs, as outside a nested run loop.
        // The one queued after the pump joins the queue of the turn still to run, which delivers it.
        Assert.Equal(
            ["a", "first", "second", "queued by the first", "queued after the pump", "posted by the first"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Held_work_that_drains_delivers_inside_itself_and_work_run_during_that_drain_waits_its_turn()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() =>
            {
                _log.Add("first");
                host.Loop.Enqueue(new LoggingEntry("drained", _log, () =>
                {
                    // Runs the turn the queue posted, which finds this drain running, and the work, which is held.
                    host.Loop.Post(() => _log.Add("posted in the drain"));
                    host.Dispatcher.RunPosted();
                }));
                host.Loop.Drain();
                _log.Add("drain returned");
            });
            host.Loop.Post(() => _log.Add("second"));
            host.Dispatcher.RunPosted();
        }));

        host.Dispatcher.RunNext();

        Assert.Equal(["a", "first", "drained", "drain returned", "second", "posted in the drain"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Held_work_that_queues_while_a_turn_waits_behind_it_joins_that_turn()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() =>
            {
                host.Loop.Enqueue(new LoggingEntry("queued by the first", _log));
                host.Dispatcher.RunPosted();
            });
            host.Loop.Post(() =>
            {
                // The turn the nested run loop ran is still to run, so no other turn is posted.
                host.Loop.Enqueue(new LoggingEntry("queued by the second", _log));
                Assert.Equal(0, host.Dispatcher.PostedCount);
            });
            host.Dispatcher.RunPosted();
        }));

        host.Dispatcher.RunNext();

        Assert.Equal(["a", "queued by the first", "queued by the second"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_held_turn_finds_nothing_to_deliver_once_held_work_ahead_of_it_has_drained()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() =>
            {
                host.Loop.Enqueue(new LoggingEntry("queued by the first", _log));
                host.Dispatcher.RunPosted();
            });
            host.Loop.Post(() =>
            {
                host.Loop.Drain();
                _log.Add("second drained");
            });
            host.Dispatcher.RunPosted();
        }));

        host.Dispatcher.RunNext();
        host.Dispatcher.RunPosted();

        Assert.Equal(["a", "queued by the first", "second drained"], _log);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(Ending.Disposed)]
    [InlineData(Ending.Stopped)]
    [InlineData(Ending.Faulted)]
    public void Work_and_turns_held_behind_held_work_when_the_loop_ends_do_not_run(Ending ending)
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() =>
            {
                _log.Add("first");
                host.Loop.Enqueue(new LoggingEntry("queued by the first", _log));
                host.Loop.Post(() => _log.Add("posted by the first"));
                host.Dispatcher.RunPosted();
                switch (ending)
                {
                    case Ending.Disposed:
                        host.Loop.Dispose();
                        break;
                    case Ending.Stopped:
                        host.Dispatcher.Mode = PostMode.Refuses;
                        host.Loop.Post(() => _log.Add("refused"));
                        host.Dispatcher.Mode = PostMode.Queues;
                        break;
                    case Ending.Faulted:
                        OtherThread.Run(() => host.Loop.RaiseFault(new InvalidOperationException("Elsewhere.")));
                        break;
                }
            });
            host.Loop.Post(() => _log.Add("second"));
            host.Dispatcher.RunPosted();
        }));

        host.Dispatcher.RunNext();

        Assert.Equal(["a", "first"], _log);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.False(host.Loop.IsTurnRunning);
        Assert.Equal(ending == Ending.Faulted ? 1 : 0, host.Sink.Faults.Count);
    }

    [Fact]
    public void Held_work_that_throws_is_a_fault_and_the_work_held_after_it_does_not_run()
    {
        using var host = new LoopHarness();
        var fault = new InvalidOperationException("The held work broke.");
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() => throw fault);
            host.Loop.Post(() => _log.Add("after"));
            host.Dispatcher.RunPosted();
        }));

        var escaped = Record.Exception(host.Dispatcher.RunNext);

        Assert.Null(escaped);
        Assert.Equal(["a"], _log);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.True(host.Loop.IsFaulted);
        Assert.Same(fault, Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext).InnerException);
    }

    [Theory]
    [InlineData(Ending.Disposed)]
    [InlineData(Ending.Stopped)]
    [InlineData(Ending.Faulted)]
    public void Work_held_when_the_loop_ends_does_not_run(Ending ending)
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() => _log.Add("posted"));
            host.Dispatcher.RunNext();
            switch (ending)
            {
                case Ending.Disposed:
                    host.Loop.Dispose();
                    break;
                case Ending.Stopped:
                    host.Dispatcher.Mode = PostMode.Refuses;
                    host.Loop.Post(() => _log.Add("refused"));
                    host.Dispatcher.Mode = PostMode.Queues;
                    break;
                case Ending.Faulted:
                    OtherThread.Run(() => host.Loop.RaiseFault(new InvalidOperationException("Elsewhere.")));
                    break;
            }
        }));

        host.Dispatcher.RunNext();

        Assert.Equal(["a"], _log);
        Assert.False(host.Loop.IsTurnRunning);
        Assert.Equal(ending == Ending.Faulted ? 1 : 0, host.Sink.Faults.Count);
    }

    [Fact]
    public void The_end_of_the_app_run_by_a_nested_run_loop_during_a_turn_is_not_held_and_goes_out_of_the_turn()
    {
        using var host = new LoopHarness();
        var fault = new InvalidOperationException("Broken.");
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() => _log.Add("posted"));
            host.Dispatcher.RunNext();
            host.Loop.RaiseFault(fault);
            host.Dispatcher.RunPosted();
            _log.Add("pump returned");
        }));
        host.Loop.Enqueue(new LoggingEntry("b", _log));

        var end = Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext);

        Assert.Same(fault, end.InnerException);
        Assert.Contains(nameof(FakeDispatcher.RunPosted), end.StackTrace);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.Equal(["a"], _log);
        Assert.False(host.Loop.IsTurnRunning);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_loop_stopped_by_a_refused_post_drops_its_queue_when_the_next_entry_is_queued()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log));
        host.Dispatcher.Mode = PostMode.Refuses;
        host.Loop.Post(() => _log.Add("refused"));
        host.Dispatcher.Mode = PostMode.Queues;
        Assert.True(host.Loop.IsStopped);

        // The turn posted for "a" has not run, and never does here.
        host.Loop.Enqueue(new LoggingEntry("b", _log));

        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Empty(_log);
    }

    [Fact]
    public void Posting_needs_an_action()
    {
        using var host = new LoopHarness();

        Assert.Throws<ArgumentNullException>("action", () => host.Loop.Post(null!));
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }
}

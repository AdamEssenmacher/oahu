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
        Assert.Empty(host.Sink.Ends);
        Assert.Empty(host.FailFasts);
        Assert.Equal(1, host.Dispatcher.Refusals);

        host.Dispatcher.Mode = PostMode.Queues;
        host.Dispatcher.RunPosted();
        Assert.Empty(_log);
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

    [Theory]
    [InlineData(Ending.Disposed)]
    [InlineData(Ending.Stopped)]
    [InlineData(Ending.Faulted)]
    public void Posting_to_a_loop_that_has_ended_does_nothing(Ending ending)
    {
        using var host = new LoopHarness();
        End(host, ending);
        var posted = host.Dispatcher.PostedCount;

        host.Loop.Post(() => _log.Add("here"));
        OtherThread.Run(() => host.Loop.Post(() => _log.Add("there")));

        Assert.Equal(posted, host.Dispatcher.PostedCount);
        Assert.Empty(_log);
    }

    [Theory]
    [InlineData(Ending.Disposed)]
    [InlineData(Ending.Stopped)]
    [InlineData(Ending.Faulted)]
    public void Work_posted_before_the_loop_ends_does_not_run(Ending ending)
    {
        using var host = new LoopHarness();
        host.Loop.Post(() => _log.Add("posted"));
        End(host, ending);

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

        // The faulted loop does not run the work posted after it.
        host.Dispatcher.RunNext();
        Assert.Empty(_log);
        var end = host.Sink.TakeEnd();
        Assert.Same(fault, end.InnerException);
    }

    [Fact]
    public void A_fault_raised_in_posted_work_that_then_pumps_the_run_loop_unwinds_nothing()
    {
        using var host = new LoopHarness();
        var fault = new InvalidOperationException("Broken.");
        host.Loop.Post(() =>
        {
            host.Loop.RaiseFault(fault);
            host.Dispatcher.RunPosted();
            _log.Add("pump returned");
        });

        host.Dispatcher.RunNext();

        Assert.Same(fault, host.Sink.TakeEnd().InnerException);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.Equal(["pump returned"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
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
        Assert.Same(fault, host.Sink.TakeEnd().InnerException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Work_the_dispatcher_reaches_during_a_run_is_posted_again_and_runs_in_a_later_pass(bool drained)
    {
        // A nested run loop, such as a modal pumped from an entry, reaches the posted work during the run.
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Enqueue(new LoggingEntry("b", _log));
            host.Loop.Post(() => _log.Add("first"));
            host.Loop.Post(() => _log.Add("second"));
            host.Dispatcher.RunPosted();
            host.Loop.Enqueue(new LoggingEntry("c", _log));
            _log.Add("pump returned");
        }));

        if (drained)
            host.Loop.Drain();
        else
            host.Dispatcher.RunNext();

        // Posted work never runs inside a run, a drain included: it is posted again when the run ends.
        Assert.Equal(["a", "pump returned", "b", "c"], _log);
        Assert.Equal(2, host.Dispatcher.PostedCount);

        host.Dispatcher.RunPosted();

        Assert.Equal(["a", "pump returned", "b", "c", "first", "second"], _log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Work_the_dispatcher_reaches_while_other_posted_work_runs_is_posted_again()
    {
        using var host = new LoopHarness();
        host.Loop.Post(() =>
        {
            host.Loop.Post(() => _log.Add("second"));
            host.Dispatcher.RunNext();
            _log.Add("first done");
        });

        host.Dispatcher.RunNext();
        Assert.Equal(["first done"], _log);
        Assert.Equal(1, host.Dispatcher.PostedCount);

        host.Dispatcher.RunNext();
        Assert.Equal(["first done", "second"], _log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Work_posted_again_runs_after_work_posted_in_the_meantime()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() => _log.Add("first"));
            host.Dispatcher.RunNext();
            host.Loop.Post(() => _log.Add("second"));
        }));

        host.Dispatcher.RunPosted();

        // "first" was reached during the run, so it is posted again when the run ends, behind "second".
        Assert.Equal(["a", "second", "first"], _log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_dispatcher_that_refuses_work_posted_again_stops_the_loop()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() => _log.Add("waiting"));
            host.Dispatcher.RunNext();
            host.Dispatcher.Mode = PostMode.Refuses;
        }));

        host.Dispatcher.RunNext();

        Assert.Equal(["a"], _log);
        Assert.True(host.Loop.IsStopped);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Entries_queued_by_posted_work_are_delivered_in_its_own_run()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() =>
            {
                _log.Add("first");
                host.Loop.Enqueue(new LoggingEntry("queued by the first", _log));
            });
            host.Loop.Post(() => _log.Add("second"));
            host.Dispatcher.RunPosted();
        }));

        host.Dispatcher.RunNext();
        Assert.Equal(["a"], _log);

        // Each piece of work is a run of its own, and the entries it queues are delivered in that run.
        host.Dispatcher.RunNext();
        Assert.Equal(["a", "first", "queued by the first"], _log);

        host.Dispatcher.RunNext();
        Assert.Equal(["a", "first", "queued by the first", "second"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_turn_or_a_drain_asked_for_during_a_run_does_nothing_more()
    {
        using var host = new LoopHarness();
        host.Loop.Post(() =>
        {
            host.Loop.Enqueue(new LoggingEntry("b", _log));
            host.Loop.Drain();
            host.Dispatcher.RunPosted();
            _log.Add("work done");
        });
        host.Loop.Enqueue(new LoggingEntry("a", _log));

        // Inside the work, the drain and the posted turn, which the nested run loop runs, deliver nothing: the work's
        // run delivers the entries after the work.
        host.Dispatcher.RunNext();

        Assert.Equal(["work done", "a", "b"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(Ending.Disposed)]
    [InlineData(Ending.Stopped)]
    [InlineData(Ending.Faulted)]
    public void Waiting_work_does_not_run_when_the_loop_ends_during_the_run(Ending ending)
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() => _log.Add("waiting"));
            host.Dispatcher.RunNext();
            End(host, ending);
        }));

        host.Dispatcher.RunNext();

        Assert.Equal(["a"], _log);
        Assert.False(host.Loop.IsTurnRunning);
        Assert.Equal(ending == Ending.Faulted ? 1 : 0, host.Sink.Faults.Count);
    }

    [Fact]
    public void A_fault_raised_in_an_entry_that_then_pumps_the_run_loop_unwinds_nothing_and_waiting_work_is_dropped()
    {
        using var host = new LoopHarness();
        var fault = new InvalidOperationException("Broken.");
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Post(() => _log.Add("waiting"));
            host.Dispatcher.RunNext();
            host.Loop.RaiseFault(fault);
            host.Dispatcher.RunPosted();
            _log.Add("pump returned");
        }));
        host.Loop.Enqueue(new LoggingEntry("b", _log));

        host.Dispatcher.RunNext();

        // The entry goes on after the fault, and so does the turn, with the entries already queued. The work that
        // waited for the run to end is dropped: the loop is faulted.
        Assert.Same(fault, host.Sink.TakeEnd().InnerException);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.Equal(["a", "pump returned", "b"], _log);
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

    private void End(LoopHarness host, Ending ending)
    {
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
    }
}

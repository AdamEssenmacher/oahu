using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Sources;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

/// <summary>
/// On the loop's thread, the dispatcher's TryPost only queues: a run of the loop's that starts inside it is a fault and
/// does not run there. What a worker posts may run on the loop's thread while the worker is still inside TryPost.
/// </summary>
public sealed class LoopTryPostTests
{
    private const string TurnInside = "The dispatcher ran an Oahu delivery turn before IOahuDispatcher.TryPost returned.";
    private const string WorkInside = "The dispatcher ran work posted to an Oahu loop before IOahuDispatcher.TryPost returned.";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly List<string> _log = [];

    [Theory]
    [InlineData("waits in its run loop")]
    [InlineData("runs a turn")]
    [InlineData("runs posted work")]
    [InlineData("runs value code")]
    [InlineData("is inside a native call")]
    public void Work_a_worker_posts_reaches_the_loops_thread_while_the_worker_is_inside_TryPost_and_is_no_fault(string loopThread)
    {
        using var host = new LoopHarness();
        using var queued = new ManualResetEventSlim();
        using var ran = new ManualResetEventSlim();
        var workerInside = 0;
        var insideWhenRan = -1;
        var ranOn = 0;
        var runs = 0;
        var waitedInVain = false;

        // The worker's TryPost queues the action, then does not return until the loop's thread has run it.
        host.Dispatcher.AfterQueue = () =>
        {
            if (host.Dispatcher.IsOnThread)
                return;

            Volatile.Write(ref workerInside, 1);
            queued.Set();
            waitedInVain = !ran.Wait(Timeout);
            Volatile.Write(ref workerInside, 0);
        };

        // On the loop's thread, the first posted action is the worker's, except where posted work of the loop's own
        // runs first, to reach it.
        void Pump() => host.Dispatcher.RunNext();
        if (loopThread == "runs posted work")
            host.Loop.Post(Pump);

        Exception? workerThrew = null;
        var worker = new Thread(() =>
        {
            try
            {
                host.Loop.Post(() =>
                {
                    insideWhenRan = Volatile.Read(ref workerInside);
                    ranOn = Environment.CurrentManagedThreadId;
                    runs++;
                    ran.Set();
                });
            }
            catch (Exception exception)
            {
                workerThrew = exception;
            }
        });
        worker.Start();
        Assert.True(queued.Wait(Timeout, TestContext.Current.CancellationToken), "The worker's post was not queued.");

        switch (loopThread)
        {
            case "waits in its run loop":
                // The loop's thread runs the work now, inside no run, while the worker is inside TryPost.
                Pump();
                break;
            case "runs a turn":
                host.Loop.Enqueue(new LoggingEntry("pumps", _log, Pump));
                host.Loop.Drain();
                break;
            case "runs posted work":
                Pump();
                break;
            case "runs value code":
                host.Loop.EnterNativeCall();
                using (host.Loop.EnterValueCode())
                    Pump();
                host.Loop.ExitNativeCall(drain: false);
                break;
            default:
                host.Loop.EnterNativeCall();
                Pump();
                host.Loop.ExitNativeCall(drain: false);
                break;
        }

        // Where the loop's thread was in a run, the work waited and was posted again: it runs in a later pass.
        host.Dispatcher.RunPosted();
        Assert.True(worker.Join(Timeout), "The worker's TryPost did not return.");

        Assert.Null(workerThrew);
        Assert.False(waitedInVain, "The loop's thread did not run the work while the worker waited.");
        Assert.Equal(1, runs);
        Assert.Equal(1, insideWhenRan);
        Assert.Equal(Environment.CurrentManagedThreadId, ranOn);
        Assert.Empty(host.Sink.Faults);
        Assert.False(host.Loop.IsFaulted);
    }

    [Theory]
    [InlineData("a turn", "work")]
    [InlineData("work", "a turn")]
    [InlineData("work", "other work")]
    [InlineData("work a worker posted", "work")]
    public void An_older_run_the_dispatcher_runs_inside_the_TryPost_of_a_newer_post_is_a_fault_and_runs_nothing(
        string older,
        string newer)
    {
        using var host = new LoopHarness();
        switch (older)
        {
            case "a turn":
                host.Loop.Enqueue(new LoggingEntry("older", _log));
                break;
            case "work":
                host.Loop.Post(() => _log.Add("older"));
                break;
            default:
                OtherThread.Run(() => host.Loop.Post(() => _log.Add("older")));
                break;
        }

        // The dispatcher runs what it queued before as the loop's thread posts the newer run.
        host.Dispatcher.BeforePost = () =>
        {
            host.Dispatcher.BeforePost = null;
            host.Dispatcher.RunNext();
        };
        var thrown = Record.Exception(() =>
        {
            if (newer == "a turn")
                host.Loop.Enqueue(new LoggingEntry("newer", _log));
            else
                host.Loop.Post(() => _log.Add("newer"));
        });

        // The fault is the one the older run would raise if it were the one posted, and nothing is thrown to the
        // caller. The faulted loop runs neither, and has dropped what was queued.
        Assert.Null(thrown);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith(older == "a turn" ? TurnInside : WorkInside, fault.Message);
        Assert.True(host.Loop.IsFaulted);
        Assert.Equal(0, host.Loop.QueuedCount);
        host.Dispatcher.RunPosted();
        Assert.Empty(_log);
        Assert.Single(host.Sink.Faults);
    }

    [Fact]
    public void A_post_made_inside_TryPost_leaves_the_loops_thread_inside_the_outer_TryPost_when_it_returns()
    {
        using var host = new LoopHarness();
        host.Loop.Post(() => _log.Add("older"));
        host.Dispatcher.BeforePost = () =>
        {
            host.Dispatcher.BeforePost = null;

            // A post inside the post: it returns, and the outer TryPost has not.
            host.Loop.Post(() => _log.Add("inner"));
            host.Dispatcher.RunNext();
        };

        host.Loop.Post(() => _log.Add("outer"));

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith(WorkInside, fault.Message);
        host.Dispatcher.RunPosted();
        Assert.Empty(_log);
    }

    [Fact]
    public void Runs_the_dispatcher_starts_after_TryPost_has_returned_are_no_fault()
    {
        using var host = new LoopHarness();
        host.Dispatcher.BeforePost = () =>
        {
            host.Dispatcher.BeforePost = null;
            host.Loop.Post(() => _log.Add("inner"));
        };

        host.Loop.Post(() => _log.Add("outer"));
        host.Loop.Enqueue(new LoggingEntry("entry", _log));
        host.Dispatcher.RunPosted();

        // Posted work delivers in its own run what is queued, so the entry goes with the first.
        Assert.Equal(["inner", "entry", "outer"], _log);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("a turn", nameof(PostMode.Queues))]
    [InlineData("a turn", nameof(PostMode.Refuses))]
    [InlineData("work", nameof(PostMode.Queues))]
    [InlineData("work", nameof(PostMode.Refuses))]
    public void Disposing_the_loop_inside_TryPost_ends_it_and_is_no_fault(string posted, string mode)
    {
        using var host = new LoopHarness();
        host.Dispatcher.Mode = Enum.Parse<PostMode>(mode);
        host.Dispatcher.BeforePost = host.Loop.Dispose;

        var thrown = Record.Exception(() =>
        {
            if (posted == "a turn")
                host.Loop.Enqueue(new LoggingEntry("entry", _log));
            else
                host.Loop.Post(() => _log.Add("work"));
        });

        Assert.Null(thrown);
        Assert.Empty(host.Sink.Faults);
        Assert.Null(OahuLoop.ForCurrentThread);
        Assert.Equal(0, host.Loop.QueuedCount);
        host.Dispatcher.BeforePost = null;
        host.Dispatcher.RunPosted();
        Assert.Empty(_log);
    }

    [Theory]
    [InlineData("sets a state", "a turn")]
    [InlineData("sets a state", "work")]
    [InlineData("publishes an event", "a turn")]
    [InlineData("publishes an event", "work")]
    [InlineData("applies a batch to a keyed list", "a turn")]
    [InlineData("applies a batch to a keyed list", "work")]
    public void A_source_changed_inside_TryPost_is_queued_and_delivered_in_a_later_turn(string change, string posted)
    {
        using var host = new LoopHarness();
        var state = new StateSource<int>(1);
        var occurrences = new EventSource<int>();
        var list = new KeyedListSource<Row>();
        var states = new RecordingObserver<int>();
        var events = new RecordingObserver<int>();
        var batches = new RecordingObserver<IReadOnlyList<ListOp<Row>>>();
        using var watchingState = state.Subscribe(states);
        using var watchingEvents = occurrences.Subscribe(events);
        using var watchingList = list.Subscribe(batches);
        var batchesBefore = batches.Values.Count;
        host.Dispatcher.BeforePost = () =>
        {
            host.Dispatcher.BeforePost = null;
            switch (change)
            {
                case "sets a state":
                    state.Set(2);
                    break;
                case "publishes an event":
                    occurrences.Publish(2);
                    break;
                default:
                    list.Apply([new ListOp<Row>.Insert(0, new Row("a"))]);
                    break;
            }
        };

        if (posted == "a turn")
            host.Loop.Enqueue(new LoggingEntry("entry", _log));
        else
            host.Loop.Post(() => _log.Add("work"));

        // Nothing was delivered inside TryPost.
        Assert.Equal([1], states.Values);
        Assert.Empty(events.Values);
        Assert.Equal(batchesBefore, batches.Values.Count);

        host.Dispatcher.RunPosted();

        Assert.Empty(host.Sink.Faults);
        Assert.Single(_log);
        switch (change)
        {
            case "sets a state":
                Assert.Equal([1, 2], states.Values);
                break;
            case "publishes an event":
                Assert.Equal([2], events.Values);
                break;
            default:
                Assert.Equal(batchesBefore + 1, batches.Values.Count);
                break;
        }
    }

    public sealed record Row(string Key) : IOahuKeyed;
}

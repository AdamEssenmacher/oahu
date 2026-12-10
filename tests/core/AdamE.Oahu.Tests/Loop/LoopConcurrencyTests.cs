using System.Collections.Concurrent;
using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

public sealed class LoopConcurrencyTests
{
    private readonly List<string> _log = [];

    [Fact]
    public void A_fault_from_another_thread_during_a_turn_lets_it_finish_the_queue_and_drops_what_comes_after()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("first", _log, () =>
        {
            OtherThread.Run(() => host.Loop.RaiseFault(new InvalidOperationException("Elsewhere.")));
            host.Loop.Enqueue(new LoggingEntry("after the fault", _log));
        }));
        host.Loop.Enqueue(new LoggingEntry("second", _log));

        host.Dispatcher.RunNext();

        Assert.Equal(["first", "second"], _log);
        Assert.Single(host.Sink.Faults);
        host.Sink.TakeEnd();
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_fault_from_another_thread_while_a_turn_is_posted_drops_the_queue_and_the_turn_runs_nothing()
    {
        var dispatcher = new HookDispatcher();
        var sink = new HookSink();
        using var loop = CreateLoop(dispatcher, sink);
        dispatcher.BeforePost = () => OtherThread.Run(() => loop.RaiseFault(new InvalidOperationException("During.")));

        loop.Enqueue(new LoggingEntry("a", _log));

        Assert.True(loop.IsFaulted);

        // The app was ended on the other thread. Only the turn is posted.
        Assert.Single(sink.Faults);
        Assert.Equal(1, dispatcher.Inner.PostedCount);
        dispatcher.Inner.RunNext();
        Assert.Empty(_log);

        loop.Enqueue(new LoggingEntry("b", _log));
        loop.Drain();
        Assert.Empty(_log);
        Assert.Equal(0, dispatcher.Inner.PostedCount);
    }

    [Fact]
    public void A_sink_that_raises_faults_while_handling_one_gets_each_once()
    {
        var dispatcher = new FakeDispatcher();
        var sink = new HookSink();
        using var loop = CreateLoop(dispatcher, sink);
        var first = new InvalidOperationException("First.");
        var second = new InvalidOperationException("Second.");
        sink.Handling = fault =>
        {
            if (!ReferenceEquals(fault, first))
                return;
            loop.RaiseFault(first);
            loop.RaiseFault(second);
            loop.RaiseFault(first);
        };

        loop.RaiseFault(first);

        Assert.Equal([first, second], sink.Faults.ToArray());
        Assert.Equal(0, dispatcher.PostedCount);
    }

    [Fact]
    public void Faults_and_a_dispose_from_other_threads_during_turns_report_each_fault_once_lose_none_and_dispose_nothing()
    {
        for (var iteration = 0; iteration < 300; iteration++)
            RunStressIteration(iteration);
    }

    [Fact]
    public void The_sink_these_tests_use_checks_each_fault_as_the_recording_sink_does()
    {
        var wrong = Record.Exception(RuleFaultStandIn.ThrowsAnotherType)!;

        new HookSink().HandleFatalFault(wrong);

        Assert.Single(RuleFaults.Take(TestContext.Current.Test!.UniqueID));

        // And for the test that made the sink, when the thread that raises the fault carries none.
        var sink = new HookSink();
        using (ExecutionContext.SuppressFlow())
        {
            var worker = new Thread(() => sink.HandleFatalFault(wrong));
            worker.Start();
            worker.Join();
        }

        Assert.Empty(RuleFaults.Take("another test"));
        Assert.Single(RuleFaults.Take(TestContext.Current.Test!.UniqueID));
    }

    private static OahuLoop CreateLoop(
        IOahuDispatcher dispatcher, IOahuFaultSink sink, ConcurrentQueue<string>? failFasts = null)
    {
        var loop = new OahuLoop(dispatcher, sink, new RecordingFailureSink());
        loop.FailFast = message => failFasts?.Enqueue(message);
        return loop;
    }

    // Four threads each raise two faults of their own and one they share, and drain off the loop's thread, which is a
    // fault too; one of them tries to dispose the loop, which throws there and disposes nothing. Meanwhile the loop's
    // thread queues work, drains and pumps, and it disposes the loop once the four have been joined.
    private static void RunStressIteration(int iteration)
    {
        var dispatcher = new FakeDispatcher();
        var sink = new HookSink();
        var failFasts = new ConcurrentQueue<string>();
        var loop = CreateLoop(dispatcher, sink, failFasts);

        var faultRaised = 0;
        var violations = new ConcurrentQueue<string>();
        var own = Enumerable.Range(0, 8).Select(index => new InvalidOperationException($"Fault {index}.")).ToArray();
        var shared = new InvalidOperationException("Shared.");

        using var start = new Barrier(5);
        var threads = new List<Thread>();
        for (var index = 0; index < 4; index++)
        {
            var id = index;
            var thread = new Thread(() =>
            {
                start.SignalAndWait();
                for (var round = 0; round < 2; round++)
                {
                    loop.RaiseFault(own[(id * 2) + round]);
                    loop.RaiseFault(shared);
                    Volatile.Write(ref faultRaised, 1);
                    try
                    {
                        loop.Drain();
                        violations.Enqueue("A drain off the loop's thread did not throw.");
                    }
                    catch (OahuFaultException)
                    {
                    }
                }

                // Only the loop's thread disposes it: here the dispose throws, and the loop is as it was.
                if (id == (iteration & 3))
                {
                    try
                    {
                        loop.Dispose();
                        violations.Enqueue("A dispose off the loop's thread did not throw.");
                    }
                    catch (InvalidOperationException)
                    {
                    }

                    if (loop.IsDisposedOrStopped)
                        violations.Enqueue("A dispose off the loop's thread disposed the loop.");
                }
            });
            thread.Start();
            threads.Add(thread);
        }

        start.SignalAndWait();
        for (var index = 0; index < 200; index++)
        {
            var queuedAfterFault = Volatile.Read(ref faultRaised) == 1;
            var name = index;
            loop.Enqueue(new ActionEntry(() =>
            {
                if (queuedAfterFault)
                    violations.Enqueue($"Entry {name}, queued after a fault, ran.");
            }));
            if ((index & 7) == 0)
                loop.Drain();
            if ((index & 3) == 0)
                Pump(dispatcher);
        }

        foreach (var thread in threads)
            thread.Join();
        Pump(dispatcher);
        loop.Dispose();
        Pump(dispatcher);

        var reported = sink.Faults.ToArray();
        foreach (var fault in own.Append(shared))
        {
            var reports = reported.Count(report => ReferenceEquals(report, fault));
            if (reports != 1)
                violations.Enqueue($"{fault.Message} was reported {reports} times.");
        }

        // Nine faults raised, and one more for each of the eight drains off the loop's thread.
        if (reported.Length != 9 + 8)
            violations.Enqueue($"{reported.Length} faults were reported.");
        if (!failFasts.IsEmpty)
            violations.Enqueue($"The loop ended the process itself {failFasts.Count} times.");
        Assert.True(violations.IsEmpty, $"Iteration {iteration}: " + string.Join(" ", violations));
    }

    private static void Pump(FakeDispatcher dispatcher)
    {
        while (dispatcher.PostedCount > 0)
        {
            try
            {
                dispatcher.RunNext();
            }
            catch (OahuFaultException)
            {
            }
        }
    }

    /// <summary>A <see cref="FakeDispatcher"/> that runs an action once, on its thread, before the next post.</summary>
    private sealed class HookDispatcher : IOahuDispatcher
    {
        public FakeDispatcher Inner { get; } = new();

        public Action? BeforePost { get; set; }

        public bool IsOnThread => Inner.IsOnThread;

        public bool TryPost(Action action)
        {
            if (IsOnThread)
            {
                var before = BeforePost;
                BeforePost = null;
                before?.Invoke();
            }

            return Inner.TryPost(action);
        }
    }

    /// <summary>
    /// A fault sink that records each fault it is asked to end the app with, instead of ending the process, and then
    /// does what the test gives it.
    /// </summary>
    private sealed class HookSink : IOahuFaultSink
    {
        private readonly string? _test = RuleFaults.CurrentTest;

        public ConcurrentQueue<Exception> Faults { get; } = new();

        public Action<Exception>? Handling { get; set; }

        public void HandleFatalFault(Exception cause)
        {
            Faults.Enqueue(cause);
            RuleFaults.Check(cause, _test);
            Handling?.Invoke(cause);
        }
    }

    private sealed class ActionEntry(Action action) : IOahuLoopEntry
    {
        public void Run() => action();
    }
}

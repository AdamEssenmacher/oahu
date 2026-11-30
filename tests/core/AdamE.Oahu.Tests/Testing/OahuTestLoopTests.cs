using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Testing;

public sealed class OahuTestLoopTests
{
    private readonly List<string> _log = [];

    private static int Line([CallerLineNumber] int line = 0) => line;

    private static string ThisFile([CallerFilePath] string path = "") => path;

    [Fact]
    public void A_turn_queued_by_an_entry_runs_when_the_test_runs_the_loop()
    {
        using var loop = new OahuTestLoop();

        loop.Loop.Enqueue(new LoggingEntry("a", _log));

        Assert.Empty(_log);
        loop.Run();
        Assert.Equal(["a"], _log);
        Assert.False(loop.IsFaulted);
    }

    [Fact]
    public void Posted_work_and_turns_run_in_the_order_they_were_posted_including_work_posted_while_they_run()
    {
        using var loop = new OahuTestLoop();

        Assert.True(loop.Dispatcher.TryPost(() =>
        {
            _log.Add("first");
            loop.Dispatcher.TryPost(() => _log.Add("posted by first"));
        }));
        loop.Loop.Enqueue(new LoggingEntry("turn", _log));
        Assert.True(loop.Dispatcher.TryPost(() => _log.Add("second")));

        loop.Run();

        Assert.Equal(["first", "turn", "second", "posted by first"], _log);
    }

    [Fact]
    public void Run_runs_its_work_on_the_test_thread_then_what_the_work_queued()
    {
        using var loop = new OahuTestLoop();
        var thread = Environment.CurrentManagedThreadId;
        int? ranOn = null;

        loop.Run(() =>
        {
            ranOn = Environment.CurrentManagedThreadId;
            loop.Loop.Enqueue(new LoggingEntry("turn", _log));
            _log.Add("work");
        });

        Assert.Equal(thread, ranOn);
        Assert.Equal(["work", "turn"], _log);
    }

    [Fact]
    public void An_await_in_run_work_resumes_on_the_test_thread_under_the_test_loops_context_when_the_test_runs_the_loop()
    {
        var previous = new SynchronizationContext();
        var original = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(previous);
        try
        {
            using var loop = new OahuTestLoop();
            var thread = Environment.CurrentManagedThreadId;
            var gate = new TaskCompletionSource();
            SynchronizationContext? contextInWork = null;
            SynchronizationContext? contextAfterAwait = null;
            int? resumedOn = null;

            async Task Work()
            {
                contextInWork = SynchronizationContext.Current;
                await gate.Task;
                resumedOn = Environment.CurrentManagedThreadId;
                contextAfterAwait = SynchronizationContext.Current;
            }

            loop.Run(() => { _ = Work(); });
            Assert.Same(previous, SynchronizationContext.Current);

            // Completed on another thread, the await posts the code after it back to the test loop.
            OtherThread.Run(gate.SetResult);
            Assert.Null(resumedOn);

            loop.Run();

            Assert.Equal(thread, resumedOn);
            Assert.NotNull(contextInWork);
            Assert.NotSame(previous, contextInWork);
            Assert.Same(contextInWork, contextAfterAwait);
            Assert.Same(previous, SynchronizationContext.Current);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }
    }

    [Fact]
    public void Run_restores_the_previous_context_when_its_work_throws()
    {
        using var loop = new OahuTestLoop();
        var previous = SynchronizationContext.Current;

        Assert.Throws<InvalidOperationException>(() => loop.Run(() => throw new InvalidOperationException("No.")));

        Assert.Same(previous, SynchronizationContext.Current);
    }

    [Fact]
    public void Run_with_async_work_runs_the_loop_until_the_task_completes_on_the_test_thread()
    {
        using var loop = new OahuTestLoop();
        var thread = Environment.CurrentManagedThreadId;

        loop.Run(async () =>
        {
            var elsewhere = await Task.Run(() => Environment.CurrentManagedThreadId, TestContext.Current.CancellationToken);
            _log.Add(elsewhere == thread ? "same thread" : "other thread");
            Assert.Equal(thread, Environment.CurrentManagedThreadId);
            loop.Loop.Enqueue(new LoggingEntry("turn", _log));
            _log.Add("resumed");
        });

        Assert.Equal(["other thread", "resumed", "turn"], _log);
    }

    [Fact]
    public void RunUntil_waits_for_a_task_started_in_earlier_work_and_runs_what_it_posts()
    {
        using var loop = new OahuTestLoop();
        var gate = new TaskCompletionSource();
        Task? task = null;

        async Task Work()
        {
            await gate.Task;
            loop.Loop.Enqueue(new LoggingEntry("turn", _log));
        }

        loop.Run(() => { task = Work(); });
        Assert.False(task!.IsCompleted);
        _ = Task.Run(gate.SetResult, TestContext.Current.CancellationToken);

        loop.RunUntil(task);

        Assert.True(task.IsCompletedSuccessfully);
        Assert.Equal(["turn"], _log);
    }

    [Fact]
    public void RunUntil_throws_what_awaiting_the_task_would()
    {
        using var loop = new OahuTestLoop();

        var thrown = Assert.Throws<ArgumentException>(() => loop.Run(async () =>
        {
            await Task.Yield();
            throw new ArgumentException("The view model refused.");
        }));

        Assert.Equal("The view model refused.", thrown.Message);
    }

    [Fact]
    public void RunUntil_fails_with_a_clear_message_when_the_task_does_not_complete_in_time()
    {
        using var loop = new OahuTestLoop();
        var never = new TaskCompletionSource().Task;

        var thrown = Assert.Throws<TimeoutException>(() => loop.RunUntil(never, TimeSpan.FromMilliseconds(20)));

        Assert.StartsWith("The task did not complete within 00:00:00.0200000.", thrown.Message);
        Assert.Contains("none of it completed the task", thrown.Message);
    }

    [Fact]
    public void A_timeout_must_be_positive()
    {
        using var loop = new OahuTestLoop();

        Assert.Throws<ArgumentOutOfRangeException>("timeout", () => loop.RunUntil(Task.CompletedTask, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(
            "timeout", () => loop.Run(() => Task.CompletedTask, TimeSpan.FromSeconds(-1)));
    }

    [Fact]
    public void A_fault_in_a_turn_fails_the_run_with_the_end_of_the_app_which_carries_the_fault()
    {
        var loop = new OahuTestLoop();
        var fault = new InvalidOperationException("The observer broke.");
        loop.Loop.Enqueue(new LoggingEntry("throws", _log, () => throw fault));
        loop.Loop.Enqueue(new LoggingEntry("after", _log));

        var end = Assert.Throws<OahuFaultException>(loop.Run);

        Assert.Same(fault, end.InnerException);
        Assert.StartsWith("An Oahu fault ended the app: ", end.Message);
        Assert.Equal(["throws", "after"], _log);
        Assert.True(loop.IsFaulted);

        // Thrown once: disposing does not throw it again.
        loop.Dispose();
    }

    [Fact]
    public void A_fault_raised_between_runs_fails_the_next_run_and_the_work_posted_after_it_waits()
    {
        using var loop = new OahuTestLoop();
        var caught = OtherThread.Catch(loop.Loop.Drain);
        loop.Dispatcher.TryPost(() => _log.Add("after"));

        var end = Assert.Throws<OahuFaultException>(loop.Run);

        var fault = Assert.IsType<OahuFaultException>(end.InnerException);
        Assert.Equal(caught!.Message, fault.Message);
        Assert.Empty(_log);
        loop.Run();
        Assert.Equal(["after"], _log);
    }

    [Fact]
    public void An_expected_fault_can_be_taken_and_then_fails_nothing()
    {
        var loop = new OahuTestLoop();
        OtherThread.Catch(loop.Loop.Drain);

        var fault = loop.TakeFault();

        Assert.Contains("off its thread", Assert.IsType<OahuFaultException>(fault).Message);
        Assert.True(loop.IsFaulted);
        loop.Run();
        loop.Dispose();
    }

    [Fact]
    public void Taking_a_fault_when_none_is_waiting_throws()
    {
        using var loop = new OahuTestLoop();
        loop.Loop.Enqueue(new LoggingEntry("throws", _log, () => throw new InvalidOperationException("Broke.")));
        Assert.Throws<OahuFaultException>(loop.Run);

        var thrown = Assert.Throws<InvalidOperationException>(loop.TakeFault);

        Assert.StartsWith("No fault is waiting to be taken", thrown.Message);
    }

    [Fact]
    public void Disposing_with_a_fault_neither_thrown_nor_taken_throws_it_and_still_frees_the_thread()
    {
        var loop = new OahuTestLoop();
        var caught = OtherThread.Catch(loop.Loop.Drain);

        var thrown = Assert.Throws<OahuFaultException>(loop.Dispose);

        Assert.StartsWith("The test loop was disposed with a fault that was neither thrown nor taken: ", thrown.Message);
        Assert.Equal(caught!.Message, Assert.IsType<OahuFaultException>(thrown.InnerException).Message);
        Assert.Null(OahuLoop.ForCurrentThread);
        loop.Dispose();
    }

    [Fact]
    public void Disposing_with_several_faults_throws_them_together()
    {
        var loop = new OahuTestLoop();
        OtherThread.Catch(loop.Loop.Drain);
        OtherThread.Catch(loop.Loop.Drain);

        var thrown = Assert.Throws<OahuFaultException>(loop.Dispose);

        Assert.StartsWith("The test loop was disposed with 2 faults", thrown.Message);
        Assert.Equal(2, Assert.IsType<AggregateException>(thrown.InnerException).InnerExceptions.Count);
    }

    [Fact]
    public void Disposing_frees_the_thread_for_a_new_test_loop()
    {
        var first = new OahuTestLoop();
        first.Dispose();

        Assert.Null(OahuLoop.ForCurrentThread);
        using var second = new OahuTestLoop();
        Assert.Same(second.Loop, OahuLoop.ForCurrentThread);
        first.Dispose();
    }

    [Fact]
    public void Disposing_drops_the_work_still_posted_and_what_is_posted_afterwards()
    {
        var loop = new OahuTestLoop();
        loop.Loop.Enqueue(new LoggingEntry("turn", _log));
        loop.Dispatcher.TryPost(() => _log.Add("posted"));

        loop.Dispose();

        Assert.False(loop.Dispatcher.TryPost(() => _log.Add("late")));
        Assert.Throws<ObjectDisposedException>(loop.Run);
        using var next = new OahuTestLoop();
        next.Run();
        Assert.Empty(_log);
    }

    [Fact]
    public void A_test_loop_left_undisposed_is_named_by_the_next_one_created_on_its_thread()
    {
        var leaked = new OahuTestLoop(); var line = Line();
        try
        {
            var thrown = Assert.Throws<InvalidOperationException>(() => new OahuTestLoop());

            Assert.Equal(
                "This thread already has an Oahu test loop that was not disposed. It was created by " +
                nameof(A_test_loop_left_undisposed_is_named_by_the_next_one_created_on_its_thread) + " at " +
                ThisFile() + ":line " + line + ". A thread has at most one loop: dispose each test loop when its " +
                "test ends, for example with a using declaration.",
                thrown.Message);
            Assert.Same(leaked.Loop, OahuLoop.ForCurrentThread);
        }
        finally
        {
            leaked.Dispose();
        }
    }

    [Fact]
    public void A_loop_of_the_ordinary_kind_keeps_the_loops_own_message()
    {
        using (new OahuTestLoop())
        {
            var thrown = Assert.Throws<InvalidOperationException>(
                () => new OahuLoop(new FakeDispatcher(), new RecordingFaultSink()));
            Assert.Contains("already has an Oahu loop", thrown.Message);
        }

        using var host = new LoopHarness();
        var refused = Assert.Throws<InvalidOperationException>(() => new OahuTestLoop());
        Assert.Contains("already has an Oahu loop", refused.Message);
        Assert.DoesNotContain("created by", refused.Message);
        Assert.Same(host.Loop, OahuLoop.ForCurrentThread);
    }

    [Fact]
    public void A_test_loop_disposed_on_another_thread_frees_its_own_thread()
    {
        var loop = new OahuTestLoop();

        OtherThread.Run(loop.Dispose);

        using var next = new OahuTestLoop();
        Assert.Same(next.Loop, OahuLoop.ForCurrentThread);
    }

    [Fact]
    public void Using_the_test_loop_from_another_thread_is_refused()
    {
        using var loop = new OahuTestLoop();

        foreach (var use in new Action[]
                 {
                     loop.Run, () => loop.Run(() => { }), () => loop.RunUntil(Task.CompletedTask),
                     () => loop.TakeFault(),
                 })
        {
            var thrown = Assert.IsType<InvalidOperationException>(OtherThread.Catch(use));
            Assert.StartsWith(
                "An Oahu test loop is used only on the thread that created it, as a UI thread is", thrown.Message);
        }

        Assert.False(loop.IsFaulted);
    }

    [Fact]
    public void The_context_runs_sent_work_at_once_on_the_test_thread_and_refuses_it_from_another()
    {
        using var loop = new OahuTestLoop();
        SynchronizationContext? context = null;
        loop.Run(() => context = SynchronizationContext.Current);

        context!.Send(_ => _log.Add("sent"), null);
        var thrown = OtherThread.Catch(() => context.Send(_ => _log.Add("from elsewhere"), null));

        Assert.IsType<NotSupportedException>(thrown);
        Assert.Equal(["sent"], _log);
        Assert.Same(context, context.CreateCopy());
    }
}

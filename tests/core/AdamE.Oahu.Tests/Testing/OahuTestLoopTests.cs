using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Testing;

// Each test disposes its test loop with a using declaration: Dispose frees the thread even when it throws, so a failed
// assertion does not leave a test loop behind for the next test on the thread.
public sealed class OahuTestLoopTests
{
    private readonly List<string> _log = [];

    private static int Line([CallerLineNumber] int line = 0) => line;

    private static string ThisFile([CallerFilePath] string path = "") => path;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference TimeOutAndDispose(Task pending)
    {
        var loop = new OahuTestLoop();
        Assert.Throws<TimeoutException>(() => loop.RunUntil(pending, TimeSpan.FromMilliseconds(20)));
        loop.Dispose();
        return new WeakReference(loop);
    }

    [Fact]
    public void Posted_work_and_turns_run_in_the_order_they_were_posted_including_work_posted_while_they_run()
    {
        using var loop = new OahuTestLoop();

        loop.Dispatcher.TryPost(() =>
        {
            _log.Add("first");
            loop.Dispatcher.TryPost(() => _log.Add("posted by first"));
        });
        loop.Loop.Enqueue(new LoggingEntry("turn", _log));
        loop.Dispatcher.TryPost(() => _log.Add("second"));

        Assert.Empty(_log);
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
    public void Run_does_not_wait_for_a_task_its_work_starts()
    {
        using var loop = new OahuTestLoop();
        var gate = new TaskCompletionSource();

        async Task Work()
        {
            await gate.Task;
            _log.Add("resumed");
        }

        loop.Run(() => { _ = Work(); });

        Assert.Empty(_log);
        gate.SetResult();
        loop.Run();
        Assert.Equal(["resumed"], _log);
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
    public void An_exception_from_an_async_lambda_passed_to_Run_leaves_the_run_that_reaches_it()
    {
        using var loop = new OahuTestLoop();

        var thrown = Assert.Throws<ArgumentException>(() => loop.Run(async () =>
        {
            await Task.Yield();
            throw new ArgumentException("The handler refused.");
        }));

        Assert.Equal("The handler refused.", thrown.Message);
    }

    [Fact]
    public void RunUntil_with_async_work_runs_the_loop_until_the_task_completes_on_the_test_thread()
    {
        using var loop = new OahuTestLoop();
        var thread = Environment.CurrentManagedThreadId;

        loop.RunUntil(async () =>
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

        loop.Run(() => task = Work());
        _ = Task.Run(gate.SetResult, TestContext.Current.CancellationToken);

        loop.RunUntil(task!);

        Assert.True(task!.IsCompletedSuccessfully);
        Assert.Equal(["turn"], _log);
    }

    [Fact]
    public void RunUntil_throws_what_awaiting_the_task_would()
    {
        using var loop = new OahuTestLoop();

        var thrown = Assert.Throws<ArgumentException>(() => loop.RunUntil(async () =>
        {
            await Task.Yield();
            throw new ArgumentException("The view model refused.");
        }));

        Assert.Equal("The view model refused.", thrown.Message);
    }

    [Fact]
    public void RunUntil_throws_the_tasks_exception_when_the_task_failed_and_posted_work_did_not_run_out()
    {
        using var loop = new OahuTestLoop();

        var thrown = Assert.Throws<ArgumentException>(() => loop.RunUntil(
            async () =>
            {
                void Again() => loop.Dispatcher.TryPost(Again);
                Again();
                await Task.Yield();
                throw new ArgumentException("The view model refused.");
            },
            TimeSpan.FromMilliseconds(200)));

        Assert.Equal("The view model refused.", thrown.Message);
    }

    [Fact]
    public void RunUntil_throws_the_tasks_exception_when_the_task_failed_but_its_completion_arrived_after_the_time()
    {
        using var loop = new OahuTestLoop();
        var source = new TaskCompletionSource();
        using var release = new ManualResetEventSlim();

        // Registered first, this holds the completing thread after the task has failed, past the time, so the run's
        // own continuation, registered next, runs only after the time ran out.
        _ = source.Task.ContinueWith(
            _ => release.Wait(TimeSpan.FromSeconds(5)),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        loop.Dispatcher.TryPost(() =>
        {
            _ = Task.Run(() => source.SetException(new ArgumentException("The view model refused.")));
            SpinWait.SpinUntil(() => source.Task.IsCompleted);
        });

        var thrown = Record.Exception(() => loop.RunUntil(source.Task, TimeSpan.FromMilliseconds(50)));
        release.Set();

        Assert.Equal("The view model refused.", Assert.IsType<ArgumentException>(thrown).Message);
    }

    [Fact]
    public void RunUntil_fails_when_the_task_does_not_complete_in_time()
    {
        using var loop = new OahuTestLoop();
        var never = new TaskCompletionSource().Task;

        var thrown = Assert.Throws<TimeoutException>(() => loop.RunUntil(never, TimeSpan.FromMilliseconds(20)));

        Assert.Equal(
            "The task did not complete within 00:00:00.0200000, and no work posted to the Oahu test loop was left " +
            "to run.",
            thrown.Message);
    }

    [Fact]
    public void RunUntil_fails_rather_than_hang_when_its_work_posts_more_work_forever()
    {
        using var loop = new OahuTestLoop();
        var watch = Stopwatch.StartNew();

        var thrown = Assert.Throws<TimeoutException>(() => loop.RunUntil(
            async () =>
            {
                while (true)
                    await Task.Yield();
            },
            TimeSpan.FromMilliseconds(200)));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), "It took " + watch.Elapsed + ".");
        Assert.Equal(
            "The task did not complete within 00:00:00.2000000, and work posted to the Oahu test loop was still " +
            "queued when the time ran out.",
            thrown.Message);
    }

    [Fact]
    public void Run_fails_rather_than_hang_when_posted_work_posts_more_work_forever()
    {
        using var loop = new OahuTestLoop { Timeout = TimeSpan.FromMilliseconds(200) };
        var watch = Stopwatch.StartNew();
        void Again() => loop.Dispatcher.TryPost(Again);
        Again();

        var thrown = Assert.Throws<TimeoutException>(loop.Run);
        var withWork = Assert.Throws<TimeoutException>(() => loop.Run(() => { }));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), "It took " + watch.Elapsed + ".");
        Assert.Equal(
            "The run did not end within 00:00:00.2000000, and work posted to the Oahu test loop was still queued " +
            "when the time ran out.",
            thrown.Message);
        Assert.Equal(thrown.Message, withWork.Message);
    }

    [Fact]
    public void RunUntil_does_not_time_out_when_the_task_succeeded_and_no_work_is_left()
    {
        using var loop = new OahuTestLoop();

        loop.RunUntil(
            () =>
            {
                Thread.Sleep(100);
                return Task.CompletedTask;
            },
            TimeSpan.FromMilliseconds(20));
    }

    [Fact]
    public void A_timeout_carries_a_fault_that_was_waiting_to_be_thrown()
    {
        using var loop = new OahuTestLoop { Timeout = TimeSpan.FromMilliseconds(20) };
        var fault = new InvalidOperationException("The observer broke.");
        loop.Dispatcher.TryPost(() =>
        {
            // The end of the app is posted, and the time runs out before the run reaches it.
            loop.Loop.RaiseFault(fault);
            Thread.Sleep(100);
        });

        var thrown = Assert.Throws<TimeoutException>(loop.Run);

        Assert.Same(fault, thrown.InnerException);
        Assert.EndsWith(" A fault was raised: it is the inner exception.", thrown.Message);
        Assert.Same(fault, loop.TakeFault());
    }

    [Fact]
    public void A_run_during_which_another_thread_disposes_the_test_loop_throws()
    {
        using var loop = new OahuTestLoop();
        loop.Dispatcher.TryPost(() => OtherThread.Run(loop.Dispose));
        loop.Dispatcher.TryPost(() => _log.Add("dropped"));

        Assert.Throws<ObjectDisposedException>(loop.Run);

        Assert.Empty(_log);
    }

    [Fact]
    public void A_disposed_test_loop_is_not_kept_by_its_thread_or_by_a_task_a_run_stopped_waiting_for()
    {
        var pending = new TaskCompletionSource();

        var loop = TimeOutAndDispose(pending.Task);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(loop.IsAlive);
        GC.KeepAlive(pending);
    }

    [Fact]
    public void RunUntil_returns_for_a_task_that_succeeded_while_an_earlier_continuation_still_holds_the_completing_thread()
    {
        using var loop = new OahuTestLoop();
        var source = new TaskCompletionSource();
        using var release = new ManualResetEventSlim();
        _ = source.Task.ContinueWith(
            _ => release.Wait(TimeSpan.FromSeconds(5)),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        var worker = new Thread(source.SetResult);
        worker.Start();
        SpinWait.SpinUntil(() => source.Task.IsCompleted);

        var thrown = Record.Exception(() => loop.RunUntil(source.Task, TimeSpan.FromMilliseconds(50)));
        release.Set();
        worker.Join();

        Assert.Null(thrown);
    }

    [Fact]
    public void An_end_of_the_app_that_work_throws_itself_is_the_works_exception_even_for_a_fault_taken()
    {
        using var loop = new OahuTestLoop();
        var fault = new InvalidOperationException("The observer broke.");
        loop.Loop.RaiseFault(fault);
        var end = Assert.Throws<OahuFaultException>(loop.ThrowIfFaulted);

        var thrown = Assert.Throws<OahuFaultException>(() => loop.Run(() => throw end));

        Assert.Same(end, thrown);
    }

    [Fact]
    public void A_run_has_ten_seconds_by_default()
    {
        using var loop = new OahuTestLoop();

        Assert.Equal(TimeSpan.FromSeconds(10), loop.Timeout);
    }

    [Fact]
    public void A_timeout_must_be_positive_and_may_be_as_long_as_a_TimeSpan_allows()
    {
        using var loop = new OahuTestLoop();

        Assert.Throws<ArgumentOutOfRangeException>("timeout", () => loop.RunUntil(Task.CompletedTask, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(
            "timeout", () => loop.RunUntil(() => Task.CompletedTask, TimeSpan.FromSeconds(-1)));
        loop.RunUntil(Task.Delay(50, TestContext.Current.CancellationToken), TimeSpan.MaxValue);
    }

    [Fact]
    public void Disposing_the_test_loop_from_another_thread_stops_RunUntil_waiting()
    {
        using var loop = new OahuTestLoop();
        var watch = Stopwatch.StartNew();
        _ = Task.Run(
            async () =>
            {
                await Task.Delay(100);
                loop.Dispose();
            },
            TestContext.Current.CancellationToken);

        Assert.Throws<ObjectDisposedException>(
            () => loop.RunUntil(new TaskCompletionSource().Task, TimeSpan.FromSeconds(10)));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), "It took " + watch.Elapsed + ".");
    }

    [Fact]
    public void A_fault_fails_the_run_that_reaches_its_end_of_the_app_once()
    {
        using var loop = new OahuTestLoop();
        var fault = new InvalidOperationException("The observer broke.");
        loop.Loop.Enqueue(new LoggingEntry("throws", _log, () => throw fault));
        loop.Loop.Enqueue(new LoggingEntry("after", _log));

        var end = Assert.Throws<OahuFaultException>(loop.Run);

        Assert.Same(fault, end.InnerException);
        Assert.Equal("An Oahu fault ended the app: System.InvalidOperationException: The observer broke.", end.Message);
        Assert.Equal(["throws", "after"], _log);
        loop.ThrowIfFaulted();
        loop.Dispose();
    }

    [Fact]
    public void A_fault_taken_fails_nothing()
    {
        using var loop = new OahuTestLoop();
        OtherThread.Catch(loop.Loop.Drain);

        var fault = loop.TakeFault();

        Assert.Contains("off its thread", Assert.IsType<OahuFaultException>(fault).Message);
        loop.Run();
        loop.Dispose();
    }

    [Fact]
    public void Taking_a_fault_when_none_is_waiting_throws()
    {
        using var loop = new OahuTestLoop();

        var thrown = Assert.Throws<InvalidOperationException>(loop.TakeFault);

        Assert.Equal("No fault is waiting to be taken.", thrown.Message);
    }

    [Fact]
    public void ThrowIfFaulted_throws_the_oldest_fault_once_as_its_end_of_the_app_would()
    {
        using var loop = new OahuTestLoop();
        loop.ThrowIfFaulted();
        OtherThread.Catch(loop.Loop.Drain);
        OtherThread.Catch(loop.Loop.Drain);

        var first = Assert.Throws<OahuFaultException>(loop.ThrowIfFaulted);
        var second = loop.TakeFault();

        var fault = Assert.IsType<OahuFaultException>(first.InnerException);
        Assert.Equal("An Oahu fault ended the app: AdamE.Oahu.OahuFaultException: " + fault.Message, first.Message);
        Assert.NotSame(fault, second);
        loop.ThrowIfFaulted();
        loop.Run();
        loop.Dispose();
    }

    [Fact]
    public void Disposing_with_a_fault_neither_thrown_nor_taken_throws_its_end_of_the_app_and_frees_the_thread()
    {
        using var loop = new OahuTestLoop();
        var caught = OtherThread.Catch(loop.Loop.Drain);

        var thrown = Assert.Throws<OahuFaultException>(loop.Dispose);

        Assert.Equal("An Oahu fault ended the app: AdamE.Oahu.OahuFaultException: " + caught!.Message, thrown.Message);
        Assert.Equal(caught.Message, Assert.IsType<OahuFaultException>(thrown.InnerException).Message);
        Assert.Null(OahuLoop.ForCurrentThread);
    }

    [Fact]
    public void Taking_a_fault_does_not_swallow_the_end_of_the_app_of_another_fault_equal_to_it()
    {
        using var loop = new OahuTestLoop();
        var sink = (IOahuFaultSink)loop.Dispatcher;
        var taken = new EqualFault("Taken.");
        var raised = new EqualFault("Raised.");

        // The fault taken is equal to the one whose end of the app the run reaches, and is not it.
        sink.ReportFault(taken);
        loop.Loop.RaiseFault(raised);
        Assert.Same(taken, loop.TakeFault());

        Assert.Same(raised, Assert.Throws<OahuFaultException>(loop.Run).InnerException);
    }

    [Fact]
    public void Disposing_with_several_faults_throws_one_exception_carrying_them()
    {
        using var loop = new OahuTestLoop();
        OtherThread.Catch(loop.Loop.Drain);
        OtherThread.Catch(loop.Loop.Drain);

        var thrown = Assert.Throws<OahuFaultException>(loop.Dispose);

        Assert.StartsWith(
            "The Oahu test loop was disposed with 2 faults that were neither thrown nor taken. The first: ",
            thrown.Message);
        Assert.Equal(2, Assert.IsType<AggregateException>(thrown.InnerException).InnerExceptions.Count);
    }

    [Fact]
    public void Disposing_drops_the_work_still_posted_and_what_is_posted_or_raised_afterwards_and_frees_the_thread()
    {
        var loop = new OahuTestLoop();
        var ends = 0;
        loop.Loop.EndOnNewThread = _ => Interlocked.Increment(ref ends);
        loop.Loop.Enqueue(new LoggingEntry("turn", _log));
        loop.Dispatcher.TryPost(() => throw new InvalidOperationException("Never thrown."));

        loop.Dispose();
        loop.Dispose();

        Assert.True(loop.Dispatcher.TryPost(() => _log.Add("late")));
        OtherThread.Run(() => loop.Loop.RaiseFault(new InvalidOperationException("Raised too late.")));
        Assert.Equal(0, ends);
        loop.Dispose();
        Assert.Throws<ObjectDisposedException>(loop.Run);
        Assert.Null(OahuLoop.ForCurrentThread);
        using var next = new OahuTestLoop();
        next.Run();
        Assert.Empty(_log);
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
    public void A_second_test_loop_on_a_thread_is_refused_naming_the_first_which_is_left_alone()
    {
        using var first = new OahuTestLoop(); var line = Line();

        var thrown = Assert.Throws<InvalidOperationException>(() => new OahuTestLoop());

        Assert.Equal(
            "This thread already has an Oahu test loop, created at " + ThisFile() + ":line " + line + ", in " +
            nameof(A_second_test_loop_on_a_thread_is_refused_naming_the_first_which_is_left_alone) +
            ". A thread has one test loop at a time: dispose each one when its test ends, and do not make a test " +
            "that has one async.",
            thrown.Message);
        Assert.Same(first.Loop, OahuLoop.ForCurrentThread);
        first.Run(() => _log.Add("still works"));
        Assert.Equal(["still works"], _log);
    }

    [Fact]
    public void A_test_loop_created_in_a_constructor_is_named_by_file_and_line()
    {
        var holder = new CreatesInConstructor();
        using var first = holder.Loop;

        var thrown = Assert.Throws<InvalidOperationException>(() => new OahuTestLoop());

        Assert.StartsWith(
            "This thread already has an Oahu test loop, created at " + ThisFile() + ":line " + holder.Line + ". ",
            thrown.Message);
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
        Assert.Same(host.Loop, OahuLoop.ForCurrentThread);
    }

    [Fact]
    public void Using_the_test_loop_from_another_thread_is_refused()
    {
        using var loop = new OahuTestLoop();

        foreach (var use in Uses(loop))
        {
            var thrown = Assert.IsType<InvalidOperationException>(OtherThread.Catch(use));
            Assert.StartsWith("An Oahu test loop is used only on the thread that created it", thrown.Message);
        }
    }

    [Fact]
    public void Using_the_test_loop_from_inside_work_it_is_running_is_refused()
    {
        using var loop = new OahuTestLoop();
        var refused = new List<Exception?>();
        loop.Loop.Enqueue(new LoggingEntry("entry", _log, () => refused.AddRange(Uses(loop).Select(Record.Exception))));
        loop.Dispatcher.TryPost(() => _log.Add("posted"));

        loop.Run();
        loop.Loop.Enqueue(new LoggingEntry("drained", _log, () => refused.Add(Record.Exception(loop.Run))));
        loop.Loop.Drain();

        Assert.Equal(["entry", "posted", "drained"], _log);
        Assert.Equal(7, refused.Count);
        foreach (var each in refused)
        {
            Assert.StartsWith(
                "An Oahu test loop cannot be used from inside work it is running",
                Assert.IsType<InvalidOperationException>(each).Message);
        }
    }

    [Fact]
    public void ThrowIfFaulted_inside_work_is_refused_rather_than_swallowed_by_the_run()
    {
        using var loop = new OahuTestLoop();
        OtherThread.Catch(loop.Loop.Drain);

        Assert.Throws<InvalidOperationException>(() => loop.Run(loop.ThrowIfFaulted));

        Assert.Throws<OahuFaultException>(loop.ThrowIfFaulted);
        loop.Run();
    }

    [Fact]
    public void Send_runs_inline_on_the_test_thread_and_is_refused_on_another()
    {
        using var loop = new OahuTestLoop();
        SynchronizationContext? context = null;
        SynchronizationContext? contextInSend = null;
        var ran = 0;

        loop.Run(() =>
        {
            context = SynchronizationContext.Current;
            context!.Send(_ => { contextInSend = SynchronizationContext.Current; ran++; }, null);
            Assert.Equal(1, ran);
        });
        var thrown = OtherThread.Catch(() => context!.Send(_ => ran++, null));
        loop.Run();

        Assert.Same(context, contextInSend);
        Assert.Equal(
            "An Oahu test loop's context cannot run work for another thread. Post the work instead.",
            Assert.IsType<NotSupportedException>(thrown).Message);
        Assert.Equal(1, ran);
    }

    [Fact]
    public void Dispose_from_inside_work_the_test_loop_is_running_is_refused()
    {
        var loop = new OahuTestLoop();
        try
        {
            var thrown = Assert.Throws<InvalidOperationException>(() => loop.Run(loop.Dispose));
            Assert.Contains("cannot be disposed from inside work it is running", thrown.Message);

            // It is not disposed: it still runs work.
            var ran = false;
            loop.Run(() => ran = true);
            Assert.True(ran);
        }
        finally
        {
            loop.Dispose();
        }
    }

    [Fact]
    public void A_copy_of_the_context_posts_to_the_same_test_loop()
    {
        using var loop = new OahuTestLoop();
        SynchronizationContext? copy = null;
        Thread? ranOn = null;
        loop.Run(() => copy = SynchronizationContext.Current!.CreateCopy());

        copy!.Post(_ => ranOn = Thread.CurrentThread, null);
        Assert.Null(ranOn);

        loop.Run();
        Assert.Same(Thread.CurrentThread, ranOn);
    }

    [Fact]
    public void Send_between_runs_runs_the_work_under_the_context_and_refuses_a_run_inside_it()
    {
        using var loop = new OahuTestLoop();
        SynchronizationContext? context = null;
        loop.Run(() => context = SynchronizationContext.Current);
        SynchronizationContext? seen = null;
        Exception? nested = null;

        context!.Send(
            _ =>
            {
                seen = SynchronizationContext.Current;
                nested = Record.Exception(loop.Run);
            },
            null);

        Assert.Same(context, seen);
        Assert.IsType<InvalidOperationException>(nested);
    }

    // Each round, three threads post work and raise faults while the test's thread runs the test loop, takes a fault
    // and disposes it. The barrier starts them together and ends the round.
    [Fact]
    public void Posts_and_faults_from_other_threads_racing_runs_and_disposal_lose_no_fault_and_never_end_the_process()
    {
        const int Workers = 3;
        const int Rounds = 3000;
        var testThread = Thread.CurrentThread;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var cancellation = stop.Token;
        var violations = new ConcurrentQueue<string>();
        var raised = new ConcurrentQueue<(Exception Fault, bool BeforeDispose)>();
        using var barrier = new Barrier(Workers + 1);
        OahuTestLoop? current = null;
        var disposing = false;
        var disposed = false;
        var ends = 0;

        void Work()
        {
            if (!ReferenceEquals(Thread.CurrentThread, testThread))
                violations.Enqueue("Posted work ran on another thread.");
            if (Volatile.Read(ref disposed))
                violations.Enqueue("Posted work ran after Dispose returned.");
        }

        var workers = Enumerable.Range(0, Workers).Select(_ => new Thread(() =>
        {
            // A cancelled or failed run ends the workers quietly: an exception leaving a thread would end the process.
            try
            {
                RunRounds();
            }
            catch (Exception ended) when (ended is OperationCanceledException or BarrierPostPhaseException
                or ObjectDisposedException)
            {
            }
        })
        { IsBackground = true }).ToArray();

        void RunRounds()
        {
            for (var round = 0; round < Rounds; round++)
            {
                barrier.SignalAndWait(cancellation);
                try
                {
                    var loop = Volatile.Read(ref current)!;
                    var fault = new InvalidOperationException("Raised.");
                    if (!loop.Dispatcher.TryPost(Work))
                        violations.Enqueue("A post was refused.");
                    loop.Loop.RaiseFault(fault);
                    raised.Enqueue((fault, !Volatile.Read(ref disposing)));
                    if (!loop.Dispatcher.TryPost(Work))
                        violations.Enqueue("A post was refused.");
                }
                catch (Exception unexpected)
                {
                    violations.Enqueue(unexpected.ToString());
                }

                barrier.SignalAndWait(cancellation);
            }
        }

        foreach (var worker in workers)
            worker.Start();

        try
        {
            RunTestThread();
        }
        finally
        {
            // Also when the test's thread leaves early: the workers stop waiting on the barrier before it is disposed.
            stop.Cancel();
            foreach (var worker in workers)
                worker.Join();
        }

        Assert.Empty(violations);
        Assert.Equal(0, ends);
        return;

        void RunTestThread()
        {

            for (var round = 0; round < Rounds; round++)
            {
                var reached = new List<Exception>();
                var loop = new OahuTestLoop();
                loop.Loop.EndOnNewThread = _ => Interlocked.Increment(ref ends);
                Volatile.Write(ref current, loop);
                Volatile.Write(ref disposing, false);
                Volatile.Write(ref disposed, false);
                raised.Clear();
                barrier.SignalAndWait(cancellation);
                try
                {
                    for (var run = 0; run < 2; run++)
                    {
                        try
                        {
                            loop.Run();
                        }
                        catch (OahuFaultException end)
                        {
                            reached.Add(end.InnerException!);
                        }
                    }

                    try
                    {
                        reached.Add(loop.TakeFault());
                    }
                    catch (InvalidOperationException)
                    {
                        // No fault was waiting.
                    }

                    Volatile.Write(ref disposing, true);
                    try
                    {
                        loop.Dispose();
                    }
                    catch (OahuFaultException end)
                    {
                        reached.AddRange(
                            end.InnerException is AggregateException all ? all.InnerExceptions : [end.InnerException!]);
                    }

                    Volatile.Write(ref disposed, true);
                }
                catch (Exception unexpected)
                {
                    violations.Enqueue(unexpected.ToString());
                }

                barrier.SignalAndWait(cancellation);

                var raisedInRound = raised.ToList();
                if (reached.Distinct(ReferenceEqualityComparer.Instance).Count() != reached.Count)
                    violations.Enqueue("A fault was reported twice in round " + round + ".");
                if (reached.Any(fault => !raisedInRound.Any(each => ReferenceEquals(each.Fault, fault))))
                    violations.Enqueue("A fault that was not raised was reported in round " + round + ".");
                if (raisedInRound.Any(each => each.BeforeDispose && !reached.Any(fault => ReferenceEquals(fault, each.Fault))))
                    violations.Enqueue("A fault raised before Dispose was lost in round " + round + ".");
            }
        }
    }

    private static Action[] Uses(OahuTestLoop loop) =>
    [
        loop.Run, () => loop.Run(() => { }), () => loop.RunUntil(Task.CompletedTask),
        () => loop.RunUntil(() => Task.CompletedTask), () => loop.TakeFault(), loop.ThrowIfFaulted,
    ];

    // Every fault of this type equals every other.
    private sealed class EqualFault(string message) : Exception(message)
    {
        public override bool Equals(object? obj) => obj is EqualFault;

        public override int GetHashCode() => 0;
    }

    private sealed class CreatesInConstructor
    {
        public CreatesInConstructor()
        {
            Loop = new OahuTestLoop(); Line = OahuTestLoopTests.Line();
        }

        public OahuTestLoop Loop { get; }

        public int Line { get; }
    }
}

// The pattern the documentation shows: the test loop is a field, disposed by the test class.
public sealed class OahuTestLoopFieldTests : IDisposable
{
    private readonly OahuTestLoop _loop = new();
    private readonly List<string> _log = [];

    [Fact]
    public void A_test_loop_in_a_field_runs_the_tests_work()
    {
        _loop.Run(() => _loop.Loop.Enqueue(new LoggingEntry("turn", _log)));

        Assert.Equal(["turn"], _log);
    }

    public void Dispose() => _loop.Dispose();
}

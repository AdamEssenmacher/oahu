using System.Diagnostics;
using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Testing;

// One collection with the field tests: a fault raised after a test loop is disposed fails the next test loop created in
// the process, so the tests that create test loops do not run in parallel.
[Collection(OahuTestLoopTests.Collection)]
public sealed class OahuTestLoopTests : IDisposable
{
    public const string Collection = "Oahu test loop";

    private readonly List<string> _log = [];
    private readonly List<OahuTestLoop> _loops = [];

    // Disposes the test loops the test kept, which a test that passes has disposed already. One that fails before it
    // disposes its test loop would otherwise leave it on the thread, and the next test's would throw for it.
    public void Dispose()
    {
        foreach (var loop in _loops)
            loop.Dispose();
    }

    private OahuTestLoop Keep(OahuTestLoop loop)
    {
        _loops.Add(loop);
        return loop;
    }

    private static int Line([CallerLineNumber] int line = 0) => line;

    private static string ThisFile([CallerFilePath] string path = "") => path;

    private static SynchronizationContext ContextOf(OahuTestLoop loop)
    {
        SynchronizationContext? context = null;
        loop.Run(() => context = SynchronizationContext.Current);
        return context!;
    }

    // Posts an InvalidOperationException with the message to the context from another thread, as async void work whose
    // await completed elsewhere does, and returns once it is posted. An async void method posts the exception that leaves
    // it to the context that was current when it started, at once as it throws, so one that throws before it awaits
    // anything incomplete has posted it before the other thread ends. Completing a task such a method awaits would not
    // do: the runtime may run the code after that await later, on the thread pool.
    private static void PostAsyncVoidException(SynchronizationContext context, string message)
    {
        async void Handler()
        {
            await Task.CompletedTask;
            throw new InvalidOperationException(message);
        }

        OtherThread.Run(() =>
        {
            SynchronizationContext.SetSynchronizationContext(context);
            Handler();
        });
    }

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

        var thrown = Assert.Throws<ArgumentException>(() => loop.RunUntil(async () =>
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
            "timeout", () => loop.RunUntil(() => Task.CompletedTask, TimeSpan.FromSeconds(-1)));
    }

    [Fact]
    public void A_fault_in_a_turn_fails_the_run_with_the_end_of_the_app_which_carries_the_fault()
    {
        var loop = Keep(new OahuTestLoop());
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
        var loop = Keep(new OahuTestLoop());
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
        var loop = Keep(new OahuTestLoop());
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
        var loop = Keep(new OahuTestLoop());
        OtherThread.Catch(loop.Loop.Drain);
        OtherThread.Catch(loop.Loop.Drain);

        var thrown = Assert.Throws<OahuFaultException>(loop.Dispose);

        Assert.StartsWith("The test loop was disposed with 2 faults", thrown.Message);
        Assert.Equal(2, Assert.IsType<AggregateException>(thrown.InnerException).InnerExceptions.Count);
    }

    [Fact]
    public void Disposing_frees_the_thread_for_a_new_test_loop()
    {
        var first = Keep(new OahuTestLoop());
        first.Dispose();

        Assert.Null(OahuLoop.ForCurrentThread);
        using var second = new OahuTestLoop();
        Assert.Same(second.Loop, OahuLoop.ForCurrentThread);
        first.Dispose();
    }

    [Fact]
    public void Disposing_drops_the_work_still_posted_and_what_is_posted_afterwards()
    {
        var loop = Keep(new OahuTestLoop());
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
    public void A_test_loop_left_undisposed_is_named_and_disposed_by_the_next_one_which_throws_once()
    {
        var leaked = Keep(new OahuTestLoop()); var line = Line();

        var thrown = Assert.Throws<InvalidOperationException>(() => new OahuTestLoop());

        Assert.Equal(
            "This thread had an Oahu test loop that was not disposed. It was created at " + ThisFile() + ":line " +
            line + ", in " + nameof(A_test_loop_left_undisposed_is_named_and_disposed_by_the_next_one_which_throws_once) +
            ". It is disposed now, so the next test loop created on this thread works. Dispose each test loop when " +
            "its test ends, as the documentation of OahuTestLoop shows.",
            thrown.Message);
        Assert.Null(thrown.InnerException);
        Assert.Null(OahuLoop.ForCurrentThread);
        Assert.Throws<ObjectDisposedException>(leaked.Run);

        using var next = new OahuTestLoop();
        Assert.Same(next.Loop, OahuLoop.ForCurrentThread);
        leaked.Dispose();
    }

    [Fact]
    public void A_leaked_test_loops_fault_is_carried_by_the_exception_that_names_it()
    {
        var leaked = Keep(new OahuTestLoop());
        OtherThread.Catch(leaked.Loop.Drain);

        var thrown = Assert.Throws<InvalidOperationException>(() => new OahuTestLoop());

        Assert.Contains("off its thread", Assert.IsType<OahuFaultException>(thrown.InnerException).Message);
        using var next = new OahuTestLoop();
    }

    [Fact]
    public void A_test_loop_created_in_a_constructor_or_field_initializer_is_named_by_file_and_line()
    {
        var inConstructor = new CreatesInConstructor();
        var constructorMessage = Assert.Throws<InvalidOperationException>(() => new OahuTestLoop()).Message;
        var inField = new CreatesInField();
        var fieldMessage = Assert.Throws<InvalidOperationException>(() => new OahuTestLoop()).Message;

        Assert.StartsWith(
            "This thread had an Oahu test loop that was not disposed. It was created at " + ThisFile() + ":line " +
            inConstructor.Line + ". It is disposed now",
            constructorMessage);
        Assert.StartsWith(
            "This thread had an Oahu test loop that was not disposed. It was created at " + ThisFile() + ":line " +
            inField.Line + ", in " + nameof(CreatesInField.Loop) + ". It is disposed now",
            fieldMessage);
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
        var loop = Keep(new OahuTestLoop());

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
                     () => loop.RunUntil(() => Task.CompletedTask), () => loop.TakeFault(),
                     () => loop.TryTakeFault(out _), loop.ThrowIfFaulted,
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

    [Fact]
    public void Run_with_a_lambda_that_returns_a_task_starts_it_and_does_not_wait_for_it()
    {
        using var loop = new OahuTestLoop();
        var gate = new TaskCompletionSource();
        Task? task = null;

        async Task Work()
        {
            await gate.Task;
            _log.Add("resumed");
        }

        // As a view model's method usually is: it returns a task and is not itself declared async here, so the
        // compiler does not warn that the task is not awaited.
        Task Start() => Work();

        loop.Run(() => Start());
        loop.Run(() => task = Work());

        Assert.Empty(_log);
        Assert.False(task!.IsCompleted);
        gate.SetResult();
        loop.Run();
        Assert.Equal(["resumed", "resumed"], _log);
    }

    [Fact]
    public void An_async_lambda_passed_to_Run_is_async_void_and_its_exception_is_thrown_by_the_run_that_reaches_it()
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
        Assert.StartsWith("The task did not complete within 00:00:00.2000000. The test loop was still running", thrown.Message);
    }

    [Fact]
    public void Run_fails_rather_than_hang_when_posted_work_posts_more_work_forever()
    {
        using var loop = new OahuTestLoop { Timeout = TimeSpan.FromMilliseconds(200) };
        var watch = Stopwatch.StartNew();
        void Again() => loop.Dispatcher.TryPost(Again);
        loop.Dispatcher.TryPost(Again);

        var thrown = Assert.Throws<TimeoutException>(loop.Run);
        var withWork = Assert.Throws<TimeoutException>(() => loop.Run(() => { }));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), "It took " + watch.Elapsed + ".");
        Assert.StartsWith("The work posted to the test loop's thread did not run out within 00:00:00.2000000", thrown.Message);
        Assert.Equal(thrown.Message, withWork.Message);
    }

    [Fact]
    public void The_default_timeout_is_ten_seconds()
    {
        using var loop = new OahuTestLoop();

        Assert.Equal(TimeSpan.FromSeconds(10), loop.Timeout);
    }

    [Fact]
    public void Running_posted_work_from_inside_work_the_test_loop_runs_is_refused()
    {
        using var loop = new OahuTestLoop();
        var refused = new List<Exception?>();
        loop.Loop.Enqueue(new LoggingEntry("entry", _log, () =>
        {
            refused.Add(Record.Exception(loop.Run));
            refused.Add(Record.Exception(() => loop.Run(() => _log.Add("never"))));
            refused.Add(Record.Exception(() => loop.RunUntil(Task.CompletedTask)));
            refused.Add(Record.Exception(() => loop.RunUntil(() => Task.CompletedTask)));
        }));
        loop.Dispatcher.TryPost(() => _log.Add("posted"));

        loop.Run();

        Assert.Equal(["entry", "posted"], _log);
        Assert.Equal(4, refused.Count);
        foreach (var each in refused)
        {
            Assert.StartsWith(
                "An Oahu test loop cannot run posted work from inside work it is running",
                Assert.IsType<InvalidOperationException>(each).Message);
        }

        Assert.False(loop.IsFaulted);
    }

    [Fact]
    public void Running_posted_work_from_inside_a_turn_the_test_did_not_start_with_the_test_loop_is_refused()
    {
        using var loop = new OahuTestLoop();
        Exception? refused = null;
        loop.Loop.Enqueue(new LoggingEntry("entry", _log, () => refused = Record.Exception(loop.Run)));

        loop.Loop.Drain();

        Assert.IsType<InvalidOperationException>(refused);
        loop.Run();
    }

    [Fact]
    public void ThrowIfFaulted_throws_a_fault_once_as_a_run_would_and_then_disposing_throws_nothing()
    {
        var loop = Keep(new OahuTestLoop());
        loop.ThrowIfFaulted();
        OtherThread.Catch(loop.Loop.Drain);

        var end = Assert.Throws<OahuFaultException>(loop.ThrowIfFaulted);

        var fault = Assert.IsType<OahuFaultException>(end.InnerException);
        Assert.Equal("An Oahu fault ended the app: AdamE.Oahu.OahuFaultException: " + fault.Message, end.Message);
        loop.ThrowIfFaulted();
        loop.Run();
        Assert.False(loop.TryTakeFault(out _));
        loop.Dispose();
    }

    [Fact]
    public void TryTakeFault_takes_a_waiting_fault_and_says_when_there_is_none()
    {
        var loop = Keep(new OahuTestLoop());
        Assert.False(loop.TryTakeFault(out var none));
        Assert.Null(none);
        OtherThread.Catch(loop.Loop.Drain);

        Assert.True(loop.TryTakeFault(out var fault));

        Assert.Contains("off its thread", Assert.IsType<OahuFaultException>(fault).Message);
        Assert.False(loop.TryTakeFault(out _));
        loop.Run();
        loop.Dispose();
    }

    [Fact]
    public void An_exception_from_async_void_work_that_no_run_reached_is_thrown_by_Dispose()
    {
        var loop = Keep(new OahuTestLoop());

        PostAsyncVoidException(ContextOf(loop), "The handler broke.");

        var thrown = Assert.Throws<OahuFaultException>(loop.Dispose);

        Assert.Equal(
            "The test loop was disposed with an exception from async void work that no run threw: " +
            "System.InvalidOperationException: The handler broke.",
            thrown.Message);
        Assert.Equal("The handler broke.", Assert.IsType<InvalidOperationException>(thrown.InnerException).Message);
    }

    [Fact]
    public void An_exception_from_async_void_work_is_thrown_once_by_ThrowIfFaulted_or_by_a_run()
    {
        var loop = Keep(new OahuTestLoop());
        var context = ContextOf(loop);

        PostAsyncVoidException(context, "first");
        PostAsyncVoidException(context, "second");

        var first = Assert.Throws<InvalidOperationException>(loop.ThrowIfFaulted);
        var second = Assert.Throws<InvalidOperationException>(loop.Run);
        loop.ThrowIfFaulted();
        loop.Run();
        loop.Dispose();

        Assert.Equal(["first", "second"], new[] { first.Message, second.Message }.Order());
        Assert.NotEqual(first.Message, second.Message);
    }

    [Fact]
    public void Disposing_with_a_fault_and_an_exception_from_async_void_work_throws_them_together()
    {
        var loop = Keep(new OahuTestLoop());

        PostAsyncVoidException(ContextOf(loop), "The handler broke.");
        OtherThread.Catch(loop.Loop.Drain);

        var thrown = Assert.Throws<OahuFaultException>(loop.Dispose);

        Assert.StartsWith(
            "The test loop was disposed with 2 faults and exceptions from async void work that were neither thrown " +
            "nor taken. The first is ",
            thrown.Message);
        Assert.Equal(2, Assert.IsType<AggregateException>(thrown.InnerException).InnerExceptions.Count);
    }

    [Fact]
    public void A_fault_raised_after_disposal_fails_the_next_test_loop_created_once_naming_where_its_loop_was_created()
    {
        var loop = Keep(new OahuTestLoop()); var line = Line();
        loop.Dispose();
        var caught = OtherThread.Catch(loop.Loop.Drain);

        var thrown = Assert.IsType<OahuFaultException>(OtherThread.Catch(() => new OahuTestLoop()));

        Assert.Equal(
            "A fault was raised on an Oahu test loop after it was disposed, so it fails the next test loop created " +
            "instead. That test loop was created at " + ThisFile() + ":line " + line + ", in " +
            nameof(A_fault_raised_after_disposal_fails_the_next_test_loop_created_once_naming_where_its_loop_was_created) +
            ". The fault: AdamE.Oahu.OahuFaultException: " + caught!.Message,
            thrown.Message);
        Assert.Equal(caught.Message, Assert.IsType<OahuFaultException>(thrown.InnerException).Message);
        using var next = new OahuTestLoop();
    }

    [Fact]
    public void Several_faults_raised_after_disposal_fail_the_next_test_loop_together()
    {
        var first = Keep(new OahuTestLoop());
        first.Dispose();
        var second = Keep(new OahuTestLoop());
        second.Dispose();
        OtherThread.Catch(first.Loop.Drain);
        OtherThread.Catch(second.Loop.Drain);

        var thrown = Assert.Throws<OahuFaultException>(() => new OahuTestLoop());

        Assert.StartsWith("2 faults were raised on Oahu test loops after they were disposed. The first: ", thrown.Message);
        Assert.Equal(2, Assert.IsType<AggregateException>(thrown.InnerException).InnerExceptions.Count);
        using var next = new OahuTestLoop();
    }

    [Fact]
    public void ThrowIfFaulted_throws_faults_before_exceptions_from_async_void_work()
    {
        var loop = Keep(new OahuTestLoop());

        PostAsyncVoidException(ContextOf(loop), "The handler broke.");
        OtherThread.Catch(loop.Loop.Drain);

        Assert.Throws<OahuFaultException>(loop.ThrowIfFaulted);
        Assert.Throws<InvalidOperationException>(loop.ThrowIfFaulted);
        loop.ThrowIfFaulted();
        loop.Run();
        loop.Dispose();
    }

    [Fact]
    public void An_exception_from_async_void_work_posted_after_disposal_fails_the_next_test_loop_created()
    {
        var loop = Keep(new OahuTestLoop()); var line = Line();
        var context = ContextOf(loop);

        loop.Dispose();
        PostAsyncVoidException(context, "The handler broke late.");

        var thrown = Assert.Throws<OahuFaultException>(() => new OahuTestLoop());

        Assert.Equal(
            "An exception from async void work was posted to an Oahu test loop after it was disposed, so it fails the " +
            "next test loop created instead. That test loop was created at " + ThisFile() + ":line " + line + ", in " +
            nameof(An_exception_from_async_void_work_posted_after_disposal_fails_the_next_test_loop_created) +
            ". The fault: System.InvalidOperationException: The handler broke late.",
            thrown.Message);
        Assert.IsType<InvalidOperationException>(thrown.InnerException);
        using var next = new OahuTestLoop();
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

    private sealed class CreatesInField
    {
        public readonly OahuTestLoop Loop = new(); public readonly int Line = OahuTestLoopTests.Line();
    }
}

// The pattern the documentation shows: the test loop is a field, disposed by the test class.
[Collection(OahuTestLoopTests.Collection)]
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

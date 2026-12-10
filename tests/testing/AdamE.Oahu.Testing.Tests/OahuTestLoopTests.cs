using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Testing.Tests;

/// <summary>The rules of the test loop: work waits, the three runs, exceptions, the time limit, the end and threads.</summary>
public sealed class OahuTestLoopTests
{
    /// <summary>The context a run of <paramref name="test"/> installs, which posts to the test loop.</summary>
    private static SynchronizationContext ContextOf(OahuTestLoop test)
    {
        SynchronizationContext? context = null;
        Action capture = () => context = SynchronizationContext.Current;
        test.Run(capture);
        return context!;
    }

    // Work waits.

    [Fact]
    public void Nothing_is_delivered_or_run_before_a_run()
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        var observer = new Observer<int>();
        source.Subscribe(observer);
        var ran = false;

        ContextOf(test).Post(_ => ran = true, null);
        source.Set(1);

        Assert.Equal([0], observer.Values);
        Assert.False(ran);
        test.RunPosted();
        Assert.Equal([0, 1], observer.Values);
        Assert.True(ran);
        test.Finish();
    }

    [Fact]
    public void Work_posted_on_any_thread_runs_on_the_test_thread_in_the_order_posted()
    {
        using var test = new OahuTestLoop();
        var context = ContextOf(test);
        var log = new List<(string Name, int Thread)>();
        void Log(string name) => log.Add((name, Environment.CurrentManagedThreadId));

        context.Post(_ => Log("first"), null);
        Assert.Null(OnOtherThread(() => context.Post(_ => Log("second"), null)));
        context.Post(_ => Log("third"), null);
        test.RunPosted();

        Assert.Equal(["first", "second", "third"], log.Select(entry => entry.Name));
        Assert.All(log, entry => Assert.Equal(Environment.CurrentManagedThreadId, entry.Thread));
        test.Finish();
    }

    // Three runs.

    [Fact]
    public void RunPosted_runs_until_the_queue_is_empty_including_work_that_queues_work()
    {
        using var test = new OahuTestLoop();
        var context = ContextOf(test);
        var total = new StateSource<int>(0);
        var shown = new StateSource<string>("0");
        var shownObserver = new Observer<string>();
        shown.Subscribe(shownObserver);
        total.Subscribe(new Observer<int>(value => shown.Set(value.ToString())));
        var posts = 0;

        context.Post(_ => { posts++; context.Post(_ => posts++, null); }, null);
        total.Set(5);
        test.RunPosted();

        Assert.Equal(["0", "5"], shownObserver.Values);
        Assert.Equal(2, posts);
        test.Finish();
    }

    [Fact]
    public void Run_calls_the_action_as_the_UI_thread_then_runs_what_it_queued()
    {
        using var test = new OahuTestLoop();
        var title = new StateSource<string>("");
        var observer = new Observer<string>();
        title.Subscribe(observer);

        test.Run(() => title.Set("Saved"));

        Assert.Equal(["", "Saved"], observer.Values);
        test.Finish();
    }

    [Fact]
    public void Run_runs_async_code_that_awaits_Task_Yield_on_the_test_thread()
    {
        using var test = new OahuTestLoop();
        var count = new StateSource<int>(0);
        var observer = new Observer<int>();
        count.Subscribe(observer);
        var threads = new List<int>();

        test.Run(async () =>
        {
            count.Set(1);
            await Task.Yield();
            threads.Add(Environment.CurrentManagedThreadId);
            count.Set(2);
        });

        Assert.Equal([0, 1, 2], observer.Values);
        Assert.Equal([Environment.CurrentManagedThreadId], threads);
        test.Finish();
    }

    [Fact]
    public void Run_waits_for_async_code_that_awaits_a_task_completed_on_another_thread()
    {
        using var test = new OahuTestLoop();
        var count = new StateSource<int>(0);
        var observer = new Observer<int>();
        count.Subscribe(observer);
        Thread? completer = null;

        test.Run(async () =>
        {
            var loaded = new TaskCompletionSource<int>();
            completer = new Thread(() => loaded.SetResult(42));
            completer.Start();
            count.Set(await loaded.Task);
        });

        completer!.Join();
        Assert.Equal([0, 42], observer.Values);
        test.Finish();
    }

    [Fact]
    public void Run_throws_what_the_async_code_threw_as_itself()
    {
        using var test = new OahuTestLoop();

        var thrown = Assert.Throws<InvalidOperationException>(() => test.Run(async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException("Load failed.");
        }));
        Assert.Equal("Load failed.", thrown.Message);

        Assert.ThrowsAny<OperationCanceledException>(() => test.Run(async () =>
        {
            await Task.Yield();
            throw new OperationCanceledException();
        }));
        test.Finish();
    }

    [Fact]
    public void Saving_sets_the_title()
    {
        using var test = new OahuTestLoop();
        var editor = new Editor();

        test.Run(editor.SaveAsync);

        Assert.Equal("Saved", editor.Title.Current);
        test.Finish();
    }

    // A run throws what work throws.

    [Fact]
    public void An_observer_that_throws_makes_the_run_throw_the_fault_and_Finish_then_passes()
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        var broken = new InvalidOperationException("The observer broke.");
        source.Subscribe(new Observer<int>(value =>
        {
            if (value == 1)
                throw broken;
        }));

        var fault = Assert.Throws<OahuFaultException>(() => test.Run(() => source.Set(1)));

        Assert.Same(broken, fault.InnerException);
        test.Finish();
    }

    [Fact]
    public void When_queued_work_throws_the_rest_of_the_queue_and_later_posts_are_dropped()
    {
        using var test = new OahuTestLoop();
        var context = ContextOf(test);
        var ran = new List<string>();

        context.Post(_ => throw new InvalidOperationException("Posted work broke."), null);
        context.Post(_ => ran.Add("queued behind it"), null);
        var thrown = Assert.Throws<InvalidOperationException>(test.RunPosted);
        context.Post(_ => ran.Add("posted later"), null);

        Assert.Equal("Posted work broke.", thrown.Message);
        Assert.Throws<ObjectDisposedException>(test.RunPosted);
        test.Finish();
        Assert.Empty(ran);
    }

    [Fact]
    public void An_exception_from_the_test_s_own_call_leaves_the_queue_and_the_test_loop_usable()
    {
        using var test = new OahuTestLoop();
        var ran = 0;
        ContextOf(test).Post(_ => ran++, null);
        Func<Task> throwsAtOnce = () => throw new ArgumentException("Bad input.");

        Action throwsToo = () => throw new InvalidOperationException("Own.");

        Assert.Throws<InvalidOperationException>(() => test.Run(throwsToo));
        Assert.Throws<ArgumentException>(() => test.Run(throwsAtOnce));

        Assert.Equal(0, ran);
        test.RunPosted();
        Assert.Equal(1, ran);
        test.Finish();
    }

    [Fact]
    public void An_observer_feedback_cycle_raises_a_loop_fault_during_the_run()
    {
        using var test = new OahuTestLoop();
        var events = new EventSource<int>();
        var delivered = 0;
        using var subscription = events.Subscribe(new Observer<int>(value =>
        {
            if (++delivered <= 110)
                events.Publish(value);
        }));

        var end = Assert.Throws<OahuFaultException>(() => test.Run(() => events.Publish(1)));
        Assert.Contains("100 rounds", end.Message);
        Assert.Contains(nameof(EventSource<int>), end.Message);
        Assert.Equal(100, delivered);
        test.Finish();
    }

    // Time limit.

    [Fact]
    public void A_run_that_waits_longer_than_RunTimeout_throws_TimeoutException()
    {
        using var test = new OahuTestLoop();
        Assert.Equal(TimeSpan.FromSeconds(10), test.RunTimeout);
        test.RunTimeout = TimeSpan.FromMilliseconds(50);
        var never = new TaskCompletionSource();

        Assert.Throws<TimeoutException>(() => test.Run(() => never.Task));
    }

    [Fact]
    public void The_time_of_the_test_s_own_call_counts()
    {
        using var test = new OahuTestLoop { RunTimeout = TimeSpan.FromMilliseconds(50) };
        Action slow = () => Thread.Sleep(200);

        Assert.Throws<TimeoutException>(() => test.Run(slow));
    }

    [Fact]
    public void An_observer_that_outlasts_the_deadline_and_faults_makes_Run_throw_the_fault_once()
    {
        using var test = new OahuTestLoop();
        var source = new EventSource<int>();
        var broken = new FormatException("The observer failed.");
        var ran = false;
        using var subscription = source.Subscribe(new Observer<int>(_ =>
        {
            SynchronizationContext.Current!.Post(_ => ran = true, null);
            // Set the short deadline once delivery starts so a slow machine cannot time out before the observer runs.
            test.RunTimeout = TimeSpan.FromMilliseconds(20);
            Thread.Sleep(100);
            throw broken;
        }));

        var fault = Assert.Throws<OahuFaultException>(() => test.Run(() => source.Publish(1)));

        Assert.Same(broken, fault.InnerException);
        Assert.False(ran);
        Assert.Throws<ObjectDisposedException>(test.RunPosted);
        test.Finish();
    }

    [Fact]
    public void What_a_task_throws_is_thrown_after_the_queue_has_emptied()
    {
        using var test = new OahuTestLoop();
        var ran = false;

        Assert.Throws<ArgumentException>(() => test.Run(async () =>
        {
            SynchronizationContext.Current!.Post(_ => ran = true, null);
            await Task.Yield();
            throw new ArgumentException("The task failed.");
        }));

        Assert.True(ran);
        test.RunPosted();
        test.Finish();
    }

    [Fact]
    public void After_a_run_timed_out_the_test_loop_is_over()
    {
        using var test = new OahuTestLoop { RunTimeout = TimeSpan.FromMilliseconds(50) };
        var late = new TaskCompletionSource();
        Assert.Throws<TimeoutException>(() => test.Run(() => late.Task));

        late.SetResult();

        Assert.Throws<ObjectDisposedException>(test.RunPosted);
        test.Finish();
    }

    // The test loop is disposed on its own thread, or on another one, where an async test can resume after the run.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_task_that_is_still_incomplete_does_not_keep_a_timed_out_loop_alive(bool awaitTask, bool disposedElsewhere)
    {
        var unfinished = new TaskCompletionSource();
        var loop = TimeOutAndDispose(awaitTask ? async () => await unfinished.Task : () => unfinished.Task, disposedElsewhere);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(loop.IsAlive);
        Assert.False(unfinished.Task.IsCompleted);
        unfinished.SetResult();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference TimeOutAndDispose(Func<Task> asyncCode, bool elsewhere)
    {
        var test = new OahuTestLoop { RunTimeout = TimeSpan.FromMilliseconds(50) };
        Assert.Throws<TimeoutException>(() => test.Run(asyncCode));
        if (elsewhere)
            Assert.Null(OnOtherThread(test.Dispose));
        else
            test.Dispose();
        return new WeakReference(test);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RunTimeout_must_be_positive(int milliseconds)
    {
        using var test = new OahuTestLoop();

        Assert.Throws<ArgumentOutOfRangeException>(() => test.RunTimeout = TimeSpan.FromMilliseconds(milliseconds));
        Assert.Equal(TimeSpan.FromSeconds(10), test.RunTimeout);
    }

    [Fact]
    public void A_RunTimeout_that_is_refused_is_refused_without_reading_the_culture_of_the_thread()
    {
        using var test = new OahuTestLoop();
        Exception? thrown = null;

        // The runtime's check writes the two time spans into its message as it throws, and writes a time span with no
        // culture: a culture that cannot be read does not stop it. A culture is the app's, and can throw or block.
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new UnreadableCulture();
        try
        {
            test.RunTimeout = TimeSpan.FromSeconds(-1);
        }
        catch (Exception exception)
        {
            thrown = exception;
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }

        var refused = Assert.IsType<ArgumentOutOfRangeException>(thrown);
        Assert.StartsWith("value ('-00:00:01') must be greater than '00:00:00'.", refused.Message, StringComparison.Ordinal);
    }

    private sealed class UnreadableCulture() : System.Globalization.CultureInfo(string.Empty)
    {
        public override System.Globalization.NumberFormatInfo NumberFormat
        {
            get => throw new InvalidOperationException("The culture's number format was read.");
            set => throw new InvalidOperationException("The culture's number format was set.");
        }

        public override System.Globalization.DateTimeFormatInfo DateTimeFormat
        {
            get => throw new InvalidOperationException("The culture's date format was read.");
            set => throw new InvalidOperationException("The culture's date format was set.");
        }

        public override object? GetFormat(Type? formatType) =>
            throw new InvalidOperationException("The culture's format was read.");
    }

    [Fact]
    public void A_run_whose_queue_never_empties_throws_TimeoutException()
    {
        using var test = new OahuTestLoop();
        var context = ContextOf(test);
        test.RunTimeout = TimeSpan.FromMilliseconds(50);
        void Again(object? state) => context.Post(Again, null);

        context.Post(Again, null);

        Assert.Throws<TimeoutException>(test.RunPosted);
    }

    // Finish checks.

    [Fact]
    public void Finish_with_nothing_queued_ends_the_test_loop()
    {
        var test = new OahuTestLoop();

        test.Finish();

        using var next = new OahuTestLoop();
        next.Finish();
    }

    [Fact]
    public void Finish_throws_for_work_queued_and_never_run_and_still_ends_the_test_loop()
    {
        var test = new OahuTestLoop();
        ContextOf(test).Post(_ => { }, null);

        var thrown = Assert.Throws<InvalidOperationException>(test.Finish);

        Assert.Contains("never run", thrown.Message);
        Assert.Throws<ObjectDisposedException>(test.RunPosted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_fault_raised_on_another_thread_after_the_last_run_is_thrown_by_Finish(bool runTimesOut)
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        source.Subscribe(new Observer<int>());
        if (runTimesOut)
        {
            test.RunTimeout = TimeSpan.FromMilliseconds(50);
            var never = new TaskCompletionSource();
            Assert.Throws<TimeoutException>(() => test.Run(() => never.Task));
        }
        else
        {
            test.RunPosted();
        }

        var offThread = OnOtherThread(() => source.Set(1));
        var fault = Assert.Throws<OahuFaultException>(test.Finish);

        Assert.IsType<OahuFaultException>(offThread);
        Assert.Equal(offThread.Message, fault.InnerException!.Message);
        Assert.Throws<ObjectDisposedException>(test.RunPosted);
    }

    [Fact]
    public void Finish_throws_a_fault_no_run_threw_without_running_the_work_queued_before_it()
    {
        var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        source.Subscribe(new Observer<int>());
        test.RunPosted();
        var ran = false;
        ContextOf(test).Post(
            _ =>
            {
                ran = true;
                throw new ArgumentException("Left over.");
            },
            null);

        OnOtherThread(() => source.Set(1));

        Assert.Throws<OahuFaultException>(test.Finish);
        Assert.False(ran);
    }

    [Fact]
    public void A_posted_replay_fault_that_reaches_the_test_leaves_a_custom_input_watched_for_its_observer()
    {
        using var test = new OahuTestLoop();
        var input = new CustomState(1);
        var derived = OahuState.Derive(input, value => value * 2);
        var failure = new InvalidOperationException("Replay failed.");
        var subscription = derived.Subscribe(new Observer<int>(_ => throw failure));
        Assert.Equal(1, input.ActiveWatches);

        var fault = Assert.Throws<OahuFaultException>(test.RunPosted);

        Assert.Same(failure, fault.InnerException);
        Assert.True(test.Loop.IsFirstFaultDiagnostic(fault));

        // The test loop has ended its loop, and a loop that ends releases nothing: the subscription is the test's
        // to dispose, as it is in an app.
        Assert.Equal(1, input.ActiveWatches);
        subscription.Dispose();
        Assert.Equal(0, input.ActiveWatches);
        test.Finish();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_run_that_surfaces_a_replay_fault_before_the_post_frees_the_thread_for_another_test_loop(
        bool reachesDeadline)
    {
        using var test = new OahuTestLoop();
        var input = new CustomState(1);
        var derived = OahuState.Derive(input, value => value * 2);
        var failure = new InvalidOperationException("Replay failed.");
        var subscription = derived.Subscribe(new Observer<int>(_ => throw failure));
        Assert.Equal(1, input.ActiveWatches);

        OahuFaultException? direct = null;
        if (reachesDeadline)
            test.RunTimeout = TimeSpan.FromMilliseconds(1);
        var fault = Assert.Throws<OahuFaultException>(() => test.Run(() =>
        {
            if (!reachesDeadline)
            {
                direct = test.Loop.GetFirstFault()!;
                throw direct;
            }

            var clock = System.Diagnostics.Stopwatch.StartNew();
            SpinWait.SpinUntil(() => clock.Elapsed > test.RunTimeout);
        }));

        Assert.Same(failure, fault.InnerException);
        Assert.True(test.Loop.IsFirstFaultDiagnostic(fault));
        if (!reachesDeadline)
            Assert.Same(direct, fault);
        Assert.Equal(1, input.ActiveWatches);

        // Finishing the faulted test loop leaves a replacement loop on this thread usable, and the subscription
        // made on the first is still disposed there.
        using var replacement = new OahuTestLoop();
        test.Finish();
        using var replay = new StateSource<int>(0).Subscribe(new Observer<int>());
        subscription.Dispose();
        Assert.Equal(0, input.ActiveWatches);
        replacement.Finish();
    }

    [Fact]
    public void Only_the_first_fault_reaches_the_test()
    {
        var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        source.Subscribe(new Observer<int>(value =>
        {
            if (value != 0)
                throw new ArgumentException("First.");
        }));

        var fault = Assert.Throws<OahuFaultException>(() => test.Run(() => source.Set(1)));

        Assert.IsType<ArgumentException>(fault.InnerException);
        Assert.IsType<OahuFaultException>(OnOtherThread(() => source.Set(2)));
        test.Finish();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_first_raised_fault_wins_and_nothing_reads_it_on_the_way(bool finish)
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        var read = 0;
        var first = new CallbackMessageException(() => read++);
        Exception? workerFault = null;
        source.Subscribe(new Observer<int>(value =>
        {
            if (value == 1)
                throw first;
        }));

        test.RunPosted();
        var context = ContextOf(test);
        source.Set(1);

        // The host already queued this work behind the delivery turn. It raises a second fault
        // after the first observer ends delivery and before the test host surfaces the first fault.
        context.Post(_ => workerFault = OnOtherThread(() => source.Set(2)), null);

        // When the run should leave the end of the app for Finish, ordinary queued work aborts the run first.
        if (finish)
            context.Post(_ => throw new FormatException(), null);

        if (finish)
            Assert.Throws<FormatException>(test.RunPosted);
        var fault = Assert.Throws<OahuFaultException>(finish ? test.Finish : test.RunPosted);
        Assert.IsType<OahuFaultException>(workerFault);
        Assert.Same(first, fault.InnerException);
        Assert.Equal(0, read);
        if (!finish)
            test.Finish();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_run_that_throws_the_first_diagnostic_before_the_host_does_consumes_the_fault(bool queued)
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        source.Subscribe(new Observer<int>());
        var context = ContextOf(test);
        void ThrowDiagnostic() => throw test.Loop.GetFirstFault()!;
        if (queued)
            context.Post(_ => ThrowDiagnostic(), null);

        var offThread = OnOtherThread(() => source.Set(1));
        Assert.IsType<OahuFaultException>(offThread);
        var observed = Assert.Throws<OahuFaultException>(
            queued ? test.RunPosted : () => test.Run(ThrowDiagnostic));

        Assert.Same(test.Loop.GetFirstFault()!.InnerException, observed.InnerException);
        var ended = Assert.Throws<ObjectDisposedException>(test.RunPosted);
        Assert.Contains("this loop's first-fault diagnostic", ended.Message);
        test.Finish();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_diagnostic_from_another_loop_does_not_consume_this_loops_fault(bool finish)
    {
        var shared = new InvalidOperationException("Shared by both loops.");
        var observer = new Observer<int>(_ => throw shared);
        OahuFaultException foreign;
        using (var first = new OahuTestLoop())
        {
            new StateSource<int>(0).Subscribe(observer);
            foreign = Assert.Throws<OahuFaultException>(first.Finish);
        }

        using var second = new OahuTestLoop();
        new StateSource<int>(0).Subscribe(observer);
        void ThrowForeign() => throw foreign;
        Assert.Same(foreign, Assert.Throws<OahuFaultException>(() => second.Run(ThrowForeign)));

        var own = Assert.Throws<OahuFaultException>(finish ? second.Finish : second.RunPosted);
        Assert.NotSame(foreign, own);
        Assert.Same(shared, own.InnerException);
        Assert.Same(shared, foreign.InnerException);
        if (!finish)
            second.Finish();
    }

    private sealed class CallbackMessageException(Action reading) : Exception
    {
        public override string Message
        {
            get
            {
                reading();
                return "An observer failed.";
            }
        }
    }

    // Dispose.

    [Fact]
    public void Dispose_after_a_failing_body_does_not_throw_and_frees_the_thread()
    {
        static void FailingBody()
        {
            using var test = new OahuTestLoop();
            ContextOf(test).Post(_ => { }, null);
            throw new InvalidOperationException("The body failed.");
        }

        var thrown = Record.Exception(FailingBody);

        Assert.Equal("The body failed.", thrown!.Message);
        using var next = new OahuTestLoop();
        next.Finish();
    }

    // The supported pattern for an async test: the test stays synchronous, and its awaits run inside Run(Func<Task>),
    // so the test, and the dispose at the end of its using, stay on the test's thread. A test that fails there leaves
    // work that Finish would report; the dispose checks none of it, so the test's own exception is what is thrown, and
    // what the loop held is let go.
    [Fact]
    public void An_owner_dispose_after_a_failing_async_test_keeps_its_exception_and_lets_go_of_what_the_loop_held()
    {
        var source = new EventSource<object>(hold: 1);

        var (thrown, held, resumedOn) = FailAnAsyncTest(source);

        Assert.Equal("The test failed.", thrown!.Message);
        Assert.Equal(Environment.CurrentManagedThreadId, resumedOn);
        Assert.False(IsAliveAfterCollecting(held));
        GC.KeepAlive(source);
        using var next = new OahuTestLoop();
        next.Finish();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Exception? Thrown, WeakReference Held, int ResumedOn) FailAnAsyncTest(EventSource<object> source)
    {
        WeakReference? held = null;
        var resumedOn = -1;
        void Test()
        {
            using var test = new OahuTestLoop();
            test.Run(async () =>
            {
                // Always suspends, so the rest is posted to the run's context and comes back on the test's thread.
                await Task.Yield();
                resumedOn = Environment.CurrentManagedThreadId;
                held = PublishNew(source);
            });

            // Work left for Finish to report, had the test got that far.
            ContextOf(test).Post(_ => { }, null);
            throw new InvalidOperationException("The test failed.");
        }

        var thrown = Record.Exception(Test);
        return (thrown, held!, resumedOn);
    }

    [Fact]
    public void Dispose_does_nothing_a_second_time()
    {
        var test = new OahuTestLoop();
        test.Dispose();

        test.Dispose();

        Assert.Throws<ObjectDisposedException>(test.Finish);
    }

    // The context.

    [Fact]
    public void A_run_installs_the_test_loop_s_context_and_puts_the_caller_s_back()
    {
        var previous = SynchronizationContext.Current;
        var mine = new SynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(mine);
        try
        {
            using var test = new OahuTestLoop();
            Assert.Same(mine, SynchronizationContext.Current);

            var first = ContextOf(test);
            Assert.Same(mine, SynchronizationContext.Current);
            Action fails = () => throw new ArgumentException("Own.");
            Assert.Throws<ArgumentException>(() => test.Run(fails));
            Assert.Same(mine, SynchronizationContext.Current);

            Assert.NotSame(mine, first);
            Assert.Same(first, ContextOf(test));
            test.Finish();
            Assert.Same(mine, SynchronizationContext.Current);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public void Async_code_in_a_run_resumes_on_the_test_thread_when_the_thread_s_context_changed_after_creation()
    {
        var previous = SynchronizationContext.Current;
        try
        {
            using var test = new OahuTestLoop();
            SynchronizationContext.SetSynchronizationContext(null);
            var source = new StateSource<int>(0);
            var observer = new Observer<int>();
            source.Subscribe(observer);

            test.Run(async () =>
            {
                await Task.Yield();
                source.Set(1);
            });

            Assert.Equal([0, 1], observer.Values);
            test.Finish();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    // After the end.

    [Fact]
    public void A_post_after_the_end_is_dropped_and_a_fault_after_the_end_does_not_end_the_process()
    {
        var test = new OahuTestLoop();
        var context = ContextOf(test);
        var source = new StateSource<int>(0);
        source.Subscribe(new Observer<int>());
        test.Dispose();
        var ran = false;

        context.Post(_ => ran = true, null);
        var offThread = OnOtherThread(() => source.Set(1));

        Assert.IsType<OahuFaultException>(offThread);
        using var next = new OahuTestLoop();
        next.RunPosted();
        next.Finish();
        Assert.False(ran);
    }

    // Threads.

    // Only the thread that created the test loop ends it. A dispose on another thread, of the test loop or of its loop,
    // throws and ends nothing: the test's thread goes on running the test loop, and disposes it.
    [Fact]
    public void Runs_Finish_and_Dispose_on_another_thread_throw_and_leave_the_test_loop_as_it_was()
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        var observer = new Observer<int>();
        source.Subscribe(observer);
        Action[] calls =
        [
            test.RunPosted, () => test.Run(() => { }), () => test.Run(() => Task.CompletedTask), test.Finish,
            test.Dispose, test.Loop.Dispose,
        ];

        foreach (var call in calls)
            Assert.IsType<InvalidOperationException>(OnOtherThread(call));

        test.Run(() => source.Set(1));
        Assert.Equal([0, 1], observer.Values);
        test.Finish();
        test.Dispose();

        // A test loop that has ended has nothing left to change, so disposing it returns on any thread.
        Assert.Null(OnOtherThread(test.Dispose));
        Assert.Throws<ObjectDisposedException>(test.RunPosted);
        using var next = new OahuTestLoop();
        next.Finish();
    }

    // An async test sees a run time out or fault, which ends the test loop, then awaits outside a run and resumes on
    // another thread. Its using declaration disposes the test loop there, which returns: the test loop has already
    // ended, so nothing is left to change.
    [Theory]
    [InlineData("times out")]
    [InlineData("faults")]
    public async Task An_async_test_that_resumes_on_another_thread_after_a_run_ended_the_test_loop_disposes_it_there(string ends)
    {
        var testThread = Environment.CurrentManagedThreadId;
        using var test = new OahuTestLoop();
        if (ends == "times out")
        {
            // Only the run that is meant to time out has a short deadline.
            test.RunTimeout = TimeSpan.FromMilliseconds(50);
            var unfinished = new TaskCompletionSource();
            Assert.Throws<TimeoutException>(() => test.Run(() => unfinished.Task));
        }
        else
        {
            var source = new StateSource<int>(0);
            source.Subscribe(new Observer<int>(value =>
            {
                if (value == 1)
                    throw new InvalidOperationException("The observer broke.");
            }));
            Assert.Throws<OahuFaultException>(() => test.Run(() => source.Set(1)));
        }

        await OnANewThread();

        Assert.NotEqual(testThread, Environment.CurrentManagedThreadId);
    }

    // On the test's own thread, a dispose after a run ended the test loop completes the end, as it did before: Finish
    // then finds the test loop disposed.
    // The same on another thread, where an async test can resume, after each way a run ends the test loop.
    [Theory]
    [InlineData("times out")]
    [InlineData("faults")]
    [InlineData("runs queued work that throws")]
    public void A_dispose_on_another_thread_after_a_run_ended_the_test_loop_leaves_Finish_nothing_to_finish(string ends)
    {
        using var test = new OahuTestLoop();
        EndInARun(test, ends);

        Assert.Null(OnOtherThread(test.Dispose));

        Assert.Throws<ObjectDisposedException>(test.Finish);
    }

    // A run that ended the test loop leaves Finish to run, until the test loop is disposed.
    [Theory]
    [InlineData("times out")]
    [InlineData("faults")]
    [InlineData("runs queued work that throws")]
    public void Finish_runs_after_a_run_that_ended_the_test_loop(string ends)
    {
        using var test = new OahuTestLoop();
        EndInARun(test, ends);

        Assert.Null(Record.Exception(test.Finish));
    }

    private static void EndInARun(OahuTestLoop test, string ends)
    {
        switch (ends)
        {
            case "times out":
                test.RunTimeout = TimeSpan.FromMilliseconds(50);
                var unfinished = new TaskCompletionSource();
                Assert.Throws<TimeoutException>(() => test.Run(() => unfinished.Task));
                break;
            case "faults":
                var source = new StateSource<int>(0);
                source.Subscribe(new Observer<int>(value =>
                {
                    if (value == 1)
                        throw new InvalidOperationException("The observer broke.");
                }));
                Assert.Throws<OahuFaultException>(() => test.Run(() => source.Set(1)));
                break;
            default:
                Assert.Throws<InvalidCastException>(() =>
                    test.Run(() => SynchronizationContext.Current!.Post(_ => throw new InvalidCastException(), null)));
                break;
        }
    }

    [Fact]
    public void A_dispose_after_a_run_that_timed_out_leaves_Finish_nothing_to_finish()
    {
        using var test = new OahuTestLoop { RunTimeout = TimeSpan.FromMilliseconds(50) };
        var unfinished = new TaskCompletionSource();
        Assert.Throws<TimeoutException>(() => test.Run(() => unfinished.Task));

        test.Dispose();

        Assert.Throws<ObjectDisposedException>(test.Finish);
    }

    // A run that times out, or queued work that throws, ends the test loop and disposes its loop on the test's thread
    // at once: what the loop held is dropped, and the thread can have another test loop.
    [Fact]
    public void A_run_that_times_out_drops_what_the_loop_holds_and_frees_the_thread_for_another_test_loop()
    {
        using var test = new OahuTestLoop { RunTimeout = TimeSpan.FromMilliseconds(50) };
        var source = new EventSource<object>(hold: 1);
        var held = PublishNew(source);
        var unfinished = new TaskCompletionSource();

        Assert.Throws<TimeoutException>(() => test.Run(() => unfinished.Task));

        Assert.False(IsAliveAfterCollecting(held));
        GC.KeepAlive(source);
        using (var next = new OahuTestLoop())
            next.Finish();
        unfinished.SetResult();
    }

    [Fact]
    public void Queued_work_that_throws_drops_what_the_loop_holds_and_frees_the_thread_for_another_test_loop()
    {
        using var test = new OahuTestLoop();
        var source = new EventSource<object>(hold: 1);
        var held = PublishNew(source);

        Assert.Throws<InvalidCastException>(() =>
            test.Run(() => SynchronizationContext.Current!.Post(_ => throw new InvalidCastException(), null)));

        Assert.False(IsAliveAfterCollecting(held));
        GC.KeepAlive(source);
        using (var next = new OahuTestLoop())
            next.Finish();
    }

    [Fact]
    public void A_run_inside_a_run_throws()
    {
        using var test = new OahuTestLoop();

        Assert.Throws<InvalidOperationException>(() => test.Run(test.RunPosted));
        Assert.Throws<InvalidOperationException>(() => test.Run(() => test.Run(() => Task.CompletedTask)));

        test.Finish();
    }

    // A worker that disposes the test loop inside a run's action: the dispose throws on the worker and ends nothing, the
    // action's own exception reaches the test, and the dispose on the test's thread lets go of what the loop held.
    [Fact]
    public void A_dispose_by_a_worker_inside_a_run_throws_there_and_the_test_keeps_the_actions_exception()
    {
        using var test = new OahuTestLoop();
        var source = new EventSource<object>(hold: 1);
        var held = PublishNew(source);
        Exception? onWorker = null;
        void Action()
        {
            onWorker = OnOtherThread(test.Dispose);
            throw new FormatException("The action failed.");
        }

        var thrown = Record.Exception(() => test.Run(Action));

        Assert.Equal("The action failed.", Assert.IsType<FormatException>(thrown).Message);
        Assert.IsType<InvalidOperationException>(onWorker);
        Assert.True(IsAliveAfterCollecting(held));
        test.Run(() => { });

        test.Dispose();

        Assert.False(IsAliveAfterCollecting(held));
        GC.KeepAlive(source);
        Assert.Throws<ObjectDisposedException>(test.RunPosted);
        using var next = new OahuTestLoop();
        next.Finish();
    }

    [Fact]
    public void Finish_and_Dispose_inside_running_work_throw()
    {
        using var test = new OahuTestLoop();

        Assert.Throws<InvalidOperationException>(() => test.Run(test.Finish));
        Assert.Throws<InvalidOperationException>(() => test.Run(test.Dispose));
        ContextOf(test).Post(_ => test.Dispose(), null);
        Assert.Throws<InvalidOperationException>(test.RunPosted);

        test.Finish();
    }

    [Fact]
    public void Send_runs_at_once_on_the_test_thread_and_is_not_supported_from_another()
    {
        using var test = new OahuTestLoop();
        var context = ContextOf(test);
        var ran = false;

        context.Send(_ => ran = true, null);

        Assert.True(ran);
        Assert.IsType<NotSupportedException>(OnOtherThread(() => context.Send(_ => { }, null)));
        test.Finish();
    }

    private const string AbandonedMessage =
        "Dispose was called on a thread other than the one that created the test loop, and the test loop has not " +
        "ended. Dispose it on its creating thread outside a run. If that thread still records this test loop, " +
        "the next test loop created there outside one of its runs will dispose it. Keep the test method synchronous, " +
        "and give its async code to Run(Func<Task>).";

    // An async test that awaits outside a run resumes on another thread, and its using declaration's dispose is refused
    // there. Its test loop stays its thread's loop until that thread creates the next test loop, which disposes it on
    // that thread, and the thread goes on with the new one.
    [Fact]
    public void An_async_test_whose_dispose_is_refused_elsewhere_leaves_its_test_loop_for_the_thread_s_next_test_loop()
    {
        OahuTestLoop? abandoned = null;
        Exception? thrown = null;
        using var done = new ManualResetEventSlim();
        async Task AsyncTest()
        {
            using var test = new OahuTestLoop();
            abandoned = test;
            await OnANewThread();
        }

        async Task Catching()
        {
            try
            {
                // Not back on the test's worker, which waits below for this to finish: with one worker, the
                // continuation would wait for it.
                await AsyncTest().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                thrown = exception;
            }
            finally
            {
                done.Set();
            }
        }

        _ = Catching();
        done.Wait(TestContext.Current.CancellationToken);

        Assert.Equal(AbandonedMessage, Assert.IsType<InvalidOperationException>(thrown).Message);
        using var next = new OahuTestLoop();
        Assert.Throws<ObjectDisposedException>(abandoned!.Finish);
        var source = new StateSource<int>(0);
        var observer = new Observer<int>();
        source.Subscribe(observer);
        next.Run(() => source.Set(1));
        Assert.Equal([0, 1], observer.Values);
        next.Finish();
    }

    // What the abandoned test loop's loop held, and the work posted to it, wait for its thread's next test loop, which
    // drops them as it disposes that loop.
    [Fact]
    public void What_an_abandoned_test_loop_held_is_let_go_when_its_thread_s_next_test_loop_disposes_it()
    {
        var source = new EventSource<object>(hold: 1);
        using var first = new OahuTestLoop();
        var held = PublishNew(source);
        var queued = PostNew(ContextOf(first));

        Assert.Equal(AbandonedMessage, Assert.IsType<InvalidOperationException>(OnOtherThread(first.Dispose)).Message);
        Assert.True(IsAliveAfterCollecting(held));
        Assert.True(IsAliveAfterCollecting(queued));

        using var next = new OahuTestLoop();
        Assert.False(IsAliveAfterCollecting(held));
        Assert.False(IsAliveAfterCollecting(queued));
        GC.KeepAlive(source);
        next.Finish();
    }

    // A test that disposes its test loop's loop directly, and keeps no reference to the test loop, leaves nothing of the
    // test loop or of the work posted to it on the thread: its record of the thread's test loop does not keep them.
    [Fact]
    public void A_test_loop_whose_loop_is_disposed_directly_is_not_kept_by_its_thread()
    {
        var (testLoop, posted) = DisposeTheLoopOfANewTestLoop();

        Assert.False(IsAliveAfterCollecting(testLoop));
        Assert.False(IsAliveAfterCollecting(posted));
        using var next = new OahuTestLoop();
        next.Finish();
    }

    [Fact]
    public void A_retained_test_loop_whose_loop_was_disposed_does_not_mask_a_bare_loop()
    {
        using var previous = new OahuTestLoop();
        previous.Loop.Dispose();

        var host = new LoopHost();
        using (new OahuLoop(host, host, host))
        {
            var error = Assert.Throws<InvalidOperationException>(() => new OahuTestLoop());
            Assert.StartsWith("This thread already has an Oahu loop or is creating one.", error.Message);
        }

        using var next = new OahuTestLoop();
        next.Finish();
    }

    // However a test loop ends, it is no longer the thread's test loop, though the test keeps it. A loop created on the
    // thread afterwards blocks the next test loop with the loop's own message, and no hint about a test loop.
    [Theory]
    [InlineData("a run throws the first fault")]
    [InlineData("the test's own call throws the first fault")]
    [InlineData("queued work throws")]
    [InlineData("a run times out")]
    [InlineData("Finish")]
    public void A_test_loop_that_has_ended_is_not_named_when_another_loop_blocks_the_next(string ends)
    {
        // Give the loops their own thread so an ending that fails to free the thread cannot leave a loop registered on
        // the test runner's thread.
        var failure = OnOtherThread(() =>
        {
            using var first = new OahuTestLoop();
            EndTestLoop(first, ends);

            var host = new LoopHost();
            using (new OahuLoop(host, host, host))
            {
                var error = Assert.Throws<InvalidOperationException>(() => new OahuTestLoop());
                Assert.StartsWith("This thread already has an Oahu loop or is creating one.", error.Message);
                Assert.Null(error.InnerException);
            }

            using var next = new OahuTestLoop();
            next.Finish();
        });
        if (failure is not null)
            ExceptionDispatchInfo.Throw(failure);
    }

    // Recovery lets go of the abandoned test loop's context too: a context a run captured, which the test still holds,
    // does not keep the test loop.
    [Fact]
    public void Recovery_lets_go_of_the_abandoned_test_loop_from_the_context_of_its_runs()
    {
        // Give the loop its own thread so a failed recovery cannot leave it registered on the test runner's thread.
        var failure = OnOtherThread(() =>
        {
            var (abandoned, context) = AbandonANewTestLoop();
            Assert.True(IsAliveAfterCollecting(abandoned));

            using var next = new OahuTestLoop();
            Assert.False(IsAliveAfterCollecting(abandoned));
            GC.KeepAlive(context);
            next.Finish();
        });
        if (failure is not null)
            ExceptionDispatchInfo.Throw(failure);
    }

    [Fact]
    public void A_superseded_test_loop_can_still_be_disposed_on_its_own_thread()
    {
        using var first = new OahuTestLoop();
        var ran = false;
        ContextOf(first).Post(_ => ran = true, null);
        first.Loop.Dispose();
        using (var second = new OahuTestLoop())
            second.Finish();

        var refusal = Assert.IsType<InvalidOperationException>(OnOtherThread(first.Dispose));
        Assert.Equal(AbandonedMessage, refusal.Message);

        using var third = new OahuTestLoop();
        first.RunPosted();
        Assert.True(ran);
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(first.RunPosted);
        third.Finish();
    }

    // A dispatcher that creates a test loop from IsOnThread, while the thread's loop is being created, is refused with
    // the loop's own message, which names a loop being created: no loop exists yet to dispose.
    [Fact]
    public void A_test_loop_created_while_the_thread_creates_its_loop_is_refused_with_the_loop_s_own_message()
    {
        Exception? nested = null;
        var host = new LoopHost(() => nested = Record.Exception(() => new OahuTestLoop()));

        using (new OahuLoop(host, host, host))
        {
            var error = Assert.IsType<InvalidOperationException>(nested);
            Assert.StartsWith("This thread already has an Oahu loop or is creating one.", error.Message);
            Assert.Null(error.InnerException);
        }

        using var next = new OahuTestLoop();
        next.Finish();
    }

    // A run that timed out freed the thread, and the next test loop is the thread's. The first test loop's own dispose,
    // later on that thread, leaves the next one registered, so the next one's abandoned dispose is still recovered.
    [Fact]
    public void A_late_dispose_of_an_ended_test_loop_leaves_the_thread_s_next_test_loop_recoverable()
    {
        var first = new OahuTestLoop { RunTimeout = TimeSpan.FromMilliseconds(50) };
        var unfinished = new TaskCompletionSource();
        Assert.Throws<TimeoutException>(() => first.Run(() => unfinished.Task));
        var next = new OahuTestLoop();

        first.Dispose();
        Assert.Equal(AbandonedMessage, Assert.IsType<InvalidOperationException>(OnOtherThread(next.Dispose)).Message);

        using var third = new OahuTestLoop();
        Assert.Throws<ObjectDisposedException>(next.Finish);
        third.Finish();
    }

    // A test loop that is still in use, here or inside one of its runs, is not disposed by a second test loop, even after
    // a dispose on another thread was refused: the second throws, and the first goes on.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_second_test_loop_does_not_dispose_a_test_loop_still_in_use(bool insideARun)
    {
        using var first = new OahuTestLoop();
        Exception? thrown;
        if (insideARun)
        {
            Assert.IsType<InvalidOperationException>(OnOtherThread(first.Dispose));
            thrown = null;
            first.Run(() => thrown = Record.Exception(() => new OahuTestLoop()));
        }
        else
        {
            thrown = Record.Exception(() => new OahuTestLoop());
        }

        var error = Assert.IsType<InvalidOperationException>(thrown);
        var cause = Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.StartsWith(cause.Message, error.Message);
        Assert.Contains("If the existing loop belongs to an OahuTestLoop", error.Message);
        var ran = false;
        ContextOf(first).Post(_ => ran = true, null);
        first.RunPosted();
        Assert.True(ran);
        if (insideARun)
        {
            // Out of the run, the next test loop disposes the abandoned one.
            using var next = new OahuTestLoop();
            Assert.Throws<ObjectDisposedException>(first.Finish);
            next.Finish();
        }
        else
        {
            first.Finish();
        }
    }

    // A refused dispose on another thread changes nothing on the test loop's own thread, which runs it, finishes it and
    // disposes it as before; its next test loop then has nothing left to dispose.
    [Fact]
    public void A_test_loop_whose_dispose_was_refused_elsewhere_runs_and_ends_on_its_own_thread_as_before()
    {
        var first = new OahuTestLoop();
        var source = new StateSource<int>(0);
        var observer = new Observer<int>();
        source.Subscribe(observer);

        Assert.IsType<InvalidOperationException>(OnOtherThread(first.Dispose));

        first.Run(() => source.Set(1));
        Assert.Equal([0, 1], observer.Values);
        first.Finish();
        first.Dispose();
        using var next = new OahuTestLoop();
        Assert.Throws<ObjectDisposedException>(first.RunPosted);
        next.Finish();
    }

    // A dispose on another thread and a run that ends the test loop, in either order, leave the thread free for its
    // next test loop.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_dispose_elsewhere_and_a_run_that_ends_the_test_loop_free_the_thread_in_either_order(bool disposeFirst)
    {
        using var first = new OahuTestLoop { RunTimeout = TimeSpan.FromMilliseconds(50) };
        var unfinished = new TaskCompletionSource();
        if (disposeFirst)
            Assert.IsType<InvalidOperationException>(OnOtherThread(first.Dispose));

        Assert.Throws<TimeoutException>(() => first.Run(() => unfinished.Task));
        if (!disposeFirst)
            Assert.Null(OnOtherThread(first.Dispose));

        using var next = new OahuTestLoop();
        next.Finish();
    }

    [Fact]
    public void A_second_test_loop_on_a_thread_throws_and_leaves_the_first_in_place()
    {
        using var test = new OahuTestLoop();
        var context = ContextOf(test);

        Assert.Throws<InvalidOperationException>(() => new OahuTestLoop());

        var ran = false;
        context.Post(_ => ran = true, null);
        test.RunPosted();
        Assert.True(ran);
        test.Finish();
    }

    /// <summary>
    /// Creates a test loop and has its dispose refused on another thread. Returns a weak reference to the test loop and
    /// the context of its runs. Out of line, so that no local of the test keeps the test loop alive.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference TestLoop, SynchronizationContext Context) AbandonANewTestLoop()
    {
        var test = new OahuTestLoop();
        var context = ContextOf(test);
        Assert.IsType<InvalidOperationException>(OnOtherThread(test.Dispose));
        return (new WeakReference(test), context);
    }

    /// <summary>Ends <paramref name="test"/> on its thread in the way <paramref name="ends"/> names.</summary>
    private static void EndTestLoop(OahuTestLoop test, string ends)
    {
        switch (ends)
        {
            case "a run throws the first fault":
                var source = new StateSource<int>(0);
                source.Subscribe(new Observer<int>(value =>
                {
                    if (value == 1)
                        throw new InvalidOperationException("The observer broke.");
                }));
                Assert.Throws<OahuFaultException>(() => test.Run(() => source.Set(1)));
                break;
            case "the test's own call throws the first fault":
                // The worker queues a callback that throws the first fault. The test's own call throws it before
                // Run can drain the queue.
                var bound = new StateSource<int>(0);
                bound.Subscribe(new Observer<int>());
                Assert.IsType<OahuFaultException>(OnOtherThread(() => bound.Set(1)));
                Assert.Throws<OahuFaultException>(() => test.Run(() => throw test.Loop.GetFirstFault()!));
                break;
            case "queued work throws":
                ContextOf(test).Post(_ => throw new InvalidOperationException("The work broke."), null);
                Assert.Throws<InvalidOperationException>(test.RunPosted);
                break;
            case "a run times out":
                test.RunTimeout = TimeSpan.FromMilliseconds(50);
                var unfinished = new TaskCompletionSource();
                Assert.Throws<TimeoutException>(() => test.Run(() => unfinished.Task));
                break;
            case "Finish":
                test.Finish();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(ends), ends, "No test loop ending has this name.");
        }
    }

    /// <summary>
    /// Creates a test loop, posts work that holds a new object to it, and disposes its loop directly. Returns weak
    /// references to the test loop and the object. Out of line, so that no local of the test keeps either alive.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference TestLoop, WeakReference Posted) DisposeTheLoopOfANewTestLoop()
    {
        var test = new OahuTestLoop();
        var posted = PostNew(ContextOf(test));
        test.Loop.Dispose();
        return (new WeakReference(test), posted);
    }

    /// <summary>
    /// Posts work that holds a new object to <paramref name="context"/>, and returns a weak reference to the object. Out
    /// of line, so that no local of the test keeps the object alive.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference PostNew(SynchronizationContext context)
    {
        var posted = new object();
        context.Post(state => GC.KeepAlive(state), posted);
        return new WeakReference(posted);
    }

    /// <summary>
    /// Publishes a new object to <paramref name="source"/>, which holds it for its first observer, and returns a weak
    /// reference to it. Out of line, so that no local of the test keeps the object alive.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference PublishNew(EventSource<object> source)
    {
        var occurrence = new object();
        source.Publish(occurrence);
        return new WeakReference(occurrence);
    }

    private static bool IsAliveAfterCollecting(WeakReference reference)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return reference.IsAlive;
    }

    /// <summary>An await that always goes on, on a new thread, as an await outside a run can.</summary>
    private static NewThread OnANewThread() => default;

    /// <summary>Runs <paramref name="action"/> on a new thread, waits for it, and returns what it threw, if anything.</summary>
    private static Exception? OnOtherThread(Action action)
    {
        Exception? thrown = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                thrown = exception;
            }
        });
        thread.Start();
        thread.Join();
        return thrown;
    }

    /// <summary>A host with an optional callback for the first check of its dispatcher thread.</summary>
    private sealed class LoopHost(Action? reenter = null) : IOahuDispatcher, IOahuFaultSink, IOahuFailureSink
    {
        private Action? _reenter = reenter;

        public bool IsOnThread
        {
            get
            {
                var reenter = _reenter;
                _reenter = null;
                reenter?.Invoke();
                return true;
            }
        }

        public bool TryPost(Action action) => false;

        public void ReportFailure(Exception exception) => throw new InvalidOperationException("No failure is expected.", exception);
    }

    private readonly struct NewThread : INotifyCompletion
    {
        public bool IsCompleted => false;

        public NewThread GetAwaiter() => this;

        public void GetResult()
        {
        }

        public void OnCompleted(Action continuation) => new Thread(() => continuation()) { IsBackground = true }.Start();
    }

    /// <summary>The view model of the example in docs/loop.md.</summary>
    private sealed class Editor
    {
        public StateSource<string> Title { get; } = new("");

        public async Task SaveAsync()
        {
            await Task.Yield();
            Title.Set("Saved");
        }
    }

    private sealed class CustomState(int value) : IOahuState<int>
    {
        public int Current => value;

        public int ActiveWatches { get; private set; }

        public IDisposable Subscribe(IObserver<int> observer)
        {
            observer.OnNext(Current);
            ActiveWatches++;
            return new Subscription(this);
        }

        private sealed class Subscription(CustomState state) : IDisposable
        {
            public void Dispose() => state.ActiveWatches--;
        }
    }

    /// <summary>An observer that records each value, then does what the test gives it.</summary>
    private sealed class Observer<T>(Action<T>? then = null) : IObserver<T>
    {
        public List<T> Values { get; } = [];

        public void OnNext(T value)
        {
            Values.Add(value);
            then?.Invoke(value);
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }
}

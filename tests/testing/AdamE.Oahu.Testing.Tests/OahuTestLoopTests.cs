using System.Runtime.CompilerServices;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_task_that_is_still_incomplete_does_not_keep_a_timed_out_loop_alive(bool awaitTask)
    {
        var unfinished = new TaskCompletionSource();
        var loop = TimeOutAndDispose(awaitTask ? async () => await unfinished.Task : () => unfinished.Task);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(loop.IsAlive);
        Assert.False(unfinished.Task.IsCompleted);
        unfinished.SetResult();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference TimeOutAndDispose(Func<Task> asyncCode)
    {
        using var test = new OahuTestLoop { RunTimeout = TimeSpan.FromMilliseconds(50) };
        Assert.Throws<TimeoutException>(() => test.Run(asyncCode));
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
        source.Subscribe(new Observer<int>(value =>
        {
            if (value != 0)
                throw new FormatException("Second.");
        }));

        var fault = Assert.Throws<OahuFaultException>(() => test.Run(() => source.Set(1)));
        OnOtherThread(() => source.Set(2));

        Assert.IsType<ArgumentException>(fault.InnerException);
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

        // A later observer of the same delivery has a worker fault too.
        source.Subscribe(new Observer<int>(value =>
        {
            if (value == 1)
                workerFault = OnOtherThread(() => source.Set(2));
        }));
        test.RunPosted();
        var context = ContextOf(test);
        source.Set(1);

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

    [Fact]
    public void Runs_and_Finish_on_another_thread_throw()
    {
        using var test = new OahuTestLoop();
        Action[] calls =
        [
            test.RunPosted, () => test.Run(() => { }), () => test.Run(() => Task.CompletedTask), test.Finish,
        ];

        foreach (var call in calls)
            Assert.IsType<InvalidOperationException>(OnOtherThread(call));

        test.Finish();
    }

    [Fact]
    public void Dispose_on_another_thread_ends_the_test_loop_and_frees_its_thread()
    {
        var test = new OahuTestLoop();
        ContextOf(test).Post(_ => { }, null);

        Assert.Null(OnOtherThread(test.Dispose));

        Assert.Throws<ObjectDisposedException>(test.RunPosted);
        using var next = new OahuTestLoop();
        next.Finish();
    }

    [Fact]
    public void A_run_under_way_when_another_thread_disposes_the_test_loop_throws()
    {
        var test = new OahuTestLoop();
        var ran = false;
        Action postsThenIsDisposed = () =>
        {
            SynchronizationContext.Current!.Post(_ => ran = true, null);
            Assert.Null(OnOtherThread(test.Dispose));
        };

        Assert.Throws<ObjectDisposedException>(() => test.Run(postsThenIsDisposed));

        Assert.False(ran);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_run_disposed_on_another_thread_throws_ObjectDisposedException_even_past_its_deadline(bool faulted)
    {
        using var test = new OahuTestLoop();
        if (faulted)
        {
            var broken = new FormatException("The observer failed.");
            new StateSource<int>(0).Subscribe(new Observer<int>(_ => throw broken));
            Assert.Same(broken, test.Loop.GetFirstFault()!.InnerException);
        }

        void DisposeDuringRun()
        {
            // The deadline has passed by the time the disposing thread returns.
            test.RunTimeout = TimeSpan.FromTicks(1);
            Assert.Null(OnOtherThread(test.Dispose));
        }

        Assert.Throws<ObjectDisposedException>(() => test.Run(DisposeDuringRun));
    }

    // A run is the test loop's thread at work: the drop that a dispose on another thread posts runs there, before the
    // run throws.
    [Fact]
    public void A_run_under_way_when_another_thread_disposes_the_test_loop_drops_what_the_loop_holds_before_it_throws()
    {
        var test = new OahuTestLoop();
        var source = new EventSource<object>(hold: 1);
        var held = PublishNew(source);

        Assert.Throws<ObjectDisposedException>(() => test.Run(() => Assert.Null(OnOtherThread(test.Dispose))));

        Assert.False(IsAliveAfterCollecting(held));
        GC.KeepAlive(source);
    }

    // Outside a run, the drop waits for the test loop's thread, which runs it on its next call to the test loop, whether
    // that call throws or returns.
    [Theory]
    [InlineData("Dispose")]
    [InlineData("RunPosted")]
    [InlineData("Run")]
    [InlineData("Finish")]
    public void A_test_loop_disposed_on_another_thread_drops_what_the_loop_holds_on_its_threads_next_call(string call)
    {
        var test = new OahuTestLoop();
        var source = new EventSource<object>(hold: 1);
        var held = PublishNew(source);

        Assert.Null(OnOtherThread(test.Dispose));
        Assert.True(IsAliveAfterCollecting(held));

        switch (call)
        {
            case "Dispose":
                test.Dispose();
                break;
            case "RunPosted":
                Assert.Throws<ObjectDisposedException>(test.RunPosted);
                break;
            case "Run":
                Assert.Throws<ObjectDisposedException>(() => test.Run(() => { }));
                break;
            default:
                Assert.Throws<ObjectDisposedException>(test.Finish);
                break;
        }

        Assert.False(IsAliveAfterCollecting(held));
        Assert.Null(test.Loop.GetFirstFault());
        GC.KeepAlive(source);
    }

    // The drop is the test loop's thread's to run: a later dispose on another thread leaves it waiting there.
    [Fact]
    public void A_second_dispose_on_another_thread_leaves_the_drop_to_the_test_loops_thread()
    {
        var test = new OahuTestLoop();
        var source = new EventSource<object>(hold: 1);
        var held = PublishNew(source);
        Assert.Null(OnOtherThread(test.Dispose));

        Assert.Null(OnOtherThread(test.Dispose));

        Assert.True(IsAliveAfterCollecting(held));
        Assert.Null(test.Loop.GetFirstFault());
        test.Dispose();
        Assert.False(IsAliveAfterCollecting(held));
        GC.KeepAlive(source);
    }

    // A thread that never calls the test loop again drops what the loop holds when it next uses Oahu, here by
    // creating another test loop.
    [Fact]
    public void A_test_loop_disposed_on_another_thread_drops_what_the_loop_holds_when_its_thread_creates_another()
    {
        var test = new OahuTestLoop();
        var source = new EventSource<object>(hold: 1);
        var held = PublishNew(source);
        Assert.Null(OnOtherThread(test.Dispose));

        using var next = new OahuTestLoop();

        Assert.False(IsAliveAfterCollecting(held));
        GC.KeepAlive(source);
        next.Finish();
    }

    // A context an unfinished await captured outlives the test loop. It keeps nothing of the loop alive once the thread
    // has let the loop go, even when a dispose on another thread posted a drop that never ran.
    [Fact]
    public void A_captured_context_keeps_no_loop_alive_that_was_disposed_on_another_thread()
    {
        var (loop, context) = DisposeOnAnotherThreadAndCaptureTheContext();

        using var next = new OahuTestLoop();

        Assert.False(IsAliveAfterCollecting(loop));
        GC.KeepAlive(context);
        next.Finish();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Loop, SynchronizationContext Context) DisposeOnAnotherThreadAndCaptureTheContext()
    {
        var test = new OahuTestLoop();
        var context = ContextOf(test);
        Assert.Null(OnOtherThread(test.Dispose));
        return (new WeakReference(test.Loop), context);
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

    // A test that disposes the loop itself on another thread after a run timed out raises no fault: the time-out
    // disposed the loop on its thread already, which dropped what it held.
    [Fact]
    public void A_loop_disposed_directly_on_another_thread_after_a_timeout_raises_no_fault_and_holds_nothing()
    {
        using var test = new OahuTestLoop { RunTimeout = TimeSpan.FromMilliseconds(50) };
        var source = new EventSource<object>(hold: 1);
        var held = PublishNew(source);
        var unfinished = new TaskCompletionSource();
        Assert.Throws<TimeoutException>(() => test.Run(() => unfinished.Task));

        Assert.Null(OnOtherThread(test.Loop.Dispose));

        Assert.Throws<ObjectDisposedException>(test.RunPosted);
        Assert.False(IsAliveAfterCollecting(held));
        GC.KeepAlive(source);
        unfinished.SetResult();
    }

    // An async run waits for its task between pieces of work. A dispose on another thread while it waits wakes it: the
    // run drops what the loop holds and throws, long before its deadline. The dispose waits until the test's thread is
    // blocked, which in this run is only the wait for work.
    [Fact]
    public void An_async_run_waiting_for_its_task_when_another_thread_disposes_the_test_loop_drops_what_the_loop_holds()
    {
        var timeout = TimeSpan.FromSeconds(5);
        using var test = new OahuTestLoop { RunTimeout = timeout };
        var source = new EventSource<object>(hold: 1);
        var held = PublishNew(source);
        var unfinished = new TaskCompletionSource();
        var owner = Thread.CurrentThread;
        var waited = false;
        var disposer = new Thread(() =>
        {
            waited = SpinWait.SpinUntil(() => (owner.ThreadState & ThreadState.WaitSleepJoin) != 0, timeout);
            test.Dispose();
        });

        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Throws<ObjectDisposedException>(() => test.Run(async () =>
        {
            disposer.Start();
            await unfinished.Task;
        }));
        var elapsed = clock.Elapsed;
        disposer.Join();

        Assert.True(waited);
        Assert.True(elapsed < timeout / 2, $"The run ended after {elapsed}.");
        Assert.False(IsAliveAfterCollecting(held));
        GC.KeepAlive(source);
        unfinished.SetResult();
    }

    // A dispose that overlaps another's end, on another thread, ends the test loop itself before it returns: nothing
    // queued runs after it. The test holds the test loop's queue lock, as the test's thread may hold it in a run, so that
    // the other thread's end waits at its first step.
    [Fact]
    public void A_dispose_that_overlaps_an_end_on_another_thread_returns_only_once_the_test_loop_has_ended()
    {
        const System.Reflection.BindingFlags instance =
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var test = new OahuTestLoop();
        SynchronizationContext? context = null;
        test.Run(() => context = SynchronizationContext.Current);
        var ran = false;
        context!.Post(_ => ran = true, null);
        var gate = typeof(OahuTestLoop).GetField("_gate", instance)!.GetValue(test)!;
        var host = typeof(OahuTestLoop).GetField("_host", instance)!.GetValue(test)!;
        var owner = host.GetType().GetField("_owner", instance)!;
        var other = new Thread(test.Dispose);
        using var inItsEnd = SetBeforeTheLock(test, other);
        Exception? runPosted;
        Monitor.Enter(gate);
        try
        {
            // The other thread has found the test loop not ended, since this thread has not ended it yet, and is in its
            // end, at the lock this thread holds or on its way there.
            other.Start();
            Assert.True(inItsEnd.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            test.Dispose();
            runPosted = Record.Exception(test.RunPosted);

            // This end has detached the host from the test loop. Attached again, it is detached once more only by the
            // other thread's end, which a dispose that found the test loop ended would not run: so the other thread
            // was in its end, waiting, as this one ended the test loop.
            Assert.Null(owner.GetValue(host));
            owner.SetValue(host, test);
        }
        finally
        {
            Monitor.Exit(gate);
            other.Join();
        }

        Assert.Null(owner.GetValue(host));
        Assert.IsType<ObjectDisposedException>(runPosted);
        Assert.False(ran);
        using var next = new OahuTestLoop();
        next.Finish();
    }

    [Fact]
    public void A_Finish_that_meets_an_end_begun_on_another_thread_throws_as_after_that_end_and_runs_nothing()
    {
        var test = new OahuTestLoop();
        SynchronizationContext? context = null;
        test.Run(() => context = SynchronizationContext.Current);
        var ran = 0;
        context!.Post(_ => ran++, null);
        context.Post(_ => ran++, null);
        var gate = typeof(OahuTestLoop)
            .GetField("_gate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(test)!;
        using var holding = new ManualResetEventSlim();
        using var atTheLock = SetBeforeTheLock(test, Thread.CurrentThread);
        var finishing = false;
        var waited = false;

        // The other thread holds the test loop's queue lock, and once Finish on the test's thread has got as far as
        // that lock, ends the test loop: its close comes after whatever Finish did before the lock, and before what
        // Finish does under it. The lock is the one Monitor, so the other thread's Dispose takes it again.
        var other = new Thread(() =>
        {
            Monitor.Enter(gate);
            try
            {
                holding.Set();
                SpinWait.SpinUntil(() => Volatile.Read(ref finishing));
                waited = atTheLock.Wait(TimeSpan.FromSeconds(5));
                test.Dispose();
            }
            finally
            {
                Monitor.Exit(gate);
            }
        });
        other.Start();
        Exception? finished;
        try
        {
            holding.Wait(TestContext.Current.CancellationToken);
            Volatile.Write(ref finishing, true);
            finished = Record.Exception(test.Finish);
        }
        finally
        {
            // Released however the test's thread leaves, a cancelled wait too: the other thread goes on once Finish
            // has begun, and this thread's join is a wait as Finish's is.
            Volatile.Write(ref finishing, true);
            other.Join();
        }

        // Finish finds the end begun, and throws as after it, the queue it closed unchecked: not a pass with nothing
        // left, and not the work it dropped.
        Assert.True(waited);
        Assert.IsType<ObjectDisposedException>(finished);
        Assert.Equal(0, ran);
        using var next = new OahuTestLoop();
        next.Finish();
    }

    [Fact]
    public void A_run_whose_taken_work_throws_after_a_dispose_on_another_thread_leaves_the_test_loop_ended()
    {
        var test = new OahuTestLoop();
        var broke = new FormatException("Work taken before the dispose broke after it.");
        SynchronizationContext? context = null;
        test.Run(() => context = SynchronizationContext.Current);

        // The run has taken this work when another thread ends the test loop. The work then throws, which closes the
        // queue as a run's failure does: that close must not undo the end's.
        context!.Post(
            _ =>
            {
                OnOtherThread(test.Dispose);
                throw broke;
            },
            null);

        Assert.Same(broke, Record.Exception(test.RunPosted));
        Assert.Throws<ObjectDisposedException>(test.Finish);
        using var next = new OahuTestLoop();
        next.Finish();
    }

    // After the end, no run or Finish is left to throw a fault. What can still fault is a rule broken on another thread,
    // and a source's own operation that broke it is thrown the fault itself. A call through an exporter on another
    // thread returns instead, as ExampleExporterTests shows.
    [Theory]
    [InlineData("Finish")]
    [InlineData("Dispose")]
    public void A_rule_broken_on_another_thread_after_the_end_is_thrown_to_the_code_that_broke_it_and_not_by_the_test_loop(
        string end)
    {
        var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        source.Subscribe(new Observer<int>());
        if (end == "Finish")
            test.Finish();
        else
            test.Dispose();

        var offThread = OnOtherThread(() => source.Set(1));

        // The loop records the fault it reported, and throws the caller another of the same message.
        Assert.IsType<OahuFaultException>(offThread);
        var recorded = Assert.IsType<OahuFaultException>(test.Loop.GetFirstFault()?.InnerException);
        Assert.Equal(offThread.Message, recorded.Message);
        test.Dispose();
        Assert.Throws<ObjectDisposedException>(test.RunPosted);
        using var next = new OahuTestLoop();
        next.Finish();
    }

    // Each way, after each end.
    public static TheoryData<string, string> CodeOnTheTestsThreadAfterTheEnd
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var end in (string[])["Finish", "Dispose"])
            {
                foreach (var what in (string[])
                    [
                        "a state's replay",
                        "an editable's replay",
                        "a keyed list's replay",
                        "a derived state's replay",
                        "a derived state's release of an input of the app's",
                    ])
                {
                    data.Add(end, what);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(CodeOnTheTestsThreadAfterTheEnd))]
    public void Code_on_the_tests_thread_that_throws_after_the_end_is_a_fault_that_nothing_throws(string end, string what)
    {
        var test = new OahuTestLoop();
        var broke = new InvalidOperationException("The app's code broke.");
        var state = new StateSource<int>(5);
        var editable = new EditableSource<int>(5);
        var list = new KeyedListSource<Row>();
        list.Reconcile([new Row("a")]);
        var input = new CustomState(5);
        var derived = OahuState.Derive<int, int>(what.Contains("input", StringComparison.Ordinal) ? input : state, value => value);

        // Each bound before the end.
        state.Subscribe(new Observer<int>());
        editable.Subscribe(new Observer<int>());
        list.Subscribe(new Observer<IReadOnlyList<ListOp<Row>>>());
        var watching = derived.Subscribe(new Observer<int>());
        if (end == "Finish")
            test.Finish();
        else
            test.Dispose();

        // On the test's thread, so no rule is broken. A subscription replays at once, and disposing the derived
        // state's last subscription releases its inputs.
        var replays = 0;
        var thrown = Record.Exception(() =>
        {
            switch (what)
            {
                case "a state's replay":
                    state.Subscribe(new Observer<int>(_ => Throw()));
                    break;
                case "an editable's replay":
                    editable.Subscribe(new Observer<int>(_ => Throw()));
                    break;
                case "a keyed list's replay":
                    list.Subscribe(new Observer<IReadOnlyList<ListOp<Row>>>(_ => Throw()));
                    break;
                case "a derived state's replay":
                    derived.Subscribe(new Observer<int>(_ => Throw()));
                    break;
                default:
                    input.Released = () => throw broke;
                    watching.Dispose();
                    break;
            }
        });

        // A fault, recorded by the loop and thrown by nothing: the test loop has ended, and the call returns.
        Assert.Null(thrown);
        Assert.Equal(what.Contains("replay", StringComparison.Ordinal) ? 1 : 0, replays);
        Assert.Same(broke, test.Loop.GetFirstFault()?.InnerException);
        test.Dispose();
        Assert.Throws<ObjectDisposedException>(test.RunPosted);

        void Throw()
        {
            replays++;
            throw broke;
        }
    }

    [Theory]
    [InlineData("Finish")]
    [InlineData("Dispose")]
    public void An_event_source_delivers_nothing_after_the_end_and_its_held_occurrences_neither(string end)
    {
        var test = new OahuTestLoop();
        var held = new EventSource<int>(4);
        var plain = new EventSource<int>();
        plain.Subscribe(new Observer<int>());
        held.Publish(1);
        if (end == "Finish")
            test.Finish();
        else
            test.Dispose();
        var received = 0;

        // Events are never replayed during a subscribe, and what a source made with a capacity held is delivered in a
        // later pass of the loop, which no longer runs. So no observer runs, and none throws.
        var thrown = Record.Exception(() =>
        {
            held.Subscribe(new Observer<int>(_ => received++));
            plain.Subscribe(new Observer<int>(_ => received++));
            plain.Publish(2);
        });

        Assert.Null(thrown);
        Assert.Equal(0, received);
        Assert.Null(test.Loop.GetFirstFault());
        Assert.Throws<ObjectDisposedException>(test.RunPosted);
    }

    [Fact]
    public void A_delivery_under_way_as_another_thread_ends_the_test_loop_delivers_no_other_source_and_raises_no_fault()
    {
        var test = new OahuTestLoop();
        var events = new EventSource<int>();
        var state = new StateSource<int>(0);
        var told = new List<string>();
        var values = new Observer<int>();
        test.Run(() =>
        {
            events.Subscribe(new Observer<int>(_ =>
            {
                told.Add("first");
                var other = new Thread(test.Dispose);
                other.Start();
                other.Join();
            }));
            events.Subscribe(new Observer<int>(_ => told.Add("second")));
            state.Subscribe(values);
        });

        // The occurrence's delivery is under way when the other thread ends the test loop: it is work already taken.
        // Which of its other observers are told is not specified. The state's delivery, queued behind it in the same
        // turn, is not run, and no fault is raised.
        var thrown = Record.Exception(() => test.Run(() =>
        {
            events.Publish(1);
            state.Set(2);
        }));

        Assert.IsType<ObjectDisposedException>(thrown);
        Assert.Equal("first", told[0]);
        Assert.Equal([0], values.Values);
        Assert.Null(test.Loop.GetFirstFault());
    }

    // As above, under the turn's limits: here the occurrence's first observer takes the last of the turn's
    // million observer deliveries, after 999 observers have each been told of 1,001 occurrences.
    [Fact]
    public void A_delivery_under_way_as_another_thread_ends_the_test_loop_stops_at_the_delivery_limit_with_no_fault()
    {
        var test = new OahuTestLoop();
        var burst = new EventSource<int>();
        var events = new EventSource<int>();
        var told = new List<string>();
        test.Run(() =>
        {
            var counted = new Observer<int>();
            for (var i = 0; i < 999; i++)
                burst.Subscribe(counted);
            events.Subscribe(new Observer<int>(_ =>
            {
                told.Add("first");
                var other = new Thread(test.Dispose);
                other.Start();
                other.Join();
            }));
            events.Subscribe(new Observer<int>(_ => told.Add("second")));
        });

        var thrown = Record.Exception(() => test.Run(() =>
        {
            for (var i = 0; i < 1_001; i++)
                burst.Publish(i);
            events.Publish(1);
        }));

        Assert.IsType<ObjectDisposedException>(thrown);
        Assert.Equal(["first"], told);
        Assert.Null(test.Loop.GetFirstFault());
    }

    // A Finish that overlaps another thread's end races it, as does that thread's rule broken after the end: which
    // of them throws what is not specified, but no fault is lost. Each end is left to fall where it may, many times.
    [Fact]
    public void A_Finish_that_overlaps_another_threads_end_loses_no_fault_whatever_it_throws()
    {
        const int ends = 200;
        for (var end = 0; end < ends; end++)
        {
            var test = new OahuTestLoop();
            var sink = new CountingFaultSink(test.Loop);
            var source = new StateSource<int>(0);
            source.Subscribe(new Observer<int>());
            Exception? broke = null;
            var other = new Thread(() =>
            {
                test.Dispose();
                broke = Record.Exception(() => source.Set(1));
            });

            other.Start();
            var finished = Record.Exception(test.Finish);
            other.Join();

            // The other thread broke the rule after its dispose returned, so it was thrown the fault. The loop reported
            // that fault once, and holds it as its first, whether or not Finish threw it.
            Assert.IsType<OahuFaultException>(broke);
            Assert.Equal(1, sink.Count);
            var first = Assert.IsType<OahuFaultException>(test.Loop.GetFirstFault()?.InnerException);
            Assert.Equal(broke.Message, first.Message);
            AssertFinishedAsDocumented(test, finished, $"At end {end + 1} of {ends}");
            test.Dispose();
        }

        using var next = new OahuTestLoop();
        next.Finish();
    }

    // The ordering the test above rarely meets: Finish has found no end begun elsewhere, and checks for a fault only
    // after the other thread's dispose and the rule it broke after it. A drop that the loop runs as it ends, on the
    // test's thread inside Finish, holds Finish there until the other thread is done.
    [Fact]
    public void A_Finish_that_checks_after_another_threads_end_and_fault_throws_the_first_fault_diagnostic()
    {
        var test = new OahuTestLoop();
        var sink = new CountingFaultSink(test.Loop);
        var source = new StateSource<int>(0);
        source.Subscribe(new Observer<int>());
        Exception? broke = null;
        var other = new Thread(() =>
        {
            test.Dispose();
            broke = Record.Exception(() => source.Set(1));
        });
        Action holdsFinish = () =>
        {
            other.Start();
            other.Join();
        };
        typeof(OahuLoop)
            .GetMethod("DropOnEnd", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(test.Loop, [holdsFinish]);

        var finished = Record.Exception(test.Finish);

        Assert.IsType<OahuFaultException>(broke);
        Assert.Equal(1, sink.Count);
        var fault = Assert.IsType<OahuFaultException>(finished);
        Assert.True(test.Loop.IsFirstFaultDiagnostic(fault));
        Assert.Equal(broke.Message, fault.InnerException?.Message);
        AssertFinishedAsDocumented(test, finished, "Held until the other thread was done");
        GC.KeepAlive(holdsFinish);
        test.Dispose();
        using var next = new OahuTestLoop();
        next.Finish();
    }

    // Finish returns if it ended the test loop first and found nothing. Otherwise it throws as after an end begun
    // elsewhere, or throws the loop's first-fault diagnostic if it checked after the fault was raised. The diagnostic
    // is made afresh at each call, so it is known by IsFirstFaultDiagnostic, not by reference.
    private static void AssertFinishedAsDocumented(OahuTestLoop test, Exception? finished, string when) =>
        Assert.True(
            finished is null or ObjectDisposedException ||
                (finished is OahuFaultException fault && test.Loop.IsFirstFaultDiagnostic(fault)),
            $"{when}, Finish threw {finished?.GetType().Name ?? "nothing"}.");

    // Sets the test loop's step before its queue lock, which an end and Finish run on their own thread, to signal when
    // the thread given gets there.
    private static ManualResetEventSlim SetBeforeTheLock(OahuTestLoop test, Thread thread)
    {
        var there = new ManualResetEventSlim();
        Action beforeTheLock = () =>
        {
            if (ReferenceEquals(Thread.CurrentThread, thread))
                there.Set();
        };
        typeof(OahuTestLoop)
            .GetProperty("BeforeTheLock", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(test, beforeTheLock);
        return there;
    }

    // Counts what the loop hands its fault sink, and hands it on. Put in place of the loop's own sink, the test loop.
    private sealed class CountingFaultSink : IOahuFaultSink
    {
        private readonly IOahuFaultSink _inner;
        private int _count;

        public CountingFaultSink(OahuLoop loop)
        {
            var field = typeof(OahuLoop).GetField(
                "_faultSink", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            _inner = (IOahuFaultSink)field.GetValue(loop)!;
            field.SetValue(loop, this);
        }

        public int Count => Volatile.Read(ref _count);

        public void HandleFatalFault(Exception cause)
        {
            Interlocked.Increment(ref _count);
            _inner.HandleFatalFault(cause);
        }
    }

    [Theory]
    [InlineData("Finish")]
    [InlineData("Dispose")]
    public void A_source_first_used_after_the_end_throws_to_its_caller_only_when_it_must_bind(string end)
    {
        var test = new OahuTestLoop();

        // Bound before the end, by a change on the test's thread.
        var boundState = new StateSource<int>(5);
        var boundEditable = new EditableSource<int>(5);
        boundState.Set(1);
        boundEditable.Set(1);
        if (end == "Finish")
            test.Finish();
        else
            test.Dispose();
        var state = new StateSource<int>(5);
        var editable = new EditableSource<int>(5);
        var list = new KeyedListSource<Row>();

        // The thread has no loop. A change needs none: it changes the source, which stays unbound.
        var changed = Record.Exception(() =>
        {
            state.Set(42);
            editable.Set(42);
            list.Reconcile([new Row("a")]);
        });

        Assert.Null(changed);
        Assert.Equal(42, state.Current);
        Assert.Equal(42, editable.Current);
        Assert.Equal([new Row("a")], list.Items);

        // What a source checks of a change, it checks as on any thread with no loop: a value's Equals that throws,
        // and a batch with a key twice, throw to the caller and change nothing.
        var compared = new StateSource<EqualsThrows>(new EqualsThrows());
        Assert.Throws<FormatException>(() => compared.Set(new EqualsThrows()));
        Assert.Throws<ArgumentException>(() => list.Reconcile([new Row("b"), new Row("b")]));
        Assert.Equal([new Row("a")], list.Items);

        // A first subscription, and an edit, bind the source: they throw to their caller, and no fault is recorded.
        Assert.Throws<InvalidOperationException>(() => new StateSource<int>(5).Subscribe(new Observer<int>()));
        Assert.Throws<InvalidOperationException>(() => new EditableSource<int>(5).Edit(42));

        // A source a change bound before the end needs no loop now: a first subscription replays to it, and an edit
        // changes it.
        var replayed = new Observer<int>();
        boundState.Subscribe(replayed);
        boundEditable.Edit(2);
        Assert.Equal([1], replayed.Values);
        Assert.Equal(2, boundEditable.Current);
        Assert.Null(test.Loop.GetFirstFault());
    }

    // Once another test loop is made on the thread, the thread has a loop again. A source bound to the ended loop
    // stays bound to it, and a source not bound yet binds to the new one.
    [Theory]
    [InlineData("Finish")]
    [InlineData("Dispose")]
    public void After_the_end_a_source_not_bound_yet_binds_to_the_threads_next_test_loop_and_a_bound_one_stays(string end)
    {
        var test = new OahuTestLoop();
        var bound = new StateSource<int>(1);
        var toldBefore = new Observer<int>();
        bound.Subscribe(toldBefore);
        var state = new StateSource<int>(5);
        var events = new EventSource<int>();
        if (end == "Finish")
            test.Finish();
        else
            test.Dispose();

        using var next = new OahuTestLoop();
        var toldState = new Observer<int>();
        var toldEvents = new Observer<int>();
        state.Subscribe(toldState);
        events.Subscribe(toldEvents);
        state.Set(7);
        events.Publish(3);
        next.RunPosted();

        // Bound to the ended loop: a change delivers nothing, and a subscription replays.
        bound.Set(2);
        var replayed = new Observer<int>();
        bound.Subscribe(replayed);

        Assert.Equal([5, 7], toldState.Values);
        Assert.Equal([3], toldEvents.Values);
        Assert.Equal([1], toldBefore.Values);
        Assert.Equal([2], replayed.Values);
        Assert.Null(test.Loop.GetFirstFault());
        Assert.Null(next.Loop.GetFirstFault());
        next.Finish();
    }

    [Theory]
    [InlineData("Finish")]
    [InlineData("Dispose")]
    public void A_derived_state_releases_its_inputs_after_the_end_only_when_its_last_subscription_is_disposed(string end)
    {
        var test = new OahuTestLoop();
        var broke = new InvalidOperationException("The app's input broke as it was released.");
        var input = new CustomState(5);
        var releases = 0;
        input.Released = () =>
        {
            releases++;
            throw broke;
        };
        var derived = OahuState.Derive<int, int>(input, value => value);
        var first = derived.Subscribe(new Observer<int>());
        var second = derived.Subscribe(new Observer<int>());
        if (end == "Finish")
            test.Finish();
        else
            test.Dispose();

        // Another subscription still uses the derived state: nothing is released.
        first.Dispose();
        Assert.Equal(0, releases);
        Assert.Null(test.Loop.GetFirstFault());

        // The last one releases the input, whose throw is a fault that nothing throws.
        Assert.Null(Record.Exception(second.Dispose));
        Assert.Equal(1, releases);
        Assert.Same(broke, test.Loop.GetFirstFault()?.InnerException);
    }

    [Fact]
    public void A_run_inside_a_run_throws()
    {
        using var test = new OahuTestLoop();

        Assert.Throws<InvalidOperationException>(() => test.Run(test.RunPosted));
        Assert.Throws<InvalidOperationException>(() => test.Run(() => test.Run(() => Task.CompletedTask)));

        test.Finish();
    }

    [Fact]
    public void Finish_and_Dispose_inside_running_work_throw()
    {
        using var test = new OahuTestLoop();

        var source = new StateSource<int>(0);
        var told = new Observer<int>();
        source.Subscribe(told);

        Assert.Throws<InvalidOperationException>(() => test.Run(test.Finish));
        Assert.Throws<InvalidOperationException>(() => test.Run(test.Dispose));

        // Neither ended anything: the loop still delivers.
        test.Run(() => source.Set(1));
        Assert.Equal([0, 1], told.Values);

        ContextOf(test).Post(_ => test.Dispose(), null);
        Assert.Throws<InvalidOperationException>(test.RunPosted);
        test.Finish();
    }

    // A dispose inside running work throws whatever another thread's end has done by then. While that end is under way,
    // it is held at the test loop's queue lock, which the running work holds.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_dispose_inside_running_work_throws_whether_or_not_an_end_on_another_thread_has_finished(bool finished)
    {
        const System.Reflection.BindingFlags instance =
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var test = new OahuTestLoop();
        var gate = typeof(OahuTestLoop).GetField("_gate", instance)!.GetValue(test)!;
        var other = new Thread(test.Dispose);
        using var inItsEnd = SetBeforeTheLock(test, other);
        Exception? inside = null;

        var run = Record.Exception(() => test.Run(() =>
        {
            if (finished)
            {
                other.Start();
                other.Join();
                inside = Record.Exception(test.Dispose);
                return;
            }

            Monitor.Enter(gate);
            try
            {
                other.Start();
                Assert.True(inItsEnd.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
                inside = Record.Exception(test.Dispose);
            }
            finally
            {
                Monitor.Exit(gate);
                other.Join();
            }
        }));

        Assert.IsType<InvalidOperationException>(inside);
        Assert.IsType<ObjectDisposedException>(run);
        test.Dispose();
        using var next = new OahuTestLoop();
        next.Finish();
    }

    // A dispose inside running work, after another thread's end has finished, throws as inside any run, and the test's
    // thread still lets go of the ended loop and what it holds before the exception leaves: as a run under way does
    // before it throws, and with no other use of Oahu needed afterwards.
    [Fact]
    public void A_dispose_inside_running_work_after_another_threads_end_throws_and_lets_go_of_what_the_loop_held()
    {
        var test = new OahuTestLoop();
        var source = new EventSource<object>(hold: 1);
        var held = PublishNew(source);

        var run = Record.Exception(() => test.Run(() =>
        {
            var other = new Thread(test.Dispose);
            other.Start();
            other.Join();
            test.Dispose();
        }));
        var registered = typeof(OahuLoop)
            .GetField("t_current", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null);

        Assert.IsType<InvalidOperationException>(run);
        Assert.Null(registered);
        Assert.False(IsAliveAfterCollecting(held));
        GC.KeepAlive(source);
        test.Dispose();
        using var next = new OahuTestLoop();
        next.Finish();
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

        public Action? Released { get; set; }

        private sealed class Subscription(CustomState state) : IDisposable
        {
            public void Dispose()
            {
                state.ActiveWatches--;
                state.Released?.Invoke();
            }
        }
    }

    private sealed record Row(string Key) : IOahuKeyed;

    // A value whose Equals throws, as a value's code can.
    private sealed class EqualsThrows
    {
        public override bool Equals(object? obj) => throw new FormatException("Equals threw.");

        public override int GetHashCode() => 0;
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

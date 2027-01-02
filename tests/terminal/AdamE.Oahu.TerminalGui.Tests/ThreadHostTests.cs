using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.TerminalGui.Tests;

/// <summary>
/// The host's dispatcher, context and sinks, with the passes of its queue run by hand where Terminal.Gui's main loop
/// would run them at the start of each iteration.
/// </summary>
public sealed class ThreadHostTests
{
    [Fact]
    public void A_state_changes_at_once_and_its_observers_hear_the_settled_value_in_the_next_pass() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var state = new StateSource<int>(41);
        var values = new List<int>();
        using var observation = state.Subscribe(new Observer<int>(values.Add));

        state.Set(42);
        state.Set(43);
        Assert.Equal(43, state.Current);
        Assert.Equal([41], values);

        host.Pump();
        Assert.Equal([41, 43], values);
        host.Pump();
        Assert.Equal([41, 43], values);
        Assert.Empty(host.Ended);
    });

    [Fact]
    public void A_post_runs_nothing_before_it_returns_and_a_pass_runs_what_was_queued_when_it_started() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var dispatcher = host.Host;
        var steps = new List<string>();
        Assert.True(dispatcher.IsOnThread);
        Assert.True(dispatcher.TryPost(() =>
        {
            steps.Add("first");
            // Inside a pass too, a post only queues.
            Assert.True(dispatcher.TryPost(() => steps.Add("posted by first")));
            Assert.Equal(["first"], steps);
        }));

        bool? workerOnThread = null;
        bool? accepted = null;
        var worker = new Thread(() =>
        {
            workerOnThread = dispatcher.IsOnThread;
            accepted = dispatcher.TryPost(() => steps.Add(dispatcher.IsOnThread ? "worker's" : "off thread"));
        });
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
        Assert.False(workerOnThread);
        Assert.True(accepted);
        Assert.Empty(steps);

        host.Pump();
        Assert.Equal(["first", "worker's"], steps);
        host.Pump();
        Assert.Equal(["first", "worker's", "posted by first"], steps);
        host.Pump();
        Assert.Equal(3, steps.Count);
    });

    [Fact]
    public void An_iteration_goes_on_to_another_pass_while_the_queue_holds_work_and_its_time_lasts() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var dispatcher = host.Host;
        var ran = 0;
        dispatcher.TryPost(Chain);

        // With no time for a second pass, an iteration is one pass.
        dispatcher.Iterate(TimeSpan.Zero);
        Assert.Equal(1, ran);

        // With time, it runs what each pass queued, as the code after each of several awaits in a row is queued.
        dispatcher.Iterate(TimeSpan.FromMinutes(5));
        Assert.Equal(20, ran);
        dispatcher.Iterate(TimeSpan.FromMinutes(5));
        Assert.Equal(20, ran);

        // Work that never stops posting does not keep the iteration: it ends when its time is spent.
        var endless = 0;
        dispatcher.TryPost(Endless);
        dispatcher.Iterate(TimeSpan.FromMilliseconds(20));
        var first = endless;
        Assert.True(first >= 1);
        dispatcher.Iterate(TimeSpan.Zero);
        Assert.Equal(first + 1, endless);
        Assert.Empty(host.Ended);

        void Chain()
        {
            var mine = ++ran;
            if (mine == 20)
                return;

            // Inside any pass of an iteration, a post only queues.
            Assert.True(dispatcher.TryPost(Chain));
            Assert.Equal(mine, ran);
        }

        void Endless()
        {
            endless++;
            dispatcher.TryPost(Endless);
        }
    });

    [Fact]
    public void A_pass_started_inside_a_callback_as_a_dialogs_session_starts_one_keeps_the_order() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var steps = new List<int>();
        host.Host.TryPost(() =>
        {
            steps.Add(1);
            host.Host.TryPost(() => steps.Add(4));
            // A session run here iterates the main loop, which runs passes of the same queue.
            host.Pump();
            steps.Add(5);
        });
        host.Host.TryPost(() => steps.Add(2));
        host.Host.TryPost(() => steps.Add(3));

        host.Pump();
        Assert.Equal([1, 2, 3, 4, 5], steps);
    });

    [Fact]
    public void The_threads_context_is_the_hosts_and_posts_to_the_same_queue() => UiThread.Run(() =>
    {
        var before = new SynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(before);
        var host = new ManualHost();
        var context = SynchronizationContext.Current;
        Assert.Same(host.Host, context);
        Assert.Same(context, context!.CreateCopy());

        var steps = new List<string>();
        context.Post(state => steps.Add((string)state!), "posted");
        host.Host.TryPost(() => steps.Add("loop's"));
        Assert.Empty(steps);
        context.Send(state => steps.Add((string)state!), "sent");
        Assert.Equal(["sent"], steps);

        Exception? offThread = null;
        int? resumedOn = null;
        var worker = new Thread(() =>
        {
            offThread = Record.Exception(() => context.Send(_ => { }, null));
            context.Post(_ => resumedOn = Environment.CurrentManagedThreadId, null);
        });
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
        Assert.IsType<NotSupportedException>(offThread);

        host.Pump();
        Assert.Equal(["sent", "posted", "loop's"], steps);
        Assert.Equal(Environment.CurrentManagedThreadId, resumedOn);

        host.End();
        Assert.Same(before, SynchronizationContext.Current);
    });

    [Fact]
    public void The_code_after_an_await_resumes_on_the_ui_thread_in_a_later_pass() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var state = new StateSource<int>(0);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int? resumedOn = null;

        async Task Load()
        {
            await release.Task;
            resumedOn = Environment.CurrentManagedThreadId;
            // A source bound to the loop is changed on its thread, or the change is a fault.
            state.Set(1);
        }

        using var observation = state.Subscribe(new Observer<int>(_ => { }));
        var load = Load();
        var worker = new Thread(() => release.SetResult());
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
        Assert.Null(resumedOn);

        host.Pump();
        Assert.Equal(Environment.CurrentManagedThreadId, resumedOn);
        Assert.True(load.IsCompletedSuccessfully);
        Assert.Equal(1, state.Current);
        Assert.Empty(host.Ended);
    });

    [Fact]
    public void Ending_disposes_the_loop_runs_what_was_accepted_once_and_refuses_the_rest() => UiThread.Run(() =>
    {
        var host = new ManualHost();
        var steps = new List<string>();
        bool? later = null;
        host.Host.TryPost(() =>
        {
            steps.Add(host.Loop.IsDisposed ? "after the loop" : "before the loop");
            later = host.Host.TryPost(() => steps.Add("never"));
        });
        Assert.Same(host.Host, TerminalGuiThreadHost.Active);

        host.End();
        Assert.Equal(["after the loop"], steps);
        Assert.False(later);
        Assert.True(host.Loop.IsDisposed);
        Assert.Null(TerminalGuiThreadHost.Active);
        Assert.False(host.Host.TryPost(() => steps.Add("never")));
        // A continuation that arrives now has no thread to run on, and is dropped without an exception.
        host.Host.Post(_ => steps.Add("never"), null);
        host.Pump();
        Assert.Equal(["after the loop"], steps);

        // The thread is free for another run.
        using var next = new ManualHost();
        Assert.Same(next.Host, TerminalGuiThreadHost.Active);
    });

    [Fact]
    public void A_thread_has_one_run_at_a_time_and_the_loop_uses_the_supplied_trace_handler() => UiThread.Run(() =>
    {
        Action<OahuTraceEvent> trace = _ => { };
        var context = SynchronizationContext.Current;
        var first = new TerminalGuiThreadHost(new OahuHostOptions { OnTrace = trace }, _ => { });
        var loop = first.Start();
        Assert.Same(trace, loop.OnTrace);

        var second = new TerminalGuiThreadHost(null, _ => { });
        Assert.Throws<InvalidOperationException>(() => second.Start());
        Assert.Same(first, SynchronizationContext.Current);
        first.End();
        Assert.Same(context, SynchronizationContext.Current);
    });

    [Fact]
    public void A_thread_that_has_another_loop_is_refused_and_keeps_its_context() => UiThread.Run(() =>
    {
        var context = new SynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);
        using var other = new OahuLoop(new Refusing(), new Sinks(), new Sinks());
        var host = new TerminalGuiThreadHost(null, _ => { });

        Assert.Throws<InvalidOperationException>(() => host.Start());
        Assert.Same(context, SynchronizationContext.Current);
        Assert.Null(TerminalGuiThreadHost.Active);
    });

    [Fact]
    public void A_worker_fault_ends_the_process_on_that_worker_also_after_the_run_has_ended() => UiThread.Run(() =>
    {
        var host = new ManualHost();
        var state = new StateSource<int>(0);
        using var observation = state.Subscribe(new Observer<int>(_ => { }));
        host.End();

        var fault = new ArithmeticException();
        var worker = new Thread(() => state.ReportFault(fault));
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
        Assert.Same(fault, Assert.Single(host.Faults));
        Assert.Equal((fault, worker.ManagedThreadId), Assert.Single(host.Ended));
    });

    [Fact]
    public void A_throwing_observer_faults_the_loop_with_the_original_exception() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var state = new StateSource<int>(0);
        var error = new ArithmeticException();
        using var observation = state.Subscribe(new Observer<int>(value =>
        {
            if (value == 1)
                throw error;
        }));
        state.Set(1);
        host.Pump();
        Assert.Same(error, Assert.Single(host.Faults));
        Assert.Same(error, Assert.Single(host.Ended).Cause);
    });

    [Fact]
    public void A_continuation_that_throws_is_a_fault_and_the_callbacks_after_it_still_run() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var error = new ArithmeticException();
        var ran = false;
        SynchronizationContext.Current!.Post(_ => throw error, null);
        host.Host.TryPost(() => ran = true);

        // In an app the process has ended by then. A test's end returns, and nothing is thrown into the main loop.
        host.Pump();
        Assert.Same(error, Assert.Single(host.Faults));
        Assert.Same(error, Assert.Single(host.Ended).Cause);
        Assert.True(ran);
    });

    [Fact]
    public void A_fault_handler_that_throws_does_not_keep_the_process_from_ending() => UiThread.Run(() =>
    {
        var ended = new List<Exception>();
        var host = new TerminalGuiThreadHost(
            new OahuHostOptions { OnFault = _ => throw new FormatException() }, ended.Add);
        var fault = new ArithmeticException();

        Assert.Throws<FormatException>(() => host.HandleFatalFault(fault));
        Assert.Same(fault, Assert.Single(ended));
    });

    [Fact]
    public void The_failure_handler_receives_the_contract_and_member_without_ending_the_app() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var failure = new OahuFailure(new IOException(), "Tasks", "save");
        host.Host.ReportFailure(failure);
        Assert.Same(failure, Assert.Single(host.Failures));
        Assert.Empty(host.Ended);
    });

    [Fact]
    public void A_failure_handler_that_throws_faults_the_loop() => UiThread.Run(() =>
    {
        var error = new InvalidOperationException();
        var faults = new List<Exception>();
        var ended = new List<Exception>();
        var host = new TerminalGuiThreadHost(
            new OahuHostOptions { OnFailure = _ => throw error, OnFault = faults.Add }, ended.Add);
        host.Start();
        try
        {
            using var exporter = new FailingExporter();
            exporter.Run(0, []);
            Assert.Same(error, Assert.Single(faults));
            Assert.Same(error, Assert.Single(ended));
        }
        finally
        {
            host.End();
        }
    });

    [Fact]
    public void The_default_failure_report_names_types_and_never_writes_to_a_terminal() => UiThread.Run(() =>
    {
        using var host = new ManualHost(handlers: false);
        var error = Console.Error;
        var written = new StringWriter();
        Console.SetError(written);
        try
        {
            host.Host.ReportFailure(new OahuFailure(new IOException("a user's file name"), "Tasks", "save"));
        }
        finally
        {
            Console.SetError(error);
        }

        // A test runner redirects standard error, and only then is the line written there.
        var text = written.ToString();
        if (Console.IsErrorRedirected)
            Assert.Equal("Tasks.save failed: System.IO.IOException" + Environment.NewLine, text);
        else
            Assert.Equal("", text);
        Assert.Empty(host.Ended);
    });

    // Exercise the loop's failure path. A view's own direct method calls do not go through that path.
    private sealed class FailingExporter() : OahuExporter("Probe", 1)
    {
        protected override IDisposable? OpenStream(int stream) => null;

        protected override void CallMember(int member, ReadOnlySpan<byte> argument) =>
            Call(argument, static () => throw new IOException());
    }

    private sealed class Refusing : IOahuDispatcher
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;
        public bool IsOnThread => Environment.CurrentManagedThreadId == _thread;
        public bool TryPost(Action action) => false;
    }

    private sealed class Sinks : IOahuFaultSink, IOahuFailureSink
    {
        public void HandleFatalFault(Exception cause) { }
        public void ReportFailure(OahuFailure failure) { }
    }
}

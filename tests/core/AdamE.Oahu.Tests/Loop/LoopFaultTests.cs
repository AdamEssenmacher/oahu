using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

public sealed class LoopFaultTests
{
    private readonly List<string> _log = [];

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowFromAnObserver() => throw new InvalidOperationException("The observer broke.");

    [Fact]
    public void A_host_can_observe_the_first_fault_from_the_moment_it_is_raised()
    {
        using var host = new LoopHarness();
        Assert.Null(host.Loop.GetFirstFault());
        OahuFaultException? early = null;
        host.Sink.Handling = () => early ??= host.Loop.GetFirstFault();
        var first = new InvalidOperationException("First.");

        host.Loop.RaiseFault(first);
        host.Loop.RaiseFault(new InvalidOperationException("Second."));

        // Inside the sink's call, and after it, the diagnostic names the first fault's type and carries the fault.
        Assert.Same(first, early!.InnerException);
        Assert.Equal("An Oahu fault ended the app: System.InvalidOperationException.", early.Message);
        Assert.True(host.Loop.IsFirstFaultDiagnostic(early));
        var later = Assert.IsType<OahuFaultException>(host.Loop.GetFirstFault());
        Assert.Same(first, later.InnerException);
        Assert.True(host.Loop.IsFirstFaultDiagnostic(later));
        Assert.NotSame(later, host.Loop.GetFirstFault());
        Assert.Same(first, host.Sink.TakeEnd());
    }

    [Fact]
    public void A_fault_has_the_sink_end_the_app_inside_the_entry_that_raised_it_and_posts_nothing()
    {
        using var host = new LoopHarness();
        var runningThen = new List<string>();
        host.Sink.Handling = () => runningThen.Add(_log[^1]);
        host.Loop.Enqueue(new LoggingEntry("throws", _log, ThrowFromAnObserver));
        host.Loop.Enqueue(new LoggingEntry("modal", _log, host.Dispatcher.RunPosted));
        host.Loop.Enqueue(new LoggingEntry("after", _log));

        host.Dispatcher.RunNext();

        // The sink was asked on this thread, with the entry that threw still running. An app's process ends there.
        Assert.Equal(["throws"], runningThen);
        var fault = host.Sink.TakeEnd();
        Assert.Same(Assert.Single(host.Sink.Faults), fault);
        Assert.Equal(Environment.CurrentManagedThreadId, host.Sink.ThreadOf(fault));

        // This sink returned, as a test's does. Nothing was posted and nothing is thrown, so the entry that pumps the
        // run loop meets nothing, and the turn goes on.
        Assert.Equal(["throws", "modal", "after"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.False(host.Loop.IsTurnRunning);
        Assert.True(host.Loop.IsFaulted);
        Assert.Empty(host.EndedItself);
        Assert.Empty(host.FailFasts);
    }

    [Fact]
    public void An_end_of_the_app_that_a_sink_throws_later_instead_of_ending_the_app_is_a_new_fault_where_Oahu_meets_it()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("throws", _log, ThrowFromAnObserver));

        // A sink must end the app by a call. If one throws the end of the app later, and that reaches code Oahu
        // called, here the next entry of the turn, it is what any exception from that code is: a fault, handed to the
        // sink in turn, and never swallowed.
        ThrownEnd? thrown = null;
        host.Loop.Enqueue(new LoggingEntry("throws the end", _log, () =>
        {
            thrown = new ThrownEnd(host.Sink.Faults[0]);
            throw thrown;
        }));
        host.Loop.Enqueue(new LoggingEntry("after", _log));

        host.Dispatcher.RunNext();

        var first = host.Sink.TakeEnd();
        Assert.Same(first, thrown!.InnerException);
        Assert.Same(thrown, host.Sink.TakeEnd());
        Assert.Equal(0, host.Sink.EndsLeft);
        Assert.Equal(["throws", "throws the end", "after"], _log);
    }

    [Theory]
    [InlineData(typeof(MessageThrowsException))]
    [InlineData(typeof(ToStringThrowsException))]
    public void A_fault_whose_own_text_throws_is_handed_over_and_named_by_its_type(Type type)
    {
        using var host = new LoopHarness();
        var fault = (Exception)Activator.CreateInstance(type)!;
        host.Loop.Enqueue(new LoggingEntry("throws", _log, () => throw fault));

        var escaped = Record.Exception(host.Dispatcher.RunNext);

        Assert.Null(escaped);
        Assert.Same(fault, host.Sink.TakeEnd());
        Assert.Equal("An Oahu fault ended the app: " + type.FullName + ".", host.Loop.GetFirstFault()!.Message);
        Assert.Empty(host.EndedItself);
        Assert.Empty(host.FailFasts);
    }

    [Fact]
    public void An_entry_that_throws_is_reported_once_and_the_turn_goes_on()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log));
        host.Loop.Enqueue(new LoggingEntry("throws", _log, ThrowFromAnObserver));
        host.Loop.Enqueue(new LoggingEntry("b", _log));

        host.Dispatcher.RunNext();

        Assert.Equal(["a", "throws", "b"], _log);
        var fault = Assert.IsType<InvalidOperationException>(Assert.Single(host.Sink.Faults));
        Assert.Equal("The observer broke.", fault.Message);
    }

    [Fact]
    public void The_sink_gets_the_fault_itself_with_its_own_stack_trace()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("throws", _log, ThrowFromAnObserver));
        host.Dispatcher.RunNext();

        Assert.Equal(0, host.Dispatcher.PostedCount);
        var fault = host.Sink.TakeEnd();

        Assert.Same(Assert.Single(host.Sink.Faults), fault);
        Assert.Contains(nameof(ThrowFromAnObserver), fault.StackTrace);
        Assert.Equal(host.Sink.TraceWhenReported(fault), fault.StackTrace);
    }

    [Fact]
    public void Each_fault_ends_the_app_and_the_same_exception_raised_twice_is_one_fault()
    {
        using var host = new LoopHarness();
        var shared = new InvalidOperationException("Shared.");
        host.Loop.Enqueue(new LoggingEntry("first", _log, () => throw shared));
        host.Loop.Enqueue(new LoggingEntry("again", _log, () => throw shared));
        host.Loop.Enqueue(new LoggingEntry("other", _log, ThrowFromAnObserver));

        host.Dispatcher.RunNext();

        Assert.Equal(["first", "again", "other"], _log);
        Assert.Equal(2, host.Sink.Faults.Count);
        Assert.Same(shared, host.Sink.TakeEnd());
        Assert.IsType<InvalidOperationException>(host.Sink.TakeEnd());
        Assert.Same(shared, host.Loop.GetFirstFault()!.InnerException);
    }

    [Fact]
    public void A_fault_raised_on_another_thread_is_handed_over_there_and_ends_the_app_there()
    {
        using var host = new LoopHarness();
        var fault = new InvalidOperationException("From a pool thread.");
        var raisingThread = 0;

        OtherThread.Run(() =>
        {
            raisingThread = Environment.CurrentManagedThreadId;
            host.Loop.RaiseFault(fault);
        });

        Assert.Same(fault, host.Sink.TakeEnd());
        Assert.Equal(raisingThread, host.Sink.ThreadOf(fault));
        Assert.NotEqual(Environment.CurrentManagedThreadId, raisingThread);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_thread_check_on_another_thread_reports_one_exception_and_throws_another_to_the_caller()
    {
        using var host = new LoopHarness();

        var thrown = OtherThread.Catch(() => host.Loop.CheckThread("A source was changed off its loop's thread."));

        var caught = Assert.IsType<OahuFaultException>(thrown);
        var reported = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.NotSame(reported, caught);
        Assert.Equal("A source was changed off its loop's thread.", reported.Message);
        Assert.Equal(reported.Message, caught.Message);

        // The reported one has the trace of the call that broke the rule, and keeps it: it is never thrown.
        Assert.Contains(
            nameof(A_thread_check_on_another_thread_reports_one_exception_and_throws_another_to_the_caller),
            reported.StackTrace);
        Assert.Equal(host.Sink.TraceWhenReported(reported), reported.StackTrace);

        // The thrown one has the trace of its own unwinding, from the check.
        Assert.Contains(nameof(OahuLoop.CheckThread), caught.StackTrace);

        Assert.Same(reported, host.Sink.TakeEnd());
    }

    [Fact]
    public void A_thread_check_on_the_loops_thread_does_nothing()
    {
        using var host = new LoopHarness();

        host.Loop.CheckThread("Not raised.");

        Assert.Empty(host.Sink.Faults);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.False(host.Loop.IsFaulted);
    }

    [Fact]
    public void A_thread_checks_exception_raised_again_by_its_caller_is_not_reported_twice()
    {
        using var host = new LoopHarness();
        OahuFaultException? thrown = null;
        string? reportedTrace = null;
        host.Loop.Enqueue(new LoggingEntry("checks", _log, () =>
        {
            thrown = Assert.IsType<OahuFaultException>(OtherThread.Catch(() => host.Loop.CheckThread("Off the thread.")));
            reportedTrace = Assert.Single(host.Sink.Faults).StackTrace;
            throw thrown;
        }));

        host.Loop.Drain();
        OtherThread.Run(() => host.Loop.RaiseFault(thrown!));

        var reported = Assert.Single(host.Sink.Faults);
        Assert.NotSame(thrown, reported);
        Assert.Equal(reportedTrace, reported.StackTrace);

        // One end of the app, and only the turn posted for the entry, which the drain ran first.
        Assert.Same(reported, host.Sink.TakeEnd());
        Assert.Equal(0, host.Sink.EndsLeft);
        host.Dispatcher.RunNext();
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_fault_already_reported_raised_again_allocates_nothing()
    {
        using var host = new LoopHarness();
        var fault = new InvalidOperationException("Once.");
        host.Loop.RaiseFault(fault);

        var allocated = Allocations.Smallest(() => host.Loop.RaiseFault(fault));

        Assert.Equal(0, allocated);
        Assert.Single(host.Sink.Faults);
    }

    [Fact]
    public void A_sink_that_throws_has_the_loop_end_the_process_itself_with_the_fault_and_what_the_sink_threw()
    {
        using var host = new LoopHarness();
        var fault = new InvalidOperationException("Broken.");
        host.Sink.Throws = true;

        var escaped = Record.Exception(() => host.Loop.RaiseFault(fault));

        // What the sink threw does not go on through whatever raised the fault.
        Assert.Null(escaped);
        Assert.Same(fault, host.Sink.TakeEnd());
        var both = Assert.IsType<AggregateException>(Assert.Single(host.EndedItself));
        Assert.StartsWith("The fault sink threw when it handled an Oahu fault", both.Message);
        Assert.Same(fault, both.InnerExceptions[0]);
        Assert.Equal("The crash reporter is gone.", both.InnerExceptions[1].Message);
        Assert.Equal(2, both.InnerExceptions.Count);
        Assert.Empty(host.FailFasts);

        // The loop's first fault is the fault, not what the sink threw.
        Assert.Same(fault, host.Loop.GetFirstFault()!.InnerException);
    }

    [Theory]
    [InlineData(nameof(PostMode.Refuses))]
    [InlineData(nameof(PostMode.Throws))]
    [InlineData(nameof(PostMode.RunsInline))]
    public void A_fault_ends_the_app_whatever_the_dispatcher_does(string mode)
    {
        using var host = new LoopHarness();
        var fault = new InvalidOperationException("Broken.");
        host.Dispatcher.Mode = Enum.Parse<PostMode>(mode);

        host.Loop.RaiseFault(fault);

        // Ending the app needs nothing from the dispatcher, which is not asked.
        Assert.Same(fault, host.Sink.TakeEnd());
        Assert.Equal(0, host.Sink.EndsLeft);
        Assert.Equal(0, host.Dispatcher.Refusals);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.EndedItself);
        Assert.Empty(host.FailFasts);
    }

    [Fact]
    public void A_later_fault_leaves_the_first_fault_diagnostic_as_it_was()
    {
        using var host = new LoopHarness();
        var first = new InvalidOperationException("First.");
        var second = new ArgumentException("Second.");
        host.Loop.RaiseFault(first);
        var before = host.Loop.GetFirstFault()!;
        host.Loop.RaiseFault(second);

        Assert.Same(first, host.Sink.TakeEnd());
        Assert.Same(second, host.Sink.TakeEnd());
        var diagnostic = host.Loop.GetFirstFault()!;
        Assert.Same(first, diagnostic.InnerException);
        Assert.Equal(before.Message, diagnostic.Message);
    }

    [Theory]
    [InlineData(typeof(OutOfMemoryException))]
    [InlineData(typeof(InvalidOperationException))]
    public void A_report_that_goes_wrong_unexpectedly_fails_fast_naming_both_types_and_reading_neither(Type failure)
    {
        using var host = new LoopHarness();
        var fault = new HookTextException(() => throw new InvalidOperationException("The fault's text was read."));
        host.Loop.EndProcessItself = _ => throw (Exception)Activator.CreateInstance(failure)!;
        host.Sink.Throws = true;

        var escaped = Record.Exception(() => host.Loop.RaiseFault(fault));

        Assert.Null(escaped);
        Assert.Equal(
            [
                "An Oahu fault ended the app: " + typeof(HookTextException).FullName + ". The loop could not hand it to " +
                "the fault sink: " + failure.FullName + ".",
            ],
            host.FailFasts);
    }

    [Fact]
    public void By_default_the_loop_ends_the_process_itself_with_EndProcess_and_fails_fast_when_handling_goes_wrong()
    {
        var loop = new OahuLoop(new FakeDispatcher(), new RecordingFaultSink(), new RecordingFailureSink());
        try
        {
            Assert.Equal(OahuLoop.EndProcess, loop.EndProcessItself);
            Assert.Equal(Environment.FailFast, loop.FailFast);
        }
        finally
        {
            loop.Dispose();
        }

        Assert.Throws<ArgumentNullException>("cause", () => OahuLoop.EndProcess(null!));
    }

    private const string Named = "An Oahu fault ended the app: System.InvalidOperationException.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ending_the_process_starts_the_deadline_then_raises_the_event_and_fails_fast_with_the_fault_written_out(
        bool raisingThrows)
    {
        var cause = new InvalidOperationException("The observer broke.");
        object? raised = null;
        var calls = new List<string>();
        var ending = new ProcessEnding(
            deadlineWords => calls.Add("prepare: " + deadlineWords),
            exception =>
            {
                raised = exception;
                calls.Add("raise");
                if (raisingThrows)
                    throw new InvalidOperationException("A handler broke.");
            },
            lastWords => calls.Add("fail fast: " + lastWords),
            () => calls.Add("wait"));

        ending.End(cause);

        Assert.Equal(
            [
                "prepare: " + Named + " The app's crash handlers did not return within 5 seconds.",
                "raise",
                "fail fast: " + Named + Environment.NewLine + cause,
            ],
            calls);
        var end = Assert.IsType<OahuFaultException>(raised);
        Assert.Equal(Named, end.Message);
        Assert.Same(cause, end.InnerException);
    }

    [Fact]
    public void Ending_the_process_reads_nothing_of_the_faults_own_until_the_deadline_has_started()
    {
        var calls = new List<string>();
        var cause = new HookTextException(() => calls.Add("read"));
        var ending = new ProcessEnding(
            _ => calls.Add("prepare"),
            _ => calls.Add("raise"),
            lastWords => calls.Add("fail fast: " + lastWords),
            () => calls.Add("wait"));

        ending.End(cause);

        var named = "An Oahu fault ended the app: " + typeof(HookTextException).FullName + ".";
        // It is read before the event is raised: raising it on NativeAOT reads it too, under a lock failing fast needs.
        Assert.Equal(["prepare", "read", "raise", "fail fast: " + named + Environment.NewLine + "Its text."], calls);
    }

    [Fact]
    public void A_fault_whose_text_throws_ends_the_process_named_by_its_type()
    {
        var calls = new List<string>();
        var ending = new ProcessEnding(
            _ => { },
            _ => calls.Add("raise"),
            lastWords => calls.Add("fail fast: " + lastWords),
            () => calls.Add("wait"));

        ending.End(new ToStringThrowsException());

        Assert.Equal(
            ["raise", "fail fast: An Oahu fault ended the app: " + typeof(ToStringThrowsException).FullName + "."],
            calls);
    }

    [Fact]
    public void Without_a_deadline_the_apps_crash_handlers_do_not_run_and_the_process_ends_at_once()
    {
        var calls = new List<string>();
        var ending = new ProcessEnding(
            _ => throw new OutOfMemoryException(),
            _ => calls.Add("raise"),
            lastWords => calls.Add("fail fast: " + lastWords),
            () => calls.Add("wait"));

        ending.End(new HookTextException(() => calls.Add("read")));

        Assert.Equal(["fail fast: An Oahu fault ended the app: " + typeof(HookTextException).FullName + "."], calls);
    }

    [Fact]
    public void A_fault_raised_by_a_handler_ends_the_process_at_once_with_the_first_cause()
    {
        var first = new InvalidOperationException("First.");
        var calls = new List<string>();
        ProcessEnding? ending = null;
        ending = new ProcessEnding(
            _ => { },
            _ =>
            {
                calls.Add("raise");

                // The handler is the app's code. It breaks a rule of the seam, and its fault comes back here.
                ending!.End(new ArgumentException("The handler's own."));
            },
            lastWords => calls.Add("fail fast: " + lastWords),
            () => calls.Add("wait"));

        ending.End(first);

        // The handlers ran once, and the process ends with the first cause, without waiting. In a process the first
        // fail-fast does not return; the stand-in does, so the outer call's is recorded too.
        Assert.Equal(
            [
                "raise",
                "fail fast: " + Named + " Another fault was raised while the process was ending.",
                "fail fast: " + Named + Environment.NewLine + first,
            ],
            calls);
    }

    [Fact]
    public void A_fault_raised_by_the_faults_own_text_ends_the_process_at_once_with_the_first_cause()
    {
        var calls = new List<string>();
        ProcessEnding? ending = null;
        var first = new HookTextException(() => ending!.End(new ArgumentException("Raised as the text was read.")));
        ending = new ProcessEnding(
            _ => { },
            _ => calls.Add("raise"),
            lastWords => calls.Add("fail fast: " + lastWords),
            () => calls.Add("wait"));

        ending.End(first);

        // The text is read before the handlers run, so they never run for it. In a process the first fail-fast does not
        // return; the stand-in does, so the rest is recorded too.
        var named = "An Oahu fault ended the app: " + typeof(HookTextException).FullName + ".";
        Assert.Equal(
            [
                "fail fast: " + named + " Another fault was raised while the process was ending.",
                "raise",
                "fail fast: " + named + Environment.NewLine + "Its text.",
            ],
            calls);
    }

    [Fact]
    public void A_fault_on_another_thread_while_the_process_is_ending_waits_for_the_end_and_runs_nothing()
    {
        var first = new InvalidOperationException("First.");
        var calls = new List<string>();
        var thread = Environment.CurrentManagedThreadId;
        var waitedOn = 0;
        ProcessEnding? ending = null;
        ending = new ProcessEnding(
            _ =>
            {
                lock (calls)
                    calls.Add("prepare");
            },
            _ =>
            {
                lock (calls)
                    calls.Add("raise");

                // While the handlers record the first crash, another thread faults.
                OtherThread.Run(() => ending!.End(new ArgumentException("Another thread's.")));
            },
            lastWords =>
            {
                lock (calls)
                    calls.Add("fail fast: " + lastWords);
            },
            () =>
            {
                waitedOn = Environment.CurrentManagedThreadId;
                lock (calls)
                    calls.Add("wait");
            });

        ending.End(first);

        // In a process the other thread waits for good, and the first thread or its deadline ends the process. The
        // stand-in returns.
        Assert.Equal(["prepare", "raise", "wait", "fail fast: " + Named + Environment.NewLine + first], calls);
        Assert.NotEqual(0, waitedOn);
        Assert.NotEqual(thread, waitedOn);
    }

    [Fact]
    public void Crash_handlers_have_five_seconds_before_the_process_ends_anyway()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), ProcessEnding.ReportingTime);
    }

    // A fault whose message and text run what the test gives it.
    private sealed class HookTextException(Action reading) : Exception
    {
        public override string Message
        {
            get
            {
                reading();
                return "Its message.";
            }
        }

        public override string ToString()
        {
            reading();
            return "Its text.";
        }
    }

    [Fact]
    public void A_dispatcher_that_runs_the_turn_inside_TryPost_is_a_fault_and_the_turn_does_not_run_there()
    {
        using var host = new LoopHarness();
        host.Dispatcher.Mode = PostMode.RunsInline;

        host.Loop.Enqueue(new LoggingEntry("a", _log));

        Assert.Empty(_log);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("before IOahuDispatcher.TryPost returned", fault.Message);
        Assert.Contains("MainThread.BeginInvokeOnMainThread", fault.Message);
        Assert.Contains(nameof(FakeDispatcher.TryPost), fault.StackTrace);
        Assert.True(host.Loop.IsFaulted);

        // The app ends without the dispatcher.
        Assert.Same(fault, host.Sink.TakeEnd());
        Assert.Empty(host.EndedItself);

        // The faulted loop dropped the entry, and takes no more.
        host.Dispatcher.Mode = PostMode.Queues;
        host.Loop.Enqueue(new LoggingEntry("b", _log));
        host.Loop.Drain();
        Assert.Empty(_log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_faulted_loop_finishes_its_turn_then_takes_no_more_work()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("throws", _log, ThrowFromAnObserver));
        host.Loop.Enqueue(new LoggingEntry("queued before", _log, () =>
            host.Loop.Enqueue(new LoggingEntry("queued after", _log))));
        host.Loop.Enqueue(new LoggingEntry("also before", _log));

        host.Dispatcher.RunNext();

        Assert.Equal(["throws", "queued before", "also before"], _log);
        Assert.True(host.Loop.IsFaulted);

        host.Loop.Enqueue(new LoggingEntry("later", _log));
        host.Loop.Drain();

        Assert.Equal(["throws", "queued before", "also before"], _log);
        Assert.Single(host.Sink.Faults);

        // Nothing is posted: no turn, and the end of the app is not a post.
        Assert.Equal(0, host.Dispatcher.PostedCount);
        host.Sink.TakeEnd();
        Assert.Same(host.Loop, OahuLoop.ForCurrentThread);
    }

    [Fact]
    public void A_fault_from_another_thread_leaves_the_posted_turn_nothing_to_run()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log));

        OtherThread.Run(() => host.Loop.RaiseFault(new InvalidOperationException("Elsewhere.")));
        host.Dispatcher.RunNext();

        Assert.Empty(_log);
        host.Sink.TakeEnd();
    }

    [Fact]
    public void A_posted_turn_run_off_the_loops_thread_is_a_fault_and_runs_nothing()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log));

        OtherThread.Run(host.Dispatcher.RunNext);

        Assert.Empty(_log);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("off the loop's thread", fault.Message);
        Assert.Same(fault, host.Sink.TakeEnd());
    }

    private sealed class MessageThrowsException : Exception
    {
        public override string Message => throw new InvalidOperationException("The Message getter broke.");
    }

    private sealed class ToStringThrowsException() : Exception("No string for you.")
    {
        public override string ToString() => throw new InvalidOperationException("ToString broke.");
    }
}

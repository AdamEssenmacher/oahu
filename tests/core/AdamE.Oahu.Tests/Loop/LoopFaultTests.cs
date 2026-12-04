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
    public void A_host_can_observe_the_first_cause_while_its_report_is_in_progress()
    {
        using var host = new LoopHarness();
        Assert.Null(host.Loop.GetFirstFault());
        OahuFaultException? early = null;
        var first = new ReadingMessageException(() => early = host.Loop.GetFirstFault());
        host.Sink.Throws = true;
        host.Loop.RaiseFault(first);

        Assert.Same(first, early!.InnerException);
        Assert.True(host.Loop.IsFirstFaultDiagnostic(early));
        var completed = Assert.IsType<OahuFaultException>(host.Loop.GetFirstFault());
        var failures = Assert.IsType<AggregateException>(completed.InnerException);
        Assert.Same(first, failures.InnerExceptions[0]);
        Assert.Equal(2, failures.InnerExceptions.Count);
        Assert.True(host.Loop.IsFirstFaultDiagnostic(completed));
        Assert.NotSame(completed, host.Loop.GetFirstFault());

        var end = host.Sink.TakeEnd();
        Assert.Equal(end.Message, completed.Message);
        Assert.False(host.Loop.IsFirstFaultDiagnostic(end));
    }

    private sealed class ReadingMessageException(Action reading) : Exception
    {
        public override string Message
        {
            get
            {
                reading();
                return "First.";
            }
        }
    }

    [Fact]
    public void A_fault_has_the_sink_end_the_app_inside_the_entry_that_raised_it_and_posts_nothing()
    {
        using var host = new LoopHarness();
        var reportedByThen = 0;
        var runningThen = new List<string>();
        host.Sink.Ending = () =>
        {
            reportedByThen = host.Sink.Faults.Count;
            runningThen.Add(_log[^1]);
        };
        host.Loop.Enqueue(new LoggingEntry("throws", _log, ThrowFromAnObserver));
        host.Loop.Enqueue(new LoggingEntry("modal", _log, host.Dispatcher.RunPosted));
        host.Loop.Enqueue(new LoggingEntry("after", _log));

        host.Dispatcher.RunNext();

        // The sink was asked on this thread, after the report, with the entry that threw still running. An app's
        // process ends there.
        Assert.Equal(1, reportedByThen);
        Assert.Equal(["throws"], runningThen);
        var end = host.Sink.TakeEnd();
        Assert.Same(Assert.Single(host.Sink.Faults), end.InnerException);
        Assert.Equal(Environment.CurrentManagedThreadId, host.Sink.EndThreadOf(end));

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
        // called, here the next entry of the turn, it is what any exception from that code is: a fault, reported and
        // ended again, and never swallowed.
        host.Loop.Enqueue(new LoggingEntry("throws the end", _log, () => throw host.Sink.Ends[0]));
        host.Loop.Enqueue(new LoggingEntry("after", _log));

        host.Dispatcher.RunNext();

        var first = host.Sink.TakeEnd();
        Assert.Equal(2, host.Sink.Faults.Count);
        Assert.Same(first, host.Sink.Faults[1]);
        Assert.Same(first, host.Sink.TakeEnd().InnerException);
        Assert.Equal(["throws", "throws the end", "after"], _log);
    }

    [Fact]
    public void A_fault_whose_Message_throws_is_reported_and_named_by_its_type()
    {
        using var host = new LoopHarness();
        var fault = new MessageThrowsException();
        host.Loop.Enqueue(new LoggingEntry("throws", _log, () => throw fault));

        var escaped = Record.Exception(host.Dispatcher.RunNext);

        Assert.Null(escaped);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        var end = host.Sink.TakeEnd();
        Assert.Equal("An Oahu fault ended the app: " + typeof(MessageThrowsException).FullName, end.Message);
        Assert.Same(fault, end.InnerException);
        Assert.Empty(host.FailFasts);
    }

    [Fact]
    public void A_fault_whose_ToString_throws_is_reported_and_ends_the_app()
    {
        using var host = new LoopHarness();
        var fault = new ToStringThrowsException();

        var escaped = Record.Exception(() => host.Loop.RaiseFault(fault));

        Assert.Null(escaped);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        var end = host.Sink.TakeEnd();
        Assert.Equal(
            "An Oahu fault ended the app: " + typeof(ToStringThrowsException).FullName + ": No string for you.",
            end.Message);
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
    public void The_end_of_the_app_names_the_fault_and_carries_it_with_its_own_stack_trace()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("throws", _log, ThrowFromAnObserver));
        host.Dispatcher.RunNext();
        var fault = Assert.Single(host.Sink.Faults);

        Assert.Equal(0, host.Dispatcher.PostedCount);
        var end = host.Sink.TakeEnd();

        Assert.Same(fault, end.InnerException);
        Assert.Equal(
            "An Oahu fault ended the app: System.InvalidOperationException: The observer broke.", end.Message);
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
        Assert.Same(shared, host.Sink.Faults[0]);
        Assert.Equal(2, host.Sink.Ends.Count);
        Assert.Same(shared, host.Sink.TakeEnd().InnerException);
        Assert.Same(host.Sink.Faults[1], host.Sink.TakeEnd().InnerException);
        Assert.Same(shared, host.Loop.GetFirstFault()!.InnerException);
    }

    [Fact]
    public void A_fault_raised_on_another_thread_is_reported_there_and_ends_the_app_there()
    {
        using var host = new LoopHarness();
        var fault = new InvalidOperationException("From a pool thread.");
        var raisingThread = 0;

        OtherThread.Run(() =>
        {
            raisingThread = Environment.CurrentManagedThreadId;
            host.Loop.RaiseFault(fault);
        });

        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.Equal(raisingThread, host.Sink.ThreadOf(fault));
        Assert.NotEqual(Environment.CurrentManagedThreadId, raisingThread);
        var end = host.Sink.TakeEnd();
        Assert.Same(fault, end.InnerException);
        Assert.Equal(raisingThread, host.Sink.EndThreadOf(end));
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

        Assert.Same(reported, host.Sink.TakeEnd().InnerException);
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
        Assert.Same(reported, host.Sink.TakeEnd().InnerException);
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
    public void A_sink_that_throws_does_not_stop_the_end_of_the_app_which_carries_both_exceptions()
    {
        using var host = new LoopHarness();
        var fault = new InvalidOperationException("Broken.");
        host.Sink.Throws = true;

        host.Loop.RaiseFault(fault);

        Assert.Empty(host.EndedItself);
        Assert.Empty(host.FailFasts);
        var end = host.Sink.TakeEnd();
        Assert.StartsWith("An Oahu fault ended the app: System.InvalidOperationException: Broken.", end.Message);
        Assert.Contains("fault sink threw", end.Message);
        var both = Assert.IsType<AggregateException>(end.InnerException);
        Assert.Same(fault, both.InnerExceptions[0]);
        Assert.Equal("The crash reporter is gone.", both.InnerExceptions[1].Message);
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
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        var end = host.Sink.TakeEnd();
        Assert.Same(fault, end.InnerException);
        Assert.Equal("An Oahu fault ended the app: System.InvalidOperationException: Broken.", end.Message);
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
        var second = new InvalidOperationException("Second.");
        host.Loop.RaiseFault(first);
        host.Loop.RaiseFault(second);

        var firstEnd = host.Sink.TakeEnd();
        Assert.Same(first, firstEnd.InnerException);
        Assert.Same(second, host.Sink.TakeEnd().InnerException);
        var diagnostic = host.Loop.GetFirstFault()!;
        Assert.Same(first, diagnostic.InnerException);
        Assert.Equal(firstEnd.Message, diagnostic.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_sink_that_throws_when_asked_to_end_the_app_has_the_loop_end_the_process_itself(bool reportThrowsToo)
    {
        using var host = new LoopHarness();
        var fault = new InvalidOperationException("Broken.");
        host.Sink.Throws = reportThrowsToo;
        host.Sink.EndThrows = true;

        var escaped = Record.Exception(() => host.Loop.RaiseFault(fault));

        // What the sink threw does not go on through whatever raised the fault.
        Assert.Null(escaped);
        var asked = host.Sink.TakeEnd();
        var end = Assert.Single(host.EndedItself);
        Assert.StartsWith(asked.Message, end.Message);
        Assert.Contains("threw when it was asked to end the app, so the loop ended the process itself", end.Message);

        // One list: the fault, then what the sink threw, in the order it threw it.
        var all = Assert.IsType<AggregateException>(end.InnerException);
        Assert.Same(fault, all.InnerExceptions[0]);
        Assert.Equal(
            reportThrowsToo ? ["The crash reporter is gone.", "The app would not end."] : ["The app would not end."],
            all.InnerExceptions.Skip(1).Select(thrown => thrown.Message));
        Assert.Empty(host.FailFasts);

        var diagnostic = host.Loop.GetFirstFault()!;
        Assert.Equal(end.Message, diagnostic.Message);
        Assert.Same(end.InnerException, diagnostic.InnerException);
    }

    [Fact]
    public void By_default_the_loop_ends_the_process_itself_with_EndProcess_and_fails_fast_when_a_report_goes_wrong()
    {
        var loop = new OahuLoop(new FakeDispatcher(), new RecordingFaultSink());
        try
        {
            Assert.Equal(OahuLoop.EndProcess, loop.EndProcessItself);
            Assert.Equal(Environment.FailFast, loop.FailFast);
        }
        finally
        {
            loop.Dispose();
        }

        Assert.Throws<ArgumentNullException>("end", () => OahuLoop.EndProcess(null!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ending_the_process_keeps_it_alive_raises_the_unhandled_exception_event_then_fails_fast_even_if_raising_throws(
        bool raisingThrows)
    {
        var end = new OahuFaultException("The end.");
        var calls = new List<string>();
        var ending = new ProcessEnding(
            exception =>
            {
                Assert.Same(end, exception);
                calls.Add("prepare");
            },
            exception =>
            {
                Assert.Same(end, exception);
                calls.Add("raise");
                if (raisingThrows)
                    throw new InvalidOperationException("A handler broke.");
            },
            (message, exception) =>
            {
                Assert.Equal(end.Message, message);
                Assert.Same(end, exception);
                calls.Add("fail fast");
            },
            _ => calls.Add("wait"));

        ending.End(end);

        Assert.Equal(["prepare", "raise", "fail fast"], calls);
    }

    [Fact]
    public void A_handler_of_the_event_that_raises_a_fault_ends_the_process_at_once_with_the_first_end()
    {
        var first = new OahuFaultException("The first end.");
        var nested = new OahuFaultException("The handler's own.");
        var calls = new List<string>();
        ProcessEnding? ending = null;
        ending = new ProcessEnding(
            _ => { },
            exception =>
            {
                calls.Add("raise " + ((Exception)exception).Message);

                // The handler is the app's code. It breaks a rule of the seam, and the fault's end comes back here.
                if (ReferenceEquals(exception, first))
                    ending!.End(nested);
            },
            (message, exception) =>
            {
                Assert.Equal(exception.Message, message);
                calls.Add("fail fast " + message);
            },
            _ => calls.Add("wait"));

        ending.End(first);

        // The handlers ran once, for the first end, and the process ends with it, without waiting. In a process the
        // first fail-fast does not return; the stand-in does, so the outer call's is recorded too.
        Assert.Equal(["raise The first end.", "fail fast The first end.", "fail fast The first end."], calls);
    }

    [Theory]
    [InlineData("the time is up")]
    [InlineData("the wait is interrupted")]
    public void A_fault_on_another_thread_while_the_process_is_ending_waits_a_while_then_ends_it_with_the_first_end(
        string how)
    {
        var first = new OahuFaultException("The first end.");
        var second = new OahuFaultException("Another thread's.");
        var calls = new List<string>();
        var thread = Environment.CurrentManagedThreadId;
        var waitedOn = 0;
        var waitedFor = TimeSpan.Zero;
        ProcessEnding? ending = null;
        ending = new ProcessEnding(
            _ => { },
            exception =>
            {
                lock (calls)
                    calls.Add("raise " + ((Exception)exception).Message);

                // While the handlers record the first crash, another thread faults.
                OtherThread.Run(() => ending!.End(second));
            },
            (message, _) =>
            {
                lock (calls)
                    calls.Add("fail fast " + message);
            },
            time =>
            {
                waitedOn = Environment.CurrentManagedThreadId;
                waitedFor = time;
                lock (calls)
                    calls.Add("wait");
                if (how == "the wait is interrupted")
                    throw new ThreadInterruptedException();
            });

        ending.End(first);

        // In a process the first thread's fail-fast ends it while the other waits, unless its handlers take longer than
        // the wait, or wait for that thread. Then the other thread ends it, with the first end, and raises nothing.
        Assert.Equal(["raise The first end.", "wait", "fail fast The first end.", "fail fast The first end."], calls);
        Assert.NotEqual(0, waitedOn);
        Assert.NotEqual(thread, waitedOn);
        Assert.Equal(ProcessEnding.ReportingTime, waitedFor);
    }

    [Fact]
    public void The_process_waits_five_seconds_at_most_for_another_thread_to_end_it()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), ProcessEnding.ReportingTime);
    }

    [Fact]
    public void A_fault_is_reported_before_its_own_Message_is_read()
    {
        using var host = new LoopHarness();
        var reportedWhenRead = -1;
        var fault = new FaultWithMessage(() => reportedWhenRead = host.Sink.Faults.Count);

        host.Loop.RaiseFault(fault);

        Assert.Equal(1, reportedWhenRead);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void A_fault_whose_Message_raises_another_reaches_the_sink_before_the_other()
    {
        using var host = new LoopHarness();
        var second = new InvalidOperationException("Raised by the Message getter.");
        var first = new FaultWithMessage(() => host.Loop.RaiseFault(second));

        host.Loop.RaiseFault(first);

        Assert.Equal([first, second], host.Sink.Faults);
    }

    private sealed class FaultWithMessage(Action reading) : Exception
    {
        public override string Message
        {
            get
            {
                reading();
                return "Read.";
            }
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
        Assert.Same(fault, host.Sink.TakeEnd().InnerException);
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
        Assert.Same(fault, host.Sink.TakeEnd().InnerException);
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

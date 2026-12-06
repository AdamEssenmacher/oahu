using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Sources;
using AdamE.Oahu.Wire;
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

        var thrown = OtherThread.Catch(() => ChangeASourceOffItsLoopsThread(host.Loop));

        var caught = Assert.IsType<OahuFaultException>(thrown);
        var reported = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.NotSame(reported, caught);
        Assert.Equal("A source was changed off its loop's thread.", reported.Message);
        Assert.Equal(reported.Message, caught.Message);

        // The reported one has the trace of the call that broke the rule, and keeps it: it is never thrown.
        Assert.Contains(nameof(ChangeASourceOffItsLoopsThread), reported.StackTrace);
        Assert.Equal(host.Sink.TraceWhenReported(reported), reported.StackTrace);

        // The thrown one has the trace of its own unwinding, which is not the reported one's. It may not name the
        // check, which the runtime can compile into its caller. It names the caller, which is never compiled into
        // its own, so it came out of the check: one thrown by the code that called the caller would not name it.
        Assert.NotEqual(reported.StackTrace, caught.StackTrace);
        Assert.Contains(nameof(ChangeASourceOffItsLoopsThread), caught.StackTrace);

        Assert.Same(reported, host.Sink.TakeEnd());
    }

    // Breaks the rule and does nothing else. It is not inlined, so its frame is in each trace of the check's.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ChangeASourceOffItsLoopsThread(OahuLoop loop) =>
        loop.CheckThread("A source was changed off its loop's thread.");

    [Fact]
    public void A_rule_broken_on_a_thread_whose_UI_culture_cannot_be_read_reaches_the_sink_before_the_culture_is_read()
    {
        using var host = new LoopHarness();
        Exception? thrown = null;

        OtherThread.Run(() => thrown = UnnamedCulture.Run(() => host.Loop.CheckThread("Off the thread.")));

        // The sink had the fault, and the caller was thrown the second one. The first to read the culture was the sink,
        // as it read the fault's trace on that thread, and that threw, so the loop ended the app itself.
        var reported = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal("Off the thread.", reported.Message);
        Assert.Equal("Off the thread.", Assert.IsType<OahuFaultException>(thrown).Message);
        Assert.Equal(
            ["An Oahu fault ended the app: AdamE.Oahu.OahuFaultException: Off the thread. The fault sink threw " +
                "System.InvalidOperationException as it handled it."],
            host.FailFasts);

        // Read under a culture that can be read, the trace names the call that broke the rule.
        Assert.Contains(
            nameof(A_rule_broken_on_a_thread_whose_UI_culture_cannot_be_read_reaches_the_sink_before_the_culture_is_read),
            reported.StackTrace);
    }

    // Each way the loop finds a fault itself, run on the thread that finds it under a UI culture whose name cannot be
    // read. The sink has the fault before anything reads that culture: the first to read it is the sink, as it reads
    // the fault's trace, and that throws, so the loop ends the app itself. The delivery limit is in DeliveryTurnTests,
    // and a string from the native side that is not well-formed UTF-8 in ExporterMemberTests.
    [Theory]
    [InlineData("a source is set off its loop's thread", "off its loop's thread", true)]
    [InlineData("value code calls into an exporter", "An exporter was used while Oahu was running code", false)]
    [InlineData("a posted turn runs off the loop's thread", "off the loop's thread", false)]
    [InlineData("the dispatcher runs a turn inside TryPost", "before IOahuDispatcher.TryPost returned", false)]
    [InlineData("posted work runs off the loop's thread", "off the loop's thread", false)]
    [InlineData("the dispatcher runs posted work inside TryPost", "before IOahuDispatcher.TryPost returned", false)]
    [InlineData("the dispatcher runs older work inside TryPost", "before IOahuDispatcher.TryPost returned", false)]
    [InlineData("the dispatcher calls into an exporter inside TryPost", "An exporter was used from inside IOahuDispatcher.TryPost", false)]
    [InlineData("a turn does not settle in its rounds", "100 rounds", false)]
    public void A_fault_the_loop_finds_reaches_the_sink_before_a_UI_culture_that_cannot_be_read_is_read(
        string finds, string message, bool callerThrown)
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        using var bound = source.Subscribe(new RecordingObserver<int>());
        Exception? thrown = null;
        void Unnamed(Action action) => thrown = UnnamedCulture.Run(action);

        switch (finds)
        {
            case "a source is set off its loop's thread":
                OtherThread.Run(() => Unnamed(() => source.Set(1)));
                break;
            case "value code calls into an exporter":
                // Value code runs inside a turn. The second fault, thrown to the code that called, leaves the entry,
                // and the turn knows it was reported.
                host.Loop.Enqueue(new LoggingEntry("value code", _log, () =>
                {
                    using var valueCode = host.Loop.EnterValueCode();
                    host.Loop.CheckExporterCall("Not raised: the caller is on the loop's thread.");
                }));
                Unnamed(host.Dispatcher.RunNext);
                break;
            case "a posted turn runs off the loop's thread":
                host.Loop.Enqueue(new LoggingEntry("a", _log));
                OtherThread.Run(() => Unnamed(host.Dispatcher.RunNext));
                break;
            case "the dispatcher runs a turn inside TryPost":
                host.Dispatcher.Mode = PostMode.RunsInline;
                Unnamed(() => host.Loop.Enqueue(new LoggingEntry("a", _log)));
                break;
            case "posted work runs off the loop's thread":
                host.Loop.Post(() => _log.Add("posted"));
                OtherThread.Run(() => Unnamed(host.Dispatcher.RunNext));
                break;
            case "the dispatcher runs posted work inside TryPost":
                host.Dispatcher.Mode = PostMode.RunsInline;
                Unnamed(() => host.Loop.Post(() => _log.Add("posted")));
                break;
            case "the dispatcher runs older work inside TryPost":
                host.Loop.Post(() => _log.Add("older"));
                host.Dispatcher.BeforePost = () =>
                {
                    host.Dispatcher.BeforePost = null;
                    host.Dispatcher.RunNext();
                };
                Unnamed(() => host.Loop.Post(() => _log.Add("newer")));
                break;
            case "the dispatcher calls into an exporter inside TryPost":
                // The second fault, thrown to the dispatcher, leaves TryPost, which the loop takes for a refusal.
                host.Dispatcher.BeforePost = () =>
                {
                    host.Dispatcher.BeforePost = null;
                    host.Loop.CheckExporterCall("Not raised: the caller is on the loop's thread.");
                };
                Unnamed(() => host.Loop.Post(() => _log.Add("posted")));
                break;
            default:
                void Next() => host.Loop.Enqueue(new LoggingEntry("next", _log, Next));
                host.Loop.Enqueue(new LoggingEntry("first", _log, Next));
                Unnamed(host.Dispatcher.RunNext);
                break;
        }

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains(message, fault.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            " The fault sink threw System.InvalidOperationException as it handled it.", Assert.Single(host.FailFasts));
        // A caller thrown a fault is thrown a second one with the same message, after the sink had the first.
        if (callerThrown)
            Assert.Equal(fault.Message, Assert.IsType<OahuFaultException>(thrown).Message);
        else
            Assert.Null(thrown);
    }

    [Fact]
    public void The_trace_of_a_fault_the_loop_raises_without_a_throw_starts_at_the_loops_report()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log));
        OtherThread.Run(host.Dispatcher.RunNext);

        // A posted turn run off the loop's thread is raised, not thrown. Its report is never inlined either, so the
        // trace starts there, and has no line end after it.
        var recorded = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults)).StackTrace!;
        Assert.StartsWith("   at AdamE.Oahu.Hosting.OahuLoop.RaiseTraced(", recorded, StringComparison.Ordinal);
        Assert.Equal(recorded.TrimEnd(), recorded);
    }

    [Fact]
    public void The_trace_of_a_rule_broken_is_made_when_it_is_read_and_a_later_throw_adds_its_own_after_it()
    {
        using var host = new LoopHarness();
        OtherThread.Catch(() => host.Loop.CheckThread("Off the thread."));
        var reported = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));

        // The frames from the loop's report to the call that broke the rule, as the runtime writes them, and nothing
        // after. The report is never inlined, so it is the first frame. The check itself may not be named: the runtime
        // can compile it into its caller.
        var recorded = reported.StackTrace!;
        Assert.StartsWith("   at AdamE.Oahu.Hosting.OahuLoop.ThrowReported(", recorded, StringComparison.Ordinal);
        Assert.Contains(
            nameof(The_trace_of_a_rule_broken_is_made_when_it_is_read_and_a_later_throw_adds_its_own_after_it),
            recorded,
            StringComparison.Ordinal);
        Assert.Equal(recorded.TrimEnd(), recorded);
        Assert.Equal(recorded, reported.StackTrace);
        Assert.Equal($"{reported.GetType()}: {reported.Message}{Environment.NewLine}{recorded}", reported.ToString());

        // Thrown again, as an app's sink may, it has the recorded frames, then the line the runtime writes between two
        // traces, then the trace of that throw.
        var again = Assert.IsType<OahuFaultException>(Record.Exception(() => ThrowAgain(reported)));
        Assert.Same(reported, again);
        var marker = Environment.NewLine + "--- End of stack trace from previous location ---" + Environment.NewLine;
        var parts = again.StackTrace!.Split(marker);
        Assert.Equal(2, parts.Length);
        Assert.Equal(recorded, parts[0]);
        Assert.StartsWith("   at " + typeof(LoopFaultTests).FullName + "." + nameof(ThrowAgain), parts[1], StringComparison.Ordinal);
    }

    // Taking the frames failed, as for want of memory, so none are recorded; or a trace was taken that holds none.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_fault_recorded_with_no_frames_has_no_trace_but_that_of_a_later_throw(bool emptyTrace)
    {
        var none = emptyTrace ? new System.Diagnostics.StackTrace(skipFrames: 100_000, fNeedFileInfo: false) : null;
        Assert.Equal(0, none?.FrameCount ?? 0);
        var fault = new OahuFaultException("A rule broken.", none);

        // No trace, as for an exception never thrown, and so none in its text either.
        Assert.Null(fault.StackTrace);
        Assert.Equal($"{fault.GetType()}: {fault.Message}", fault.ToString());

        // Thrown, it has the trace of that throw alone, with no line between traces before it.
        var again = Assert.IsType<OahuFaultException>(Record.Exception(() => ThrowAgain(fault)));
        Assert.StartsWith(
            "   at " + typeof(LoopFaultTests).FullName + "." + nameof(ThrowAgain),
            again.StackTrace,
            StringComparison.Ordinal);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowAgain(Exception fault) => throw fault;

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
    public void The_end_of_the_app_gives_the_message_of_an_exception_of_Oahus_own_and_only_the_type_of_any_other()
    {
        const string Start = "An Oahu fault ended the app: ";
        const string SinkThrew = " The fault sink threw System.InvalidOperationException as it handled it.";

        // What the reader throws for bytes that are not a value is Oahu's own type, sealed, with a message Oahu wrote.
        var format = Assert.Throws<OahuFormatException>(() =>
        {
            var reader = new OahuReader([]);
            reader.ReadInt();
        });
        using (var host = new LoopHarness())
        {
            host.Sink.Throws = true;
            host.Loop.RaiseFault(format);

            Assert.Equal([Start + "AdamE.Oahu.Wire.OahuFormatException: " + format.Message + SinkThrew], host.FailFasts);
            Assert.Equal(
                Start + "AdamE.Oahu.Wire.OahuFormatException: " + format.Message,
                host.Loop.GetFirstFault()!.Message);
        }

        // Its base type can be the app's, so it is named by its type alone, as any other fault is.
        using (var host = new LoopHarness())
        {
            host.Sink.Throws = true;
            host.Loop.RaiseFault(new FormatException("The app's own."));

            Assert.Equal([Start + "System.FormatException." + SinkThrew], host.FailFasts);
            Assert.Equal(Start + "System.FormatException.", host.Loop.GetFirstFault()!.Message);
        }
    }

    // The runtime ends the process without waiting for a background thread, so the thread that raises a fault is a
    // foreground thread for as long as the sink has it. Only a test's sink returns, or throws to a fail-fast that
    // returns.
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void The_thread_that_raises_a_fault_is_a_foreground_thread_while_the_sink_has_it_and_what_it_was_afterwards(
        bool background, bool sinkThrows)
    {
        using var host = new LoopHarness();
        bool? whileHandling = null;
        bool? afterwards = null;
        host.Sink.Handling = () => whileHandling = Thread.CurrentThread.IsBackground;
        host.Sink.Throws = sinkThrows;

        var thread = new Thread(() =>
        {
            host.Loop.RaiseFault(new FormatException("Broken."));
            afterwards = Thread.CurrentThread.IsBackground;
        })
        {
            IsBackground = background,
        };
        thread.Start();
        thread.Join();

        Assert.False(whileHandling);
        Assert.Equal(background, afterwards);
        Assert.Equal(sinkThrows ? 1 : 0, host.FailFasts.Count);
    }

    // Nothing leaves the report by an exception outside the tests, short of running out of memory: the fail-fast does
    // not return. Here it throws.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_report_that_an_exception_leaves_leaves_the_thread_what_it_was(bool background)
    {
        using var host = new LoopHarness();
        host.Sink.Throws = true;
        host.Loop.FailFast = _ => throw new TimeoutException("Nothing expects this.");
        Exception? left = null;
        bool? afterwards = null;

        var thread = new Thread(() =>
        {
            left = Record.Exception(() => host.Loop.RaiseFault(new FormatException("Broken.")));
            afterwards = Thread.CurrentThread.IsBackground;
        })
        {
            IsBackground = background,
        };
        thread.Start();
        thread.Join();

        Assert.IsType<TimeoutException>(left);
        Assert.Equal(background, afterwards);
    }

    [Fact]
    public void A_fault_the_sink_raises_on_a_background_thread_leaves_it_a_foreground_thread_for_the_rest_of_the_first()
    {
        using var host = new LoopHarness();
        var whileHandling = new List<bool>();
        bool? afterwards = null;
        host.Sink.Handling = () =>
        {
            if (host.Sink.Faults.Count == 1)
                host.Loop.RaiseFault(new FormatException("Raised as the first was handled."));
            whileHandling.Add(Thread.CurrentThread.IsBackground);
        };

        var thread = new Thread(() =>
        {
            host.Loop.RaiseFault(new FormatException("Broken."));
            afterwards = Thread.CurrentThread.IsBackground;
        })
        {
            IsBackground = true,
        };
        thread.Start();
        thread.Join();

        // In the sink for the second, then in the sink for the first once the second's has returned.
        Assert.Equal([false, false], whileHandling);
        Assert.True(afterwards);
    }

    [Fact]
    public void A_sink_that_throws_has_the_loop_fail_fast_naming_the_fault_and_what_the_sink_threw_and_reading_neither()
    {
        using var host = new LoopHarness();
        var fault = new HookTextException(() => throw new InvalidOperationException("The fault's text was read."));
        host.Sink.Throws = true;

        var escaped = Record.Exception(() => host.Loop.RaiseFault(fault));

        // What the sink threw does not go on through whatever raised the fault.
        Assert.Null(escaped);
        Assert.Same(fault, host.Sink.TakeEnd());
        Assert.Equal(
            [
                "An Oahu fault ended the app: " + typeof(HookTextException).FullName + ". The fault sink threw " +
                "System.InvalidOperationException as it handled it.",
            ],
            host.FailFasts);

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
        var failFasts = new List<string>();
        host.Loop.FailFast = message =>
        {
            failFasts.Add(message);

            // The first fail-fast, for the sink that threw, goes wrong.
            if (failFasts.Count == 1)
                throw (Exception)Activator.CreateInstance(failure)!;
        };
        host.Sink.Throws = true;

        var escaped = Record.Exception(() => host.Loop.RaiseFault(fault));

        Assert.Null(escaped);
        Assert.Equal(
            "An Oahu fault ended the app: " + typeof(HookTextException).FullName + ". The loop could not hand it to " +
            "the fault sink: " + failure.FullName + ".",
            failFasts[^1]);
        Assert.Equal(2, failFasts.Count);
    }

    [Fact]
    public void By_default_the_loop_fails_fast_when_it_ends_the_process_itself()
    {
        var loop = new OahuLoop(new FakeDispatcher(), new RecordingFaultSink(), new RecordingFailureSink());
        try
        {
            Assert.Equal(Environment.FailFast, loop.FailFast);
        }
        finally
        {
            loop.Dispose();
        }

        Assert.Throws<ArgumentNullException>("cause", () => OahuLoop.EndProcess(null!));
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
        Assert.Empty(host.FailFasts);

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

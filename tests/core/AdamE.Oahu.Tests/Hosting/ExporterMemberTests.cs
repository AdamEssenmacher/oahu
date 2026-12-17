using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Sources;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

/// <summary>The members a screen calls: running a method, its failures, and the screen's cancellation token.</summary>
public sealed class ExporterMemberTests
{
    private const int Count = 0;
    private const int Lines = 1;

    private const int Increment = 0;
    private const int Add = 1;
    private const int Save = 2;
    private const int Search = 3;
    private const int Refresh = 4;
    private const int Find = 5;
    private const int CallsNothing = 6;
    private const int CallsTwice = 7;
    private const int AddAfterACall = 8;
    private const int NegativeAdd = -9;
    private const int NegativeUnknown = -8;
    private const int NullMember = 10;
    private const int Rename = 11;

    private static readonly byte[] NoValue = [];

    // An async local of the app, as a host or a logging scope has them.
    private static readonly AsyncLocal<object?> Ambient = new();

    [Fact]
    public void A_method_runs_inside_the_call_and_what_it_changed_reaches_the_screen_before_the_call_returns()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);

        screen.Exporter.Run(Increment, NoValue);

        Assert.Equal([1, 2], screen.Sink.Ints(Count));

        // The turn the change posted finds nothing left to deliver.
        host.Dispatcher.RunPosted();
        Assert.Equal([1, 2], screen.Sink.Ints(Count));
        AssertNothingWentWrong(host);
    }

    [Fact]
    public void A_row_a_method_updates_reaches_the_screen_before_the_call_returns()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.ViewModel.Lines.Apply([new ListOp<Line>.Insert(0, new Line("a", "first")), new ListOp<Line>.Insert(1, new Line("b", "second"))]);
        screen.Exporter.Subscribe(Lines);

        screen.Exporter.Run(Rename, StringBytes("renamed"));

        var batches = screen.Sink.Batches(Lines);
        Assert.Equal(2, batches.Count);
        Assert.Equal([new ListOp<Line>.Replace(1, new Line("b", "renamed"))], batches[1]);

        // The turn the change posted finds nothing left to deliver.
        host.Dispatcher.RunPosted();
        Assert.Equal(2, screen.Sink.Batches(Lines).Count);
        AssertNothingWentWrong(host);
    }

    [Fact]
    public void A_method_that_takes_a_value_is_called_with_the_value_read_from_the_argument()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);

        screen.Exporter.Run(Add, IntBytes(40));

        Assert.Equal([1, 41], screen.Sink.Ints(Count));
        AssertNothingWentWrong(host);
    }

    [Fact]
    public void A_method_runs_before_the_screen_connects()
    {
        using var host = new LoopHarness();
        var screen = new Screen(connect: false);

        screen.Exporter.Run(Add, IntBytes(2));

        Assert.Equal(3, screen.ViewModel.Count.Current);
        AssertNothingWentWrong(host);
    }

    public static TheoryData<string, int, byte[]> BadArguments => new()
    {
        { "bytes for a method that takes no value", Increment, [0] },
        { "bytes left over after the value", Add, [2, 0] },
        { "a value cut short", Search, [5, (byte)'a'] },
        { "no value for a method that takes one", Add, [] },
    };

    [Fact]
    public void An_argument_that_is_not_well_formed_UTF_8_is_a_fault_the_sink_has_before_the_UI_culture_is_read()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        // The string's length, then a byte that starts no UTF-8 sequence. The reader stops on it without asking the
        // runtime for an exception, whose message the runtime would take from its resources by the UI culture.
        var thrown = UnnamedCulture.Run(() => screen.Exporter.Run(Search, [1, 0xff]));

        Assert.Null(thrown);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(
            "The string at byte offset 0 is not well-formed UTF-8: the sequence at byte offset 1 is ill-formed.",
            Assert.IsType<OahuFormatException>(fault.InnerException).Message);
        Assert.Empty(screen.ViewModel.Calls);

        // The sink was the first to read the culture, as it read the fault's trace, and that threw.
        Assert.EndsWith(
            " The fault sink threw System.InvalidOperationException as it handled it.", Assert.Single(host.FailFasts));
    }

    [Theory]
    [MemberData(nameof(BadArguments))]
    public void An_argument_that_is_not_the_methods_value_is_a_fault_and_calls_nothing(string what, int member, byte[] argument)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);

        screen.Exporter.Run(member, argument);

        // The fault says which member, and repeats what the reader found wrong, which is its inner exception.
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        var format = Assert.IsType<OahuFormatException>(fault.InnerException);
        Assert.Equal($"Member {member} of MembersViewModel's argument is not its value in the wire format: {format.Message}", fault.Message);
        Assert.Empty(screen.ViewModel.Calls);
        Assert.Equal(1, screen.ViewModel.Count.Current);
        Assert.Empty(host.Failures.Failures);
        Assert.NotNull(what);
    }

    [Fact]
    public void An_argument_that_does_not_read_names_its_own_member_also_after_the_exporter_ran_another_first()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        // CallMember runs member Increment, then calls its own method, whose reader finds no bytes for its value.
        screen.Exporter.Run(AddAfterACall, NoValue);

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith($"Member {AddAfterACall} of MembersViewModel's argument is not its value in the wire format: ", fault.Message);
        Assert.Equal([nameof(ViewModel.Increment)], screen.ViewModel.Calls);
    }

    [Fact]
    public void A_number_that_names_no_member_is_a_fault()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        screen.Exporter.Run(99, NoValue);

        // The contract's exporter calls nothing for a number it does not know, and the exporter raises the fault.
        Assert.Equal(
            "CallMember called no method for member 99 of MembersViewModel: the contract has no member with that number, or the exporter " +
            "called nothing for it.",
            Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults)).Message);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(screen.ViewModel.Calls);
    }

    [Fact]
    public void A_call_after_the_exporter_is_disposed_is_a_fault_and_calls_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Dispose();

        screen.Exporter.Run(Increment, NoValue);

        Assert.Equal(
            $"Member {Increment} of MembersViewModel was run after the exporter was disposed.",
            Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults)).Message);
        Assert.Empty(screen.ViewModel.Calls);
    }

    [Fact]
    public void A_call_on_another_thread_is_a_fault_and_calls_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        OtherThread.Run(() => screen.Exporter.Run(Increment, NoValue));

        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Empty(screen.ViewModel.Calls);
    }

    [Theory]
    [InlineData(CallsNothing, "CallMember called no method for member 6 of MembersViewModel: the contract has no member with that number, or the exporter called nothing for it.")]
    [InlineData(CallsTwice, "CallMember called a second method for one member. It calls Call, CallTask or CallEdit once for each member.")]
    public void An_exporter_that_calls_no_method_or_two_for_a_member_is_a_fault(int member, string message)
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        screen.Exporter.Run(member, NoValue);

        Assert.Equal(message, Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults)).Message);
    }

    [Fact]
    public void A_second_method_is_a_fault_also_after_the_first_let_the_screen_call_again()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var again = true;
        screen.ViewModel.AfterIncrement = () =>
        {
            if (!again)
                return;

            // The call inside has a method of its own, and leaves the outer call as it found it.
            again = false;
            screen.Exporter.Run(Add, IntBytes(10));
        };

        screen.Exporter.Run(CallsTwice, NoValue);

        Assert.Equal(
            "CallMember called a second method for one member. It calls Call, CallTask or CallEdit once for each member.",
            Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults)).Message);
        Assert.Equal([nameof(ViewModel.Increment), nameof(ViewModel.Add)], screen.ViewModel.Calls);

        // No call is in progress now, so a method called from outside is refused to its caller, not raised.
        Assert.Throws<InvalidOperationException>(screen.Exporter.CallOutside);
        Assert.Single(host.Sink.Faults);
    }

    [Theory]
    [InlineData("Call, no value", "method")]
    [InlineData("Call, a value", "method")]
    [InlineData("Call, a value", "argument reader")]
    [InlineData("CallTask, no value", "method")]
    [InlineData("CallTask, a value", "method")]
    [InlineData("CallTask, a value", "argument reader")]
    [InlineData("CallTask, no value and the token", "method")]
    [InlineData("CallTask, a value and the token", "method")]
    [InlineData("CallTask, a value and the token", "argument reader")]
    public void A_null_method_or_reader_given_to_Call_or_CallTask_is_a_fault_that_names_the_member(
        string helper,
        string missing)
    {
        using var host = new LoopHarness();
        var exporter = new NullsExporter(helper, missing);

        // Bytes that are no value: had the argument been read, the fault would say so instead.
        exporter.Run(NullMember, [0xFF]);

        // Oahu's own type, so the default end of the app prints the message, and the message says the rule and the
        // member, not only the type of an ArgumentNullException.
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        var given = helper.StartsWith("CallTask", StringComparison.Ordinal) ? "CallTask" : "Call";
        Assert.Equal($"Member {NullMember} of NullsViewModel has no {missing}: the exporter gave {given} a null one.", fault.Message);
        Assert.Empty(exporter.Ran);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void A_null_method_given_to_Call_outside_CallMember_throws_that_it_is_outside()
    {
        using var host = new LoopHarness();
        var exporter = new NullsExporter("Call, no value", "method");

        // Where it is called is checked first, as for Forward: outside CallMember no call is in progress to raise a
        // fault, so the caller is told where it may call from.
        var thrown = Assert.Throws<InvalidOperationException>(exporter.CallOutside);

        Assert.Equal("Call, CallTask and CallEdit are called from CallMember only.", thrown.Message);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Call_outside_CallMember_throws()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        var thrown = Assert.Throws<InvalidOperationException>(screen.Exporter.CallOutside);

        // Not a fault, and not Oahu's type for one: no call from the native side is in progress, so it goes to the code
        // that called.
        Assert.IsNotType<OahuFaultException>(thrown);
        Assert.Equal("Call, CallTask and CallEdit are called from CallMember only.", thrown.Message);
        Assert.Empty(screen.ViewModel.Calls);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_method_that_throws_is_a_failure_reported_inside_the_call_and_what_it_changed_still_reaches_the_screen()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);
        var broken = new InvalidOperationException("The method broke.");
        var sentBeforeTheReport = 0;
        screen.ViewModel.AfterIncrement = () => throw broken;
        host.Failures.Reporting = _ => sentBeforeTheReport = screen.Sink.Messages.Count;

        screen.Exporter.Run(Increment, NoValue);

        // Reported on this thread, inside the call, before the drain. Not thrown, and not a fault.
        Assert.Same(broken, Assert.Single(host.Failures.Failures));
        Assert.Equal(Environment.CurrentManagedThreadId, host.Failures.ThreadOf(broken));
        Assert.Equal(1, sentBeforeTheReport);
        Assert.Equal([1, 2], screen.Sink.Ints(Count));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_task_that_has_failed_when_the_method_returns_is_reported_inside_the_call()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var broken = new InvalidOperationException("Broken at once.");
        screen.ViewModel.SaveTask = () => Task.FromException(broken);

        screen.Exporter.Run(Save, NoValue);

        Assert.Same(broken, Assert.Single(host.Failures.Failures));
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_task_that_fails_later_on_another_thread_is_reported_on_the_loops_thread_in_a_later_pass()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var pending = new TaskCompletionSource();
        screen.ViewModel.SaveTask = () => pending.Task;
        screen.Exporter.Run(Save, NoValue);
        var broken = new InvalidOperationException("Broken later.");

        CompleteAndWaitForPost(host, () => OtherThread.Run(() => pending.SetException(broken)));

        Assert.Empty(host.Failures.Failures);
        host.Dispatcher.RunPosted();
        Assert.Same(broken, Assert.Single(host.Failures.Failures));
        Assert.Equal(Environment.CurrentManagedThreadId, host.Failures.ThreadOf(broken));
        Assert.Empty(host.Sink.Faults);
    }

    // The loop's thread has a synchronization context of its platform's. A task that ends on it, as one whose method
    // awaited the loop's own work does, has its report posted from it before the code that ended it goes on, and not
    // later from the thread pool: the next pass runs it.
    [Fact]
    public void A_task_that_fails_later_on_the_loops_thread_has_its_report_posted_before_the_code_that_ended_it_goes_on()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var pending = new TaskCompletionSource();
        screen.ViewModel.SaveTask = () => pending.Task;
        screen.Exporter.Run(Save, NoValue);
        var posting = new PostingThreads(host.Dispatcher);
        var broken = new InvalidOperationException("Broken later.");

        UIThreadContext.Run(() => pending.SetException(broken));

        Assert.Equal([Environment.CurrentManagedThreadId], posting.Threads);
        host.Dispatcher.RunPosted();
        Assert.Same(broken, Assert.Single(host.Failures.Failures));
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    // A task that runs its continuations asynchronously has its end observed on a pool thread, which posts the report.
    [Fact]
    public void A_task_that_runs_its_continuations_asynchronously_and_fails_later_is_reported_from_the_pool()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        screen.ViewModel.SaveTask = () => pending.Task;
        screen.Exporter.Run(Save, NoValue);
        var posting = new PostingThreads(host.Dispatcher);
        var broken = new InvalidOperationException("Broken later.");

        CompleteAndWaitForPost(host, () => UIThreadContext.Run(() => pending.SetException(broken)));

        Assert.DoesNotContain(Environment.CurrentManagedThreadId, posting.Threads);
        host.Dispatcher.RunPosted();
        Assert.Same(broken, Assert.Single(host.Failures.Failures));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_task_that_ends_well_reports_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var pending = new TaskCompletionSource();
        screen.ViewModel.SaveTask = () => pending.Task;
        screen.Exporter.Run(Save, NoValue);

        CompleteAndWaitForPost(host, pending.SetResult);
        host.Dispatcher.RunPosted();

        AssertNothingWentWrong(host);
    }

    [Fact]
    public void A_task_that_fails_with_several_exceptions_is_reported_as_awaiting_it_throws_the_first()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var first = new InvalidOperationException("First.");
        var second = new InvalidOperationException("Second.");
        var pending = new TaskCompletionSource();
        screen.ViewModel.SaveTask = () => pending.Task;
        screen.Exporter.Run(Save, NoValue);

        CompleteAndWaitForPost(host, () => pending.SetException([first, second]));
        host.Dispatcher.RunPosted();

        Assert.Same(first, Assert.Single(host.Failures.Failures));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cancellation_from_a_method_that_takes_no_token_is_a_failure_before_and_after_the_close(bool closed)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var pending = new TaskCompletionSource();
        screen.ViewModel.SaveTask = () => pending.Task;
        screen.Exporter.Run(Save, NoValue);
        if (closed)
            screen.Exporter.Dispose();

        CompleteAndWaitForPost(host, () => pending.SetCanceled(TestContext.Current.CancellationToken));
        host.Dispatcher.RunPosted();

        Assert.IsAssignableFrom<OperationCanceledException>(Assert.Single(host.Failures.Failures));
    }

    [Fact]
    public void A_method_that_takes_a_token_is_given_the_screens_which_the_dispose_cancels_after_ending_the_streams()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);
        var tokens = new List<CancellationToken>();
        screen.ViewModel.RefreshTask = token =>
        {
            tokens.Add(token);
            return new TaskCompletionSource().Task;
        };
        screen.Exporter.Run(Refresh, NoValue);
        screen.Exporter.Run(Find, StringBytes("a"));
        var subscribedWhenCancelled = -1;
        tokens[0].Register(() =>
        {
            subscribedWhenCancelled = screen.Exporter.SubscribedCount;

            // What a method does as it stops does not reach the screen that closed.
            screen.ViewModel.Count.Set(9);
        });

        Assert.Equal(2, tokens.Count);
        Assert.Equal(tokens[0], tokens[1]);
        Assert.False(tokens[0].IsCancellationRequested);
        screen.Exporter.Dispose();

        Assert.True(tokens[0].IsCancellationRequested);
        Assert.Equal(0, subscribedWhenCancelled);
        host.Dispatcher.RunPosted();
        Assert.Equal([1], screen.Sink.Ints(Count));
        AssertNothingWentWrong(host);
    }

    public static TheoryData<string> CancellationsAfterTheClose =>
    [
        "thrown at once without a token",
        "a task that ends cancelled",
        "a task that ends cancelled by another token",
        "a task that failed with cancellations only",
        "thrown as the method closes its own screen",
    ];

    [Theory]
    [MemberData(nameof(CancellationsAfterTheClose))]
    public void A_cancellation_from_a_method_that_takes_the_token_is_not_reported_once_the_screen_has_closed(string how)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var pending = new TaskCompletionSource();
        using var other = new CancellationTokenSource();
        other.Cancel();
        screen.ViewModel.RefreshTask = token =>
        {
            switch (how)
            {
                case "thrown at once without a token":
                    screen.Exporter.Dispose();
                    throw new OperationCanceledException();
                case "thrown as the method closes its own screen":
                    screen.Exporter.Dispose();
                    token.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                default:
                    return pending.Task;
            }
        };

        screen.Exporter.Run(Refresh, NoValue);
        screen.Exporter.Dispose();
        switch (how)
        {
            case "a task that ends cancelled":
                CompleteAndWaitForPost(host, () => pending.SetCanceled(TestContext.Current.CancellationToken));
                break;
            case "a task that ends cancelled by another token":
                CompleteAndWaitForPost(host, () => pending.SetCanceled(other.Token));
                break;
            case "a task that failed with cancellations only":
                CompleteAndWaitForPost(host,
                    () => pending.SetException([new OperationCanceledException(), new TaskCanceledException()]));
                break;
        }

        host.Dispatcher.RunPosted();

        AssertNothingWentWrong(host);
    }

    [Fact]
    public void A_cancellation_from_a_method_that_takes_the_token_before_the_close_is_a_failure()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var pending = new TaskCompletionSource();
        screen.ViewModel.RefreshTask = _ => pending.Task;
        screen.Exporter.Run(Refresh, NoValue);

        // Its own timeout, say, observed before the screen closed.
        CompleteAndWaitForPost(host, () => pending.SetCanceled(TestContext.Current.CancellationToken));
        host.Dispatcher.RunPosted();
        screen.Exporter.Dispose();

        Assert.IsAssignableFrom<OperationCanceledException>(Assert.Single(host.Failures.Failures));
    }

    [Fact]
    public void A_cancellation_is_judged_when_it_is_observed_so_one_observed_after_the_close_is_not_reported()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var pending = new TaskCompletionSource();
        screen.ViewModel.RefreshTask = _ => pending.Task;
        screen.Exporter.Run(Refresh, NoValue);

        // Cancelled by something of its own, then the screen closes before the loop's thread observes it.
        CompleteAndWaitForPost(host, () =>
        {
            pending.SetCanceled(TestContext.Current.CancellationToken);
            screen.Exporter.Dispose();
        });
        host.Dispatcher.RunPosted();

        AssertNothingWentWrong(host);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Any_other_failure_from_a_method_that_takes_the_token_is_reported_after_the_close_too(bool withCancellations)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var pending = new TaskCompletionSource();
        screen.ViewModel.RefreshTask = _ => pending.Task;
        screen.Exporter.Run(Refresh, NoValue);
        screen.Exporter.Dispose();
        var broken = new InvalidOperationException("Broken after the close.");

        // A real failure is not hidden behind the cancellations that came before it.
        CompleteAndWaitForPost(host,
            () => pending.SetException(withCancellations ? [new OperationCanceledException(), broken] : [broken]));
        host.Dispatcher.RunPosted();

        Assert.Same(broken, Assert.Single(host.Failures.Failures));
    }

    [Fact]
    public void A_method_still_running_after_the_close_reports_its_failure_through_the_loop()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var pending = new TaskCompletionSource();
        screen.ViewModel.SaveTask = () => pending.Task;
        screen.Exporter.Run(Save, NoValue);
        screen.Exporter.Dispose();
        var broken = new InvalidOperationException("Broken after the close.");

        CompleteAndWaitForPost(host, () => pending.SetException(broken));
        host.Dispatcher.RunPosted();

        Assert.Same(broken, Assert.Single(host.Failures.Failures));
    }

    // A method still running after its screen closed holds the loop and the screen's token source, and nothing of the
    // screen: not the exporter, its sink or its view model.
    [Theory]
    [InlineData(Save)]
    [InlineData(Refresh)]
    public void A_method_still_running_keeps_nothing_of_its_closed_screen_alive_and_its_failure_is_still_reported(int member)
    {
        using var host = new LoopHarness();
        var pending = new TaskCompletionSource();
        var closed = RunAndClose(member, pending.Task);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(closed.IsAlive, "The closed screen's exporter is still reachable.");
        var broken = new InvalidOperationException("Broken after the close.");
        CompleteAndWaitForPost(host, () => pending.SetException(broken));
        host.Dispatcher.RunPosted();
        Assert.Same(broken, Assert.Single(host.Failures.Failures));
    }

    // Nor does it hold the execution context of the call that started it: what an async local of the app held then,
    // here the screen's exporter, is as free as the screen.
    [Theory]
    [InlineData(Save)]
    [InlineData(Refresh)]
    public void A_method_still_running_does_not_keep_what_an_async_local_held_when_it_was_called(int member)
    {
        using var host = new LoopHarness();
        var pending = new TaskCompletionSource();
        var closed = RunAndClose(member, pending.Task, ambient: true);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(closed.IsAlive, "What the async local held when the method was called is still reachable.");
        var broken = new InvalidOperationException("Broken after the close.");
        CompleteAndWaitForPost(host, () => pending.SetException(broken));
        host.Dispatcher.RunPosted();
        Assert.Same(broken, Assert.Single(host.Failures.Failures));
    }

    [Fact]
    public void A_methods_outcome_reaches_the_loop_without_the_synchronization_context_of_the_call()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var pending = new TaskCompletionSource();
        screen.ViewModel.SaveTask = () => pending.Task;
        var context = new CountingContext();
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            screen.Exporter.Run(Save, NoValue);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }

        var broken = new InvalidOperationException("Broken later.");
        CompleteAndWaitForPost(host, () => pending.SetException(broken));

        // The loop's dispatcher is the one way to its thread: a context of the app's is not kept or used for it.
        Assert.Equal(0, context.Posts);
        host.Dispatcher.RunPosted();
        Assert.Same(broken, Assert.Single(host.Failures.Failures));
    }

    [Theory]
    [InlineData("disposed")]
    [InlineData("stopped")]
    [InlineData("stopped from another thread")]
    [InlineData("faulted")]
    public void A_task_that_fails_after_the_loop_has_ended_is_not_reported(string how)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var pending = new TaskCompletionSource();
        screen.ViewModel.SaveTask = () => pending.Task;
        screen.Exporter.Run(Save, NoValue);
        switch (how)
        {
            case "disposed":
                host.Dispose();
                break;
            case "stopped":
                host.Dispatcher.Mode = PostMode.Refuses;
                break;
            case "faulted":
                host.Loop.RaiseFault(new InvalidOperationException("A fault."));
                break;
            default:
                host.StopOnAWorker();
                break;
        }

        // A fresh thread has no xUnit context, so the task's continuation runs inline before the thread joins.
        OtherThread.Run(() => pending.SetException(new InvalidOperationException("Broken after the loop.")));
        Assert.False(host.Loop.TakesWork);
        host.Dispatcher.Mode = PostMode.Queues;
        host.Dispatcher.RunPosted();

        Assert.Empty(host.Failures.Failures);
        Assert.Equal(how == "faulted" ? 1 : 0, host.Sink.Faults.Count);
    }

    [Fact]
    public void A_task_that_failed_before_its_method_returned_is_reported_in_the_call_though_the_method_ended_the_loop()
    {
        var host = new LoopHarness();
        var screen = new Screen();
        var broken = new InvalidOperationException("Broken as the loop ended.");
        screen.ViewModel.SaveTask = () =>
        {
            host.Dispose();
            return Task.FromException(broken);
        };

        screen.Exporter.Run(Save, NoValue);

        // Observed inside the call, which does not go through the loop, so the loop's end does not drop it.
        Assert.Same(broken, Assert.Single(host.Failures.Failures));
        host.Dispose();
    }

    [Fact]
    public void A_task_whose_failure_waits_for_a_later_pass_when_the_loop_ends_is_not_reported()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var pending = new TaskCompletionSource();
        screen.ViewModel.SaveTask = () => pending.Task;
        screen.Exporter.Run(Save, NoValue);
        CompleteAndWaitForPost(host, () => pending.SetException(new InvalidOperationException("Broken while the loop still ran.")));
        Assert.Equal(1, host.Dispatcher.PostedCount);

        host.Dispose();
        host.Dispatcher.RunPosted();

        // The task ended while the loop ran, but its outcome waited for a pass of the loop, which an ended loop drops.
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void A_method_called_after_its_loop_faulted_runs_and_its_failure_is_reported()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var broken = new InvalidOperationException("The method broke.");
        screen.ViewModel.AfterIncrement = () => throw broken;
        host.Loop.RaiseFault(new InvalidOperationException("A fault."));

        // In an app the fault has ended the process. Where it has not, as in a test, the call is observed as before.
        screen.Exporter.Run(Increment, NoValue);

        Assert.Equal(2, screen.ViewModel.Count.Current);
        Assert.Same(broken, Assert.Single(host.Failures.Failures));
    }

    [Fact]
    public void A_member_the_screen_calls_from_inside_a_method_runs_and_the_outer_call_goes_on()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);
        var nested = false;
        screen.ViewModel.AfterIncrement = () =>
        {
            if (nested)
                return;

            nested = true;
            screen.Exporter.Run(Add, IntBytes(10));
        };

        screen.Exporter.Run(Increment, NoValue);

        Assert.Equal(["Increment", "Add"], screen.ViewModel.Calls);
        Assert.Equal([1, 12], screen.Sink.Ints(Count));

        // The outer call's state is as it was: the next call runs too.
        screen.Exporter.Run(Add, IntBytes(1));
        Assert.Equal([1, 12, 13], screen.Sink.Ints(Count));
        AssertNothingWentWrong(host);
    }

    // A member's number comes from the native side as a stream's does, so it can be negative too.
    [Theory]
    [InlineData("after dispose")]
    [InlineData("unknown")]
    [InlineData("an argument that does not read")]
    [InlineData("a null method")]
    [InlineData("a null reader")]
    public void A_fault_that_names_a_negative_member_is_written_without_reading_the_apps_culture(string rule)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        if (rule == "after dispose")
            screen.Exporter.Dispose();
        var nulls = new NullsExporter("Call, a value", rule == "a null method" ? "method" : "argument reader");

        var escaped = UnreadableCulture.Run(() =>
        {
            if (rule == "unknown")
                screen.Exporter.Run(NegativeUnknown, NoValue);
            else if (rule is "a null method" or "a null reader")
                nulls.Run(NegativeAdd, NoValue);
            else
                screen.Exporter.Run(NegativeAdd, NoValue);
        });

        Assert.Null(escaped);
        var message = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults)).Message;
        switch (rule)
        {
            case "after dispose":
                Assert.Equal("Member -9 of MembersViewModel was run after the exporter was disposed.", message);
                break;
            case "unknown":
                Assert.Equal(
                    "CallMember called no method for member -8 of MembersViewModel: the contract has no member with that number, or the " +
                    "exporter called nothing for it.",
                    message);
                break;
            case "a null method":
                Assert.Equal("Member -9 of NullsViewModel has no method: the exporter gave Call a null one.", message);
                break;
            case "a null reader":
                Assert.Equal("Member -9 of NullsViewModel has no argument reader: the exporter gave Call a null one.", message);
                break;
            default:
                Assert.StartsWith("Member -9 of MembersViewModel's argument is not its value in the wire format: The input ends ", message);
                break;
        }

        Assert.Empty(screen.ViewModel.Calls);
    }

    [Fact]
    public void A_method_that_returns_a_null_task_is_a_fault()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.ViewModel.SaveTask = () => null!;

        screen.Exporter.Run(Save, NoValue);

        Assert.Equal(
            "A Task method returned null instead of a Task.",
            Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults)).Message);
        Assert.Empty(host.Failures.Failures);
        Assert.Single(screen.ViewModel.Calls);
    }

    [Fact]
    public void A_failure_sink_that_throws_is_a_fault()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var broken = new InvalidOperationException("The method broke.");
        screen.ViewModel.AfterIncrement = () => throw broken;
        host.Failures.Throws = true;

        var escaped = Record.Exception(() => screen.Exporter.Run(Increment, NoValue));

        Assert.Null(escaped);
        Assert.Same(broken, Assert.Single(host.Failures.Failures));
        Assert.Equal("The failure log is gone.", Assert.Single(host.Sink.Faults).Message);
    }

    [Fact]
    public void A_fault_this_loop_reported_that_the_method_lets_go_is_not_a_failure_too()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);

        // The method has a worker change the screen's source, which is a fault of this loop, and lets what the worker
        // was thrown go, as awaiting Task.Run would.
        screen.ViewModel.AfterIncrement = () => OtherThread.Run(() => screen.ViewModel.Count.Set(7));
        screen.Exporter.Run(Increment, NoValue);

        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Empty(host.Failures.Failures);
    }

    // A task's exceptions, in order: a fault this loop reported and threw to the method, which it let go; a
    // cancellation; and a real failure.
    [Theory]
    [InlineData("before the close", "fault, failure", "failure")]
    [InlineData("before the close", "fault, cancellation, failure", "cancellation")]
    [InlineData("before the close", "fault, fault", "nothing")]
    [InlineData("after the close", "fault, cancellation, failure", "failure")]
    [InlineData("after the close", "cancellation, fault, failure", "failure")]
    [InlineData("after the close", "fault, cancellation, fault", "nothing")]
    public void A_task_reports_its_first_exception_that_is_not_a_fault_this_loop_reported(
        string when,
        string exceptions,
        string reported)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);
        var failure = new IOException("The disk is full.");
        var cancellation = new OperationCanceledException("Cancelled.");
        screen.ViewModel.RefreshTask = _ =>
        {
            // A worker the method had change the screen's source: the fault is reported, and thrown to the worker.
            var tasks = exceptions.Split(", ").Select(exception => exception switch
            {
                "fault" => Task.FromException(
                    Assert.IsType<OahuFaultException>(
                        Record.Exception(() => OtherThread.Run(() => screen.ViewModel.Count.Set(7))))),
                "cancellation" => Task.FromException(cancellation),
                _ => Task.FromException(failure),
            }).ToArray();
            if (when == "after the close")
                screen.Exporter.Dispose();

            // Ended when the method returns, so it is observed inside the call.
            return Task.WhenAll(tasks);
        };

        screen.Exporter.Run(Refresh, NoValue);

        // A fault the method let go is passed over, and so is a cancellation after the close: what is after them is
        // still reported. Before the close a cancellation is a failure, so it is the first one left.
        Assert.NotEmpty(host.Sink.Faults);
        Assert.All(host.Sink.Faults, fault => Assert.IsType<OahuFaultException>(fault));
        switch (reported)
        {
            case "failure":
                Assert.Same(failure, Assert.Single(host.Failures.Failures));
                break;
            case "cancellation":
                Assert.Same(cancellation, Assert.Single(host.Failures.Failures));
                break;
            default:
                Assert.Empty(host.Failures.Failures);
                break;
        }
    }

    [Theory]
    [InlineData("before the close")]
    [InlineData("after the close")]
    public void A_task_failure_is_reported_under_a_UI_culture_whose_name_cannot_be_read(string when)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var failure = new IOException("The disk is full.");
        screen.ViewModel.RefreshTask = _ =>
        {
            if (when == "after the close")
                screen.Exporter.Dispose();

            // Ended when the method returns, so it is observed inside the call, under that culture.
            return Task.FromException(failure);
        };

        // Task.Exception builds an AggregateException, whose message reads the UI culture's name. The failure is
        // what awaiting the task throws, which builds nothing, so the culture is not read.
        Assert.Null(UnnamedCulture.Run(() => screen.Exporter.Run(Refresh, NoValue)));

        Assert.Same(failure, Assert.Single(host.Failures.Failures));
        Assert.Empty(host.Sink.Faults);
        Assert.Empty(host.FailFasts);
    }

    // The runtime makes the exception for a task cancelled without one, with a message from its own text, which reads
    // the UI culture.
    [Fact]
    public void A_task_cancelled_without_an_exception_reports_the_runtimes_cancellation_under_a_readable_culture()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        using var source = new CancellationTokenSource();
        source.Cancel();
        var cancelled = Task.FromCanceled(source.Token);
        screen.ViewModel.RefreshTask = _ => cancelled;

        screen.Exporter.Run(Refresh, NoValue);

        var failure = Assert.IsType<TaskCanceledException>(Assert.Single(host.Failures.Failures));
        Assert.Same(cancelled, failure.Task);
        Assert.Equal(source.Token, failure.CancellationToken);
        Assert.Null(failure.InnerException);
    }

    [Theory]
    [InlineData(nameof(FormatException))]
    [InlineData(nameof(InvalidOperationException))]
    public void A_task_cancelled_without_an_exception_reports_a_cancellation_under_a_UI_culture_whose_name_throws(
        string kind)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var reads = new List<Exception>();
        screen.ViewModel.RefreshTask = _ => Task.FromCanceled(new CancellationToken(canceled: true));

        // Ended when the method returns, so it is observed inside the call, under that culture.
        Assert.Null(UnnamedCulture.Run(() => screen.Exporter.Run(Refresh, NoValue), () =>
        {
            Exception read = kind == nameof(FormatException)
                ? new FormatException("The culture's name was read.")
                : new InvalidOperationException("The culture's name was read.");
            reads.Add(read);
            return read;
        }));

        var failure = Assert.IsType<TaskCanceledException>(Assert.Single(host.Failures.Failures));
        Assert.Equal("A task was canceled.", failure.Message);
        Assert.Same(Assert.Single(reads), failure.InnerException);

        // Documented: it carries neither the task nor its token.
        Assert.Null(failure.Task);
        Assert.Equal(CancellationToken.None, failure.CancellationToken);
        Assert.Empty(host.Sink.Faults);
        Assert.Empty(host.FailFasts);
    }

    // The documented limit: a cancellation the culture throws cannot be told from the task's own, and is reported as
    // it is.
    [Fact]
    public void A_cancellation_the_UI_culture_throws_for_a_task_cancelled_without_an_exception_is_reported_as_it_is()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var reads = new List<Exception>();
        screen.ViewModel.RefreshTask = _ => Task.FromCanceled(new CancellationToken(canceled: true));

        Assert.Null(UnnamedCulture.Run(() => screen.Exporter.Run(Refresh, NoValue), () =>
        {
            var read = new OperationCanceledException("The culture's name was read.");
            reads.Add(read);
            return read;
        }));

        Assert.Same(Assert.Single(reads), Assert.Single(host.Failures.Failures));
    }

    [Fact]
    public void A_task_cancelled_by_its_own_exception_reports_that_exception_under_a_UI_culture_whose_name_throws()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var cancellation = new OperationCanceledException("Refresh was cancelled.");
        screen.ViewModel.RefreshTask = _ => CancelledBy(cancellation);

        Assert.Null(UnnamedCulture.Run(() => screen.Exporter.Run(Refresh, NoValue)));

        Assert.Same(cancellation, Assert.Single(host.Failures.Failures));

        static async Task CancelledBy(OperationCanceledException cancellation)
        {
            await Task.CompletedTask;
            throw cancellation;
        }
    }

    // After the close the task is not awaited, so the culture is not read and nothing is reported.
    [Fact]
    public void A_task_cancelled_without_an_exception_after_the_close_reports_nothing_under_a_UI_culture_whose_name_throws()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.ViewModel.RefreshTask = _ =>
        {
            screen.Exporter.Dispose();
            return Task.FromCanceled(new CancellationToken(canceled: true));
        };

        Assert.Null(UnnamedCulture.Run(() => screen.Exporter.Run(Refresh, NoValue),
            () => new FormatException("The culture's name was read.")));

        AssertNothingWentWrong(host);
    }

    // A task's exceptions when the first is passed over: the search past it builds Task.Exception, which reads the UI
    // culture.
    [Theory]
    [InlineData("before the close", "fault")]
    [InlineData("before the close", "fault, failure")]
    [InlineData("after the close", "cancellation, failure")]
    public void A_search_past_the_first_exception_stops_under_a_UI_culture_whose_name_cannot_be_read(
        string when,
        string exceptions)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);

        // A fault's stack trace cannot be recorded under that culture, so the fault is made before it.
        var fault = exceptions.StartsWith("fault", StringComparison.Ordinal)
            ? Assert.IsType<OahuFaultException>(
                Record.Exception(() => OtherThread.Run(() => screen.ViewModel.Count.Set(7))))
            : null;
        var faultsBefore = host.Sink.Faults.Count;
        screen.ViewModel.RefreshTask = _ =>
        {
            if (when == "after the close")
                screen.Exporter.Dispose();

            var tasks = exceptions.Split(", ").Select(exception => exception switch
            {
                "fault" => Task.FromException(fault!),
                "cancellation" => Task.FromException(new OperationCanceledException("Cancelled.")),
                _ => Task.FromException(new IOException("The disk is full.")),
            }).ToArray();

            // Ended when the method returns, so it is observed inside the call, under that culture.
            return tasks.Length == 1 ? tasks[0] : Task.WhenAll(tasks);
        };

        Assert.Null(UnnamedCulture.Run(() => screen.Exporter.Run(Refresh, NoValue)));

        // The first is passed over, and the rest cannot be looked at: nothing more is reported, and what the culture
        // threw is no fault and no failure.
        Assert.Equal(faultsBefore, host.Sink.Faults.Count);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.FailFasts);
    }

    [Fact]
    public void A_method_that_awaits_WhenAll_lets_go_only_its_first_exception()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);
        var failure = new IOException("The disk is full.");
        screen.ViewModel.RefreshTask = async _ =>
        {
            // A worker the method had change the screen's source: the fault is reported, and thrown to the worker.
            var fault = Task.FromException(
                Assert.IsType<OahuFaultException>(
                    Record.Exception(() => OtherThread.Run(() => screen.ViewModel.Count.Set(7)))));

            // Awaiting the combined task throws its first exception only, so the method's task holds the fault alone.
            await Task.WhenAll(fault, Task.FromException(failure));
        };

        screen.Exporter.Run(Refresh, NoValue);

        // The fault is passed over, and nothing is left: the failure behind it is lost in the method, not by Oahu.
        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void Another_loops_fault_that_the_method_lets_go_is_a_failure_of_this_one()
    {
        using var host = new LoopHarness();
        using var foreign = new ForeignLoop();
        var screen = new Screen();

        // The method changes a source of another thread's loop, and lets what that loop throws go.
        screen.ViewModel.AfterIncrement = () => foreign.Source.Set(5);
        screen.Exporter.Run(Increment, NoValue);

        Assert.IsType<OahuFaultException>(Assert.Single(foreign.Harness.Sink.Faults));
        Assert.IsType<OahuFaultException>(Assert.Single(host.Failures.Failures));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void What_the_screens_token_callbacks_throw_are_failures_one_for_each_and_the_others_still_run()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var token = TokenOfARunningMethod(screen);
        var ran = new List<string>();
        var first = new InvalidOperationException("A callback broke.");
        var third = new ObjectDisposedException("What another callback used.");
        token.Register(() =>
        {
            ran.Add("first");
            throw first;
        });
        token.Register(() => ran.Add("second"));
        token.Register(() =>
        {
            ran.Add("third");
            throw third;
        });

        screen.Exporter.Dispose();

        // The token runs the callbacks last registered first, and all of them. Then each exception is a failure of
        // its own, as it is when the method itself throws: the app goes on.
        Assert.Equal(["third", "second", "first"], ran);
        Assert.Equal([third, first], host.Failures.Failures);
        Assert.Equal(Environment.CurrentManagedThreadId, host.Failures.ThreadOf(first));
        Assert.Empty(host.Sink.Faults);
        Assert.False(host.Loop.IsFaulted);
    }

    [Fact]
    public void What_a_source_linked_to_the_screens_token_throws_from_its_own_cancel_is_one_failure_reported_whole()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var token = TokenOfARunningMethod(screen);
        var before = new InvalidOperationException("A callback registered before the link broke.");
        var inLinked = new InvalidOperationException("A library's callback on the linked token broke.");
        var after = new ObjectDisposedException("What a callback registered after the link used.");
        token.Register(() => throw before);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        linked.Token.Register(() => throw inLinked);
        var cancelled = new OperationCanceledException(linked.Token);
        linked.Token.Register(() => throw cancelled);
        token.Register(() => throw after);

        screen.Exporter.Dispose();

        // The linked source cancels from a callback on the screen's token, and throws an aggregate of what its own
        // callbacks threw. That callback threw the aggregate: it is one failure, as thrown, with the cancellation
        // still inside it, in its place among the others.
        Assert.Equal(3, host.Failures.Failures.Count);
        Assert.Same(after, host.Failures.Failures[0]);
        var wrapped = Assert.IsType<AggregateException>(host.Failures.Failures[1]);
        Assert.Equal<Exception>([cancelled, inLinked], wrapped.InnerExceptions);
        Assert.Same(before, host.Failures.Failures[2]);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_source_linked_to_the_screens_token_whose_callbacks_threw_only_cancellations_is_a_failure()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var token = TokenOfARunningMethod(screen);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        var cancelled = new OperationCanceledException(linked.Token);
        linked.Token.Register(() => throw cancelled);

        screen.Exporter.Dispose();

        // A cancellation is expected from a callback that throws it. The linked source threw an aggregate, which is
        // not one, so it is reported whole.
        var wrapped = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
        Assert.Same(cancelled, Assert.Single(wrapped.InnerExceptions));
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("a context with a thread of its own")]
    [InlineData("the base context")]
    [InlineData("a context whose Send is not supported, on the UI thread")]
    public void A_callback_registered_in_a_context_runs_where_its_Send_runs_it_and_its_failure_is_reported_on_the_UI_thread(
        string context)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);
        var token = TokenOfARunningMethod(screen);
        var ui = Environment.CurrentManagedThreadId;
        var broke = new InvalidOperationException("A callback in a worker's context broke.");
        int? ranOn = null;
        OahuFaultException? refused = null;
        void Register() =>
            token.Register(
                () =>
                {
                    ranOn = Environment.CurrentManagedThreadId;
                    try
                    {
                        screen.ViewModel.Count.Set(9);
                    }
                    catch (OahuFaultException fault)
                    {
                        refused = fault;
                    }

                    throw broke;
                },
                useSynchronizationContext: true);

        if (context == "a context whose Send is not supported, on the UI thread")
        {
            // As WinUI's DispatcherQueueSynchronizationContext is: the UI thread's own context, current when the
            // callback is registered and when the token is cancelled, whose Send throws.
            var before = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new NoSendContext());
            try
            {
                Register();
                screen.Exporter.Dispose();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(before);
            }

            // .NET calls Send even for the context that is current: the callback does not run, and what Send threw is
            // the failure.
            Assert.Null(ranOn);
            var unsupported = Assert.IsType<NotSupportedException>(Assert.Single(host.Failures.Failures));
            Assert.Equal(ui, host.Failures.ThreadOf(unsupported));
            Assert.Equal(1, screen.ViewModel.Count.Current);
            Assert.Empty(host.Sink.Faults);
            return;
        }

        OtherThread.Run(() =>
        {
            // A library on a worker with a context registers to be called back in that context.
            SynchronizationContext.SetSynchronizationContext(
                context == "the base context" ? new SynchronizationContext() : new ThreadOfItsOwnContext());
            Register();
        });

        screen.Exporter.Dispose();

        // .NET runs it through that context's Send while Dispose waits, so before Dispose returns, on the thread that
        // Send runs it on. Oahu cancels the token and reports what the callback threw on the UI thread. Changing a
        // bound source there is a fault only when that thread is not the UI thread.
        Assert.Same(broke, Assert.Single(host.Failures.Failures));
        Assert.Equal(ui, host.Failures.ThreadOf(broke));
        if (context == "the base context")
        {
            Assert.Equal(ui, ranOn);
            Assert.Null(refused);
            Assert.Equal(9, screen.ViewModel.Count.Current);
            Assert.Empty(host.Sink.Faults);
        }
        else
        {
            Assert.NotNull(ranOn);
            Assert.NotEqual(ui, ranOn);
            Assert.NotNull(refused);
            Assert.Equal(refused.Message, Assert.Single(host.Sink.Faults).Message);
            Assert.Equal(1, screen.ViewModel.Count.Current);
        }
    }

    [Fact]
    public void A_callback_registered_after_the_close_runs_inside_Register_whatever_its_context_and_throws_there()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var token = TokenOfARunningMethod(screen);
        screen.Exporter.Dispose();
        var ui = Environment.CurrentManagedThreadId;
        var broke = new InvalidOperationException("A callback registered after the close broke.");
        int? ranOn = null;

        // The token is cancelled already, and the UI thread's context does not support Send, as WinUI's does not.
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new NoSendContext());
        Exception? thrown;
        try
        {
            thrown = Record.Exception(() => token.Register(
                () =>
                {
                    ranOn = Environment.CurrentManagedThreadId;
                    throw broke;
                },
                useSynchronizationContext: true));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }

        // .NET runs it at once, inside Register, on the thread that registers it, and does not go through the
        // context: what it throws comes out of Register, to the code that registered it, and is no failure of the
        // close's.
        Assert.Equal(ui, ranOn);
        Assert.Same(broke, thrown);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("a cancellation inside")]
    [InlineData("failures inside")]
    [InlineData("nothing inside")]
    public void An_aggregate_a_token_callback_throws_is_one_failure_reported_whole(string holding)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var token = TokenOfARunningMethod(screen);
        var aggregate = holding switch
        {
            "a cancellation inside" => new AggregateException(
                "Could not finish saving on close",
                new OperationCanceledException(token)),
            "failures inside" => new AggregateException(
                "Saving on close failed.",
                new InvalidOperationException("The draft broke."),
                new IOException("The disk is full.")),
            _ => new AggregateException("A callback broke, and wrapped nothing."),
        };
        var broke = new InvalidOperationException("Another callback broke.");
        token.Register(() => throw aggregate);
        token.Register(() => throw broke);

        screen.Exporter.Dispose();

        // The callback threw the aggregate, so the aggregate is the failure, with its message and what it holds, as it
        // would be had a method thrown it. A cancellation inside it does not make it expected.
        Assert.Equal<Exception>([broke, aggregate], host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("of the screen's token")]
    [InlineData("of another token")]
    public void A_cancellation_that_a_token_callback_throws_is_expected_and_the_other_failures_are_reported(string which)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var token = TokenOfARunningMethod(screen);
        var broke = new InvalidOperationException("A callback broke.");
        token.Register(() => throw broke);
        token.Register(() => throw (which == "of another token"
            ? new OperationCanceledException("Something else was cancelled.")
            : new OperationCanceledException(token)));
        token.Register(() => throw new TaskCanceledException());

        screen.Exporter.Dispose();

        Assert.Equal([broke], host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_failure_sink_that_throws_as_it_is_told_of_a_callbacks_failure_is_a_fault_and_the_rest_are_still_reported()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var token = TokenOfARunningMethod(screen);
        var first = new InvalidOperationException("A callback broke.");
        var second = new InvalidOperationException("Another callback broke.");
        token.Register(() => throw first);
        token.Register(() => throw second);
        host.Failures.Throws = true;

        var escaped = Record.Exception(screen.Exporter.Dispose);

        // Dispose throws nothing. The sink was told of both, and each time it threw is a fault, as it is anywhere.
        Assert.Null(escaped);
        Assert.Equal([second, first], host.Failures.Failures);
        Assert.Equal(2, host.Sink.Faults.Count);
        Assert.All(host.Sink.Faults, fault => Assert.Equal("The failure log is gone.", fault.Message));
    }

    [Theory]
    [InlineData("a failure")]
    [InlineData("a cancellation")]
    [InlineData("a failure and a cancellation")]
    public void What_the_UI_culture_throws_as_the_cancel_wraps_what_the_callbacks_threw_is_the_one_failure(string threw)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);
        var token = TokenOfARunningMethod(screen);
        var ran = new List<string>();
        token.Register(() =>
        {
            ran.Add("first");
            if (threw.EndsWith("a cancellation", StringComparison.Ordinal))
                throw new OperationCanceledException(token);
        });
        token.Register(() => ran.Add("second"));
        token.Register(() =>
        {
            ran.Add("third");
            if (threw.StartsWith("a failure", StringComparison.Ordinal))
                throw new InvalidOperationException("A callback broke.");
        });

        // The cancel wraps what the callbacks threw in an AggregateException, whose message reads the UI culture's
        // name, and that culture throws.
        Assert.Null(UnnamedCulture.Run(screen.Exporter.Dispose));

        // Every callback ran, and the screen closed. What the culture threw is the one failure: the wrapper, with what
        // the callbacks threw, was never made. The app goes on.
        Assert.Equal(["third", "second", "first"], ran);
        var failure = Assert.IsType<InvalidOperationException>(Assert.Single(host.Failures.Failures));
        Assert.Equal("The culture's name was read.", failure.Message);
        Assert.Equal(0, screen.Exporter.SubscribedCount);
        Assert.Empty(host.Sink.Faults);
        Assert.False(host.Loop.IsFaulted);

        // Closed: a second call does nothing.
        screen.Exporter.Dispose();
        Assert.Single(host.Failures.Failures);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("holding failures and a cancellation")]
    public void An_aggregate_the_UI_culture_throws_is_reported_whole_when_empty_and_otherwise_by_what_it_holds(
        string holding)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var token = TokenOfARunningMethod(screen);
        token.Register(() => throw new InvalidOperationException("A callback broke."));
        var first = new IOException("What the culture held first.");
        var second = new FormatException("What the culture held second.");
        Exception[] held = holding == "empty" ? [] : [first, new OperationCanceledException(), second];

        // Made before: making an aggregate reads the UI culture, so one made as the culture's name is read would
        // recurse, and the runtime ends the process for that.
        var aggregate = new AggregateException(held);

        // The culture throws an aggregate of its own as the cancel builds its wrapper. Both are an AggregateException
        // out of the cancel.
        Assert.Null(UnnamedCulture.Run(screen.Exporter.Dispose, () => aggregate));

        // So what it holds is reported as what the callbacks threw would be: each failure, and no cancellation. The
        // cancel's own is never empty, so an empty one is the culture's, reported whole as the one failure.
        Assert.Equal(holding == "empty" ? [aggregate] : [first, second], host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("alone")]
    [InlineData("in an aggregate")]
    public void A_cancellation_the_UI_culture_throws_as_the_screen_closes_is_not_reported(string how)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var token = TokenOfARunningMethod(screen);
        token.Register(() => throw new InvalidOperationException("A callback broke."));

        // Made before, as above: making either reads the UI culture.
        var cancellation = new OperationCanceledException();
        Exception thrown = how == "alone" ? cancellation : new AggregateException(cancellation);

        Assert.Null(UnnamedCulture.Run(screen.Exporter.Dispose, () => thrown));

        // A cancellation after the close is not reported, whether the culture throws it bare or in an aggregate.
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Callbacks_that_throw_nothing_leave_the_UI_culture_unread()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var token = TokenOfARunningMethod(screen);
        var ran = 0;
        token.Register(() => ran++);
        token.Register(() => ran++);

        Assert.Null(UnnamedCulture.Run(screen.Exporter.Dispose));

        Assert.Equal(2, ran);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_failure_sink_that_throws_as_it_is_told_what_the_UI_culture_threw_is_a_fault_and_the_close_throws_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var token = TokenOfARunningMethod(screen);
        token.Register(() => throw new InvalidOperationException("A callback broke."));
        host.Failures.Throws = true;

        Assert.Null(UnnamedCulture.Run(screen.Exporter.Dispose));

        // What the sink threw is a fault, as it is anywhere, and the fault sink had it before the culture was read.
        // The recording sink then reads its trace, under that culture, and that throws, so the loop ended the app
        // itself, as it does for any fault there.
        var failure = Assert.IsType<InvalidOperationException>(Assert.Single(host.Failures.Failures));
        Assert.Equal("The culture's name was read.", failure.Message);
        Assert.Equal("The failure log is gone.", Assert.Single(host.Sink.Faults).Message);
        Assert.Equal(
            ["An Oahu fault ended the app: System.InvalidOperationException. The fault sink threw " +
                "System.InvalidOperationException as it handled it."],
            host.FailFasts);
    }

    [Theory]
    [InlineData("disposes the exporter again")]
    [InlineData("runs a member")]
    [InlineData("subscribes")]
    [InlineData("disposes the loop")]
    [InlineData("pumps the run loop")]
    public void A_failure_sink_that_uses_what_is_closing_as_it_is_told_of_a_callbacks_failure_finds_it_closed(string does)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);
        var token = TokenOfARunningMethod(screen);
        var first = new InvalidOperationException("A callback broke.");
        var second = new InvalidOperationException("Another callback broke.");
        token.Register(() => throw first);
        token.Register(() => throw second);
        var pumped = new List<string>();
        host.Loop.Post(() => pumped.Add("posted before the close"));
        host.Failures.Reporting = _ =>
        {
            switch (does)
            {
                case "disposes the exporter again":
                    screen.Exporter.Dispose();
                    break;
                case "runs a member":
                    screen.Exporter.Run(Increment, NoValue);
                    break;
                case "subscribes":
                    screen.Exporter.Subscribe(Count);
                    break;
                case "disposes the loop":
                    host.Loop.Dispose();
                    break;
                case "pumps the run loop":
                    host.Dispatcher.RunPosted();
                    break;
            }
        };

        screen.Exporter.Dispose();

        // The exporter was disposed, and its token cancelled, before the sink was told of anything: so the sink is
        // told of each failure once, whatever it does, and what it does meets a closed exporter.
        Assert.Equal([second, first], host.Failures.Failures);
        Assert.Equal(0, screen.Exporter.SubscribedCount);
        Assert.Equal([nameof(ViewModel.Refresh)], screen.ViewModel.Calls);
        Assert.Equal([1], screen.Sink.Ints(Count));
        switch (does)
        {
            case "runs a member":
                Assert.Equal(
                    Enumerable.Repeat($"Member {Increment} of MembersViewModel was run after the exporter was disposed.", 2),
                    host.Sink.Faults.Select(fault => Assert.IsType<OahuFaultException>(fault).Message));
                break;
            case "subscribes":
                Assert.Equal(
                    Enumerable.Repeat($"Stream {Count} of MembersViewModel was subscribed after the exporter was disposed.", 2),
                    host.Sink.Faults.Select(fault => Assert.IsType<OahuFaultException>(fault).Message));
                break;
            default:
                Assert.Empty(host.Sink.Faults);
                break;
        }

        // Dispose is not a call across the seam, so a run loop pumped inside it runs what was posted, once.
        Assert.Equal(does == "pumps the run loop" ? ["posted before the close"] : [], pumped);
    }

    [Fact]
    public void A_token_callback_that_throws_what_the_loop_already_reported_as_a_fault_is_not_a_failure_too()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);
        var token = TokenOfARunningMethod(screen);
        token.Register(() => OtherThread.Run(() => screen.ViewModel.Count.Set(5)));

        screen.Exporter.Dispose();

        // The source's thread check reported the fault, and threw the callback one that counts as reported.
        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void A_screen_whose_token_no_method_took_closes_with_nothing_to_report()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Run(Increment, NoValue);

        screen.Exporter.Dispose();

        AssertNothingWentWrong(host);
    }

    [Fact]
    public void A_call_the_screen_makes_while_it_receives_a_message_runs_and_is_delivered_later_in_the_same_turn()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);
        var inside = false;
        screen.Sink.OnReceive = _ =>
        {
            if (screen.ViewModel.Count.Current != 2 || inside)
                return;

            inside = true;
            screen.Exporter.Run(Add, IntBytes(10));

            // Not outermost: what it changed was not delivered inside this call.
            Assert.Equal([1, 2], screen.Sink.Ints(Count));
            inside = false;
        };

        screen.ViewModel.Count.Set(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([1, 2, 12], screen.Sink.Ints(Count));
        AssertNothingWentWrong(host);
    }

    [Fact]
    public void A_failure_observed_while_a_native_call_pumps_the_run_loop_waits_for_the_call_to_end()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var pending = new TaskCompletionSource();
        screen.ViewModel.SaveTask = () => pending.Task;
        screen.Exporter.Run(Save, NoValue);
        var broken = new InvalidOperationException("Broken later.");
        CompleteAndWaitForPost(host, () => OtherThread.Run(() => pending.SetException(broken)));
        var reportedInside = -1;
        screen.ViewModel.AfterIncrement = () =>
        {
            host.Dispatcher.RunPosted();
            reportedInside = host.Failures.Failures.Count;
        };

        // A method that pumps the run loop, as a modal dialog would, inside a call from the native side.
        screen.Exporter.Run(Increment, NoValue);

        Assert.Equal(0, reportedInside);
        host.Dispatcher.RunPosted();
        Assert.Same(broken, Assert.Single(host.Failures.Failures));
    }

    // Completing the task can queue its continuation to the thread pool. Draining the dispatcher
    // observes its outcome only after that continuation has posted it. The wait is for one post more than were queued
    // before the task completed, so work queued earlier, such as a delivery turn, does not end it early.
    private static void CompleteAndWaitForPost(LoopHarness host, Action complete)
    {
        var queued = host.Dispatcher.PostedCount;
        complete();
        Assert.True(SpinWait.SpinUntil(() => host.Dispatcher.PostedCount > queued, TimeSpan.FromSeconds(10)),
            "The exporter did not post the completed task's outcome.");
    }

    private static void AssertNothingWentWrong(LoopHarness host)
    {
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // Opens a screen, calls the member, whose method returns the task, and closes the screen. Only a weak reference to
    // its exporter is left.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RunAndClose(int member, Task task, bool ambient = false)
    {
        var screen = new Screen();
        screen.ViewModel.SaveTask = () => task;
        screen.ViewModel.RefreshTask = _ => task;

        // The async local holds the exporter for the call only.
        Ambient.Value = ambient ? screen.Exporter : null;
        screen.Exporter.Run(member, NoValue);
        Ambient.Value = null;
        screen.Exporter.Dispose();
        return new WeakReference(screen.Exporter);
    }

    // Runs a method that takes the screen's token and has not ended, and returns the token it was given.
    private static CancellationToken TokenOfARunningMethod(Screen screen)
    {
        CancellationToken taken = default;
        screen.ViewModel.RefreshTask = token =>
        {
            taken = token;
            return new TaskCompletionSource().Task;
        };
        screen.Exporter.Run(Refresh, NoValue);
        Assert.True(taken.CanBeCanceled);
        return taken;
    }

    private static byte[] IntBytes(int value) =>
        new OahuWriter().WriteMessage(value, static (writer, value) => writer.WriteInt(value)).ToArray();

    private static byte[] StringBytes(string value) =>
        new OahuWriter().WriteMessage(value, static (writer, value) => writer.WriteString(value)).ToArray();

    // A context whose Send is not supported, as WinUI's DispatcherQueueSynchronizationContext's is not.
    private sealed class NoSendContext : SynchronizationContext
    {
        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException("Send not supported");
    }

    // A context that runs what is sent to it on a thread of its own, and waits for it, as some UI frameworks' do.
    private sealed class ThreadOfItsOwnContext : SynchronizationContext
    {
        public override void Send(SendOrPostCallback d, object? state)
        {
            Exception? thrown = null;
            var thread = new Thread(() =>
            {
                try
                {
                    d(state);
                }
                catch (Exception failure)
                {
                    thrown = failure;
                }
            });
            thread.Start();
            thread.Join();
            if (thrown is not null)
                ExceptionDispatchInfo.Throw(thrown);
        }
    }

    private sealed class CountingContext : SynchronizationContext
    {
        private int _posts;

        public int Posts => Volatile.Read(ref _posts);

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _posts);
            base.Post(d, state);
        }

        public override void Send(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _posts);
            base.Send(d, state);
        }
    }

    private sealed class Screen
    {
        public Screen(bool connect = true)
        {
            Exporter = new MembersExporter(ViewModel);
            if (connect)
                Exporter.Connect(Sink);
        }

        public ViewModel ViewModel { get; } = new();

        public RecordingSink Sink { get; } = new();

        public MembersExporter Exporter { get; }
    }

    private sealed class ViewModel
    {
        public StateSource<int> Count { get; } = new(1);

        public KeyedListSource<Line> Lines { get; } = new();

        public List<string> Calls { get; } = [];

        public Action? AfterIncrement { get; set; }

        public Func<Task>? SaveTask { get; set; }

        public Func<CancellationToken, Task>? RefreshTask { get; set; }

        public void Increment()
        {
            Calls.Add(nameof(Increment));
            Count.Set(Count.Current + 1);
            AfterIncrement?.Invoke();
        }

        public void Add(int value)
        {
            Calls.Add(nameof(Add));
            Count.Set(Count.Current + value);
        }

        public void RenameSecond(string text) => Lines.Update("b", row => row with { Text = text });

        public Task Save()
        {
            Calls.Add(nameof(Save));
            return SaveTask!();
        }

        public Task Search(string text)
        {
            Calls.Add(nameof(Search) + ":" + text);
            return Task.CompletedTask;
        }

        public Task Refresh(CancellationToken cancellation)
        {
            Calls.Add(nameof(Refresh));
            return RefreshTask!(cancellation);
        }

        public Task Find(string text, CancellationToken cancellation)
        {
            Calls.Add(nameof(Find) + ":" + text);
            return RefreshTask!(cancellation);
        }
    }

    private sealed class MembersExporter(ViewModel viewModel) : OahuExporter("MembersViewModel", 0x4D454D4245525331UL)
    {
        public void CallOutside() => Call(NoValue, viewModel.Increment);

        protected override IDisposable? OpenStream(int stream) => stream switch
        {
            Count => Forward(stream, viewModel.Count, static (writer, value) => writer.WriteInt(value)),
            Lines => ForwardList(stream, viewModel.Lines, WriteLine),
            _ => null,
        };

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            switch (member)
            {
                case Increment:
                    Call(argument, viewModel.Increment);
                    break;
                case Rename:
                    Call(argument, static (ref OahuReader reader) => reader.ReadString(), viewModel.RenameSecond);
                    break;
                case Add:
                    Call(argument, static (ref OahuReader reader) => reader.ReadInt(), viewModel.Add);
                    break;
                case Save:
                    CallTask(argument, viewModel.Save);
                    break;
                case Search:
                    CallTask(argument, static (ref OahuReader reader) => reader.ReadString(), viewModel.Search);
                    break;
                case Refresh:
                    CallTask(argument, viewModel.Refresh);
                    break;
                case Find:
                    CallTask(argument, static (ref OahuReader reader) => reader.ReadString(), viewModel.Find);
                    break;
                case CallsNothing:
                    break;
                case CallsTwice:
                    Call(argument, viewModel.Increment);
                    Call(argument, viewModel.Increment);
                    break;
                case AddAfterACall:
                    // An exporter that runs another member itself before it calls this member's method.
                    Run(Increment, NoValue);
                    Call(argument, static (ref OahuReader reader) => reader.ReadInt(), viewModel.Add);
                    break;
                case NegativeAdd:
                    Call(argument, static (ref OahuReader reader) => reader.ReadInt(), viewModel.Add);
                    break;
                default:
                    // No member has this number: nothing is called, and Run raises the fault.
                    break;
            }
        }
    }

    // An exporter that gives Call or CallTask a null method or reader for one member, as a hand-written one could.
    private sealed class NullsExporter(string helper, string missing)
        : OahuExporter("NullsViewModel", 0x4E554C4C53564D31UL)
    {
        public List<string> Ran { get; } = [];

        public void CallOutside() => Call(NoValue, null!);

        protected override IDisposable? OpenStream(int stream) => null;

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            var read = missing == "argument reader" ? null! : (OahuReadFunc<int>)Read;
            var noMethod = missing == "method";
            switch (helper)
            {
                case "Call, no value":
                    Call(argument, noMethod ? null! : () => Ran.Add("method"));
                    break;
                case "Call, a value":
                    Call(argument, read, noMethod ? null! : _ => Ran.Add("method"));
                    break;
                case "CallTask, no value":
                    CallTask(argument, noMethod ? null! : Method);
                    break;
                case "CallTask, a value":
                    CallTask(argument, read, noMethod ? null! : _ => Method());
                    break;
                case "CallTask, no value and the token":
                    CallTask(argument, noMethod ? null! : _ => Method());
                    break;
                default:
                    CallTask(argument, read, noMethod ? null! : (_, _) => Method());
                    break;
            }
        }

        private int Read(ref OahuReader reader)
        {
            Ran.Add("reader");
            return reader.ReadInt();
        }

        private Task Method()
        {
            Ran.Add("method");
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingSink : IOahuSink
    {
        public List<(int Stream, byte[] Bytes)> Messages { get; } = [];

        public Action<int>? OnReceive { get; set; }

        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
            Messages.Add((stream, message.ToArray()));
            OnReceive?.Invoke(stream);
        }

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");

        public List<int> Ints(int stream) =>
            [.. Messages.Where(message => message.Stream == stream).Select(message => new OahuReader(message.Bytes).ReadInt())];

        public List<IReadOnlyList<ListOp<Line>>> Batches(int stream) =>
            [.. Messages.Where(message => message.Stream == stream).Select(message => new OahuReader(message.Bytes).ReadBatch(ReadLine))];
    }

    private sealed record Line(string Key, string Text) : IOahuKeyed;

    private static void WriteLine(OahuWriter writer, Line line)
    {
        writer.WriteString(line.Key);
        writer.WriteString(line.Text);
    }

    private static Line ReadLine(ref OahuReader reader) => new(reader.ReadString(), reader.ReadString());
}

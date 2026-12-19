using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Sources;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

/// <summary>
/// A member the screen runs awaited: whether the call says its work was over, and the completion the sink is told of
/// later, its order against what the method changed, and the close and the loop's end that stop it. The cancel of the
/// call's own token is in the other part of the class.
/// </summary>
public sealed partial class ExporterAwaitedRunTests
{
    private const int Count = 0;
    private const int Value = 1;
    private const int Notices = 2;
    private const int Draft = 3;

    private const int Increment = 0;
    private const int Load = 1;
    private const int Refresh = 2;
    private const int Throws = 3;
    private const int EditValue = 4;
    private const int Nest = 5;
    private const int NullTask = 6;
    private const int Release = 7;
    private const int Fetch = 8;
    private const int EditDraft = 9;

    private const ulong Hash = 0x4157414954454431UL;

    private static readonly byte[] NoValue = [];

    [Theory]
    [InlineData("a method that returns nothing")]
    [InlineData("an edit")]
    [InlineData("a task that had succeeded")]
    public void A_call_whose_work_is_over_when_it_returns_returns_true_and_no_completion_follows(string what)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Count);
        screen.Exporter.Subscribe(Value);
        screen.ViewModel.Loads.Enqueue(Task.CompletedTask);

        var over = what switch
        {
            "a method that returns nothing" => screen.Exporter.RunAwaited(Increment, 1, NoValue),
            "an edit" => screen.Exporter.RunAwaited(EditValue, 1, IntBytes(5)),
            _ => screen.Exporter.RunAwaited(Load, 1, NoValue),
        };

        Assert.True(over);
        host.Dispatcher.RunPosted();
        Assert.DoesNotContain(screen.Log, entry => entry.StartsWith("complete", StringComparison.Ordinal));
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // What the call changed has reached the screen when it returns true: an outermost call returns after its drain.
    [Fact]
    public void A_call_that_returns_true_has_delivered_what_the_member_changed()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Count);

        Assert.True(screen.Exporter.RunAwaited(Increment, 1, NoValue));

        Assert.Equal(["receive 0:1", "receive 0:2"], screen.Log);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("cancelled")]
    public void A_task_that_had_ended_badly_when_its_method_returned_returns_true_and_is_reported_in_the_call(string outcome)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var broken = new InvalidOperationException("Broken at once.");
        screen.ViewModel.Loads.Enqueue(outcome == "failed" ? Task.FromException(broken) : Task.FromCanceled(new(true)));

        Assert.True(screen.Exporter.RunAwaited(Load, 1, NoValue));

        var failure = Assert.Single(host.Failures.Failures);
        if (outcome == "failed")
            Assert.Same(broken, failure);
        else
            Assert.IsType<TaskCanceledException>(failure);
        host.Dispatcher.RunPosted();
        Assert.Equal(["failure"], screen.Log);
    }

    [Fact]
    public void A_method_that_throws_returns_true_and_its_failure_is_reported()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);

        Assert.True(screen.Exporter.RunAwaited(Throws, 1, NoValue));

        Assert.Same(screen.ViewModel.Broken, Assert.Single(host.Failures.Failures));
        host.Dispatcher.RunPosted();
        Assert.Equal(["failure"], screen.Log);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("a null task")]
    [InlineData("a number that names no member")]
    [InlineData("a call after the exporter is disposed")]
    public void A_call_that_is_a_fault_returns_true(string what)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        if (what == "a call after the exporter is disposed")
            screen.Exporter.Dispose();

        Assert.True(screen.Exporter.RunAwaited(what == "a null task" ? NullTask : 99, 1, NoValue));

        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Empty(screen.Log);
    }

    // The completion goes to the sink, so an awaited run needs one. The fault comes before the member is invoked: the
    // method does not run, and nothing of the call reaches a sink connected later.
    [Fact]
    public void An_awaited_run_before_the_sink_is_connected_is_a_fault_runs_nothing_and_sends_nothing_later()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var viewModel = new ViewModel();
        var exporter = new AwaitedExporter(viewModel);
        var pending = viewModel.Pending();
        var ran = false;
        viewModel.BeforeLoad = () => ran = true;

        Assert.True(exporter.RunAwaited(Load, 1, NoValue));

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("no sink", fault.Message, StringComparison.Ordinal);
        Assert.False(ran);
        Assert.Same(pending.Task, Assert.Single(viewModel.Loads));
        exporter.Connect(new LoggingSink(log));
        exporter.Subscribe(Count);
        pending.SetResult();
        host.Dispatcher.RunPosted();
        Assert.Equal(["receive 0:1"], log);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void A_plain_run_before_the_sink_is_connected_still_runs_the_member()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var viewModel = new ViewModel();
        var exporter = new AwaitedExporter(viewModel);

        exporter.Run(Increment, NoValue);

        Assert.Empty(host.Sink.Faults);
        Assert.Equal(2, viewModel.Count.Current);
        exporter.Connect(new LoggingSink(log));
        exporter.Subscribe(Count);
        Assert.Equal(["receive 0:2"], log);
    }

    [Fact]
    public void A_task_still_running_returns_false_and_its_completion_is_sent_once_with_its_id_in_a_later_pass()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var pending = screen.ViewModel.Pending();

        Assert.False(screen.Exporter.RunAwaited(Load, 0x1_0000_0002L, NoValue));
        host.Dispatcher.RunPosted();
        Assert.Empty(screen.Log);

        CompleteAndWaitForPost(host, pending.SetResult);
        Assert.Empty(screen.Log);
        host.Dispatcher.RunPosted();

        Assert.Equal(["complete 4294967298"], screen.Log);
        host.Dispatcher.RunPosted();
        Assert.Single(screen.Log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // The loop's thread has a synchronization context of its platform's. A task that ends on it has its report posted
    // from it before the code that ended it goes on, not later from the thread pool, so the next pass sends the
    // completion.
    [Fact]
    public void A_task_that_ends_on_the_loops_thread_has_its_report_posted_before_the_code_that_ended_it_goes_on()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var pending = screen.ViewModel.Pending();
        Assert.False(screen.Exporter.RunAwaited(Load, 3, NoValue));
        host.Dispatcher.RunPosted();
        var posting = new PostingThreads(host.Dispatcher);

        UIThreadContext.Run(pending.SetResult);

        Assert.Equal([Environment.CurrentManagedThreadId], posting.Threads);
        host.Dispatcher.RunPosted();
        Assert.Equal(["complete 3"], screen.Log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void What_the_method_changed_before_its_task_ended_reaches_the_sink_before_the_completion()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Count);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 3, NoValue);

        // The method's last segment, after its last await, on the UI thread, then the end of its task.
        screen.ViewModel.Count.Set(7);
        screen.ViewModel.Count.Set(8);
        CompleteAndWaitForPost(host, pending.SetResult);
        host.Dispatcher.RunPosted();

        Assert.Equal(["receive 0:1", "receive 0:8", "complete 3"], screen.Log);
    }

    // The order is the pass's own, not the dispatcher's: the pass that observes the end delivers what is queued, then
    // sends the completion, whatever the dispatcher has posted behind it.
    [Fact]
    public void The_pass_that_observes_the_end_delivers_what_is_queued_before_it_sends_the_completion()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Count);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 3, NoValue);
        CompleteAndWaitForPost(host, pending.SetResult);

        // Queued now, and its turn is posted behind the report.
        screen.ViewModel.Count.Set(4);
        Assert.Equal(2, host.Dispatcher.PostedCount);
        host.Dispatcher.RunNext();

        Assert.Equal(["receive 0:1", "receive 0:4", "complete 3"], screen.Log);
        host.Dispatcher.RunPosted();
        Assert.Equal(3, screen.Log.Count);
    }

    [Fact]
    public void A_method_whose_last_segment_runs_inside_another_native_call_completes_after_that_call_has_delivered()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Count);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 3, NoValue);
        screen.ViewModel.Released = () =>
        {
            screen.ViewModel.Count.Set(20);
            pending.SetResult();
        };

        CompleteAndWaitForPost(host, () => screen.Exporter.Run(Release, NoValue));

        Assert.Equal(["receive 0:1", "receive 0:20"], screen.Log);
        host.Dispatcher.RunPosted();
        Assert.Equal(["receive 0:1", "receive 0:20", "complete 3"], screen.Log);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("cancelled")]
    public void A_task_that_ends_badly_later_is_reported_as_for_a_plain_run_and_then_completes_the_call(string outcome)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Count);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 9, NoValue);
        var broken = new InvalidOperationException("Broken later.");

        screen.ViewModel.Count.Set(5);
        CompleteAndWaitForPost(host, outcome == "failed" ? () => pending.SetException(broken) : () => pending.SetCanceled());
        host.Dispatcher.RunPosted();

        var failure = Assert.Single(host.Failures.Failures);
        if (outcome == "failed")
            Assert.Same(broken, failure);
        else
            Assert.IsType<TaskCanceledException>(failure);
        Assert.Equal(["receive 0:1", "receive 0:5", "failure", "complete 9"], screen.Log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Two_overlapping_calls_of_one_method_complete_with_their_own_ids_in_the_order_their_tasks_end()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var first = screen.ViewModel.Pending();
        var second = screen.ViewModel.Pending();

        Assert.False(screen.Exporter.RunAwaited(Load, 1, NoValue));
        Assert.False(screen.Exporter.RunAwaited(Load, 2, NoValue));
        CompleteAndWaitForPost(host, second.SetResult);
        host.Dispatcher.RunPosted();
        CompleteAndWaitForPost(host, first.SetResult);
        host.Dispatcher.RunPosted();

        Assert.Equal(["complete 2", "complete 1"], screen.Log);
    }

    [Fact]
    public void A_plain_run_of_the_same_method_sends_no_completion()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var plain = screen.ViewModel.Pending();
        var awaited = screen.ViewModel.Pending();

        screen.Exporter.Run(Load, NoValue);
        Assert.False(screen.Exporter.RunAwaited(Load, 2, NoValue));
        CompleteAndWaitForPost(host, plain.SetResult);
        CompleteAndWaitForPost(host, awaited.SetResult);
        host.Dispatcher.RunPosted();

        Assert.Equal(["complete 2"], screen.Log);
    }

    // The documented exception: an event source that holds occurrences for its first observer releases them in a pass
    // of its own. Here the release, pumped inside another native call, is posted again when that call ends, behind
    // the pass that observes the task's end, so the completion comes before the held occurrence and before what the
    // method published while the source waited. Each still arrives, once.
    [Fact]
    public void Held_events_whose_release_is_posted_again_behind_the_end_of_the_task_arrive_after_the_completion()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.ViewModel.Notices.Publish(1);
        screen.Exporter.Subscribe(Notices);
        var pending = screen.ViewModel.Pending();
        Assert.False(screen.Exporter.RunAwaited(Load, 3, NoValue));

        // The method's last segment publishes while the source waits to release. Then a native call pumps the run
        // loop, which reaches the release inside the call, and the task ends before the call returns.
        screen.ViewModel.Notices.Publish(2);
        screen.ViewModel.Released = () =>
        {
            host.Dispatcher.RunPosted();
            var queued = host.Dispatcher.PostedCount;
            pending.SetResult();
            Assert.True(SpinWait.SpinUntil(() => host.Dispatcher.PostedCount > queued, TimeSpan.FromSeconds(10)));
        };
        screen.Exporter.Run(Release, NoValue);
        Assert.Empty(screen.Log);

        host.Dispatcher.RunPosted();

        Assert.Equal(["complete 3", "receive 2:1", "receive 2:2"], screen.Log);
        host.Dispatcher.RunPosted();
        Assert.Equal(3, screen.Log.Count);
        Assert.Empty(host.Sink.Faults);
    }

    // The documented exception again: the method publishes to a holding source with no observer, its task ends, and
    // the screen subscribes before the pass that observes the end runs. The release is posted behind that pass, so the
    // held occurrence arrives after the completion, once.
    [Fact]
    public void Held_events_published_by_the_method_before_the_screen_subscribed_arrive_after_the_completion()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var pending = screen.ViewModel.Pending();
        screen.ViewModel.BeforeLoad = () => screen.ViewModel.Notices.Publish(1);
        Assert.False(screen.Exporter.RunAwaited(Load, 4, NoValue));
        CompleteAndWaitForPost(host, pending.SetResult);

        screen.Exporter.Subscribe(Notices);
        Assert.Empty(screen.Log);
        host.Dispatcher.RunPosted();

        Assert.Equal(["complete 4", "receive 2:1"], screen.Log);
        host.Dispatcher.RunPosted();
        Assert.Equal(2, screen.Log.Count);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_task_that_ends_inside_the_call_that_ran_it_completes_in_a_later_pass()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Count);
        var pending = new TaskCompletionSource();
        screen.ViewModel.Loads.Enqueue(pending.Task);
        screen.ViewModel.BeforeLoad = () => screen.ViewModel.Count.Set(2);

        // The sink ends the task as it receives the method's change, in the drain of the call that ran it.
        screen.Sink.OnReceive = () => pending.TrySetResult();
        var over = screen.Exporter.RunAwaited(Load, 6, NoValue);

        Assert.False(over);
        Assert.Equal(["receive 0:1", "receive 0:2"], screen.Log);
        Assert.True(SpinWait.SpinUntil(() => host.Dispatcher.PostedCount > 0, TimeSpan.FromSeconds(10)));
        host.Dispatcher.RunPosted();
        Assert.Equal(["receive 0:1", "receive 0:2", "complete 6"], screen.Log);
    }

    [Fact]
    public void A_completion_observed_while_another_native_call_pumps_the_run_loop_waits_for_that_call_to_end()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 4, NoValue);
        CompleteAndWaitForPost(host, pending.SetResult);
        var sentInside = -1;
        screen.ViewModel.AfterIncrement = () =>
        {
            host.Dispatcher.RunPosted();
            sentInside = screen.Log.Count;
        };

        // A method that pumps the run loop, as a modal dialog would, inside a call from the native side.
        screen.Exporter.Run(Increment, NoValue);

        Assert.Equal(0, sentInside);
        host.Dispatcher.RunPosted();
        Assert.Equal(["complete 4"], screen.Log);
    }

    [Theory]
    [InlineData("the exporter is disposed")]
    [InlineData("the owner is disposed")]
    public void A_close_before_the_task_ends_sends_no_completion_and_the_failure_is_still_reported(string close)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host, owned: close == "the owner is disposed");
        var pending = screen.ViewModel.Pending();
        Assert.False(screen.Exporter.RunAwaited(Load, 5, NoValue));

        if (screen.Owner is { } owner)
            owner.Dispose();
        else
            screen.Exporter.Dispose();
        var broken = new InvalidOperationException("Broken after the close.");
        CompleteAndWaitForPost(host, () => pending.SetException(broken));
        host.Dispatcher.RunPosted();

        Assert.Same(broken, Assert.Single(host.Failures.Failures));
        Assert.Equal(["failure"], screen.Log);
    }

    [Fact]
    public void A_cancellation_after_the_close_is_not_reported_and_sends_no_completion()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var pending = new TaskCompletionSource();
        screen.ViewModel.RefreshTask = token =>
        {
            token.Register(() => pending.TrySetCanceled(token));
            return pending.Task;
        };
        Assert.False(screen.Exporter.RunAwaited(Refresh, 5, NoValue));

        CompleteAndWaitForPost(host, screen.Exporter.Dispose);
        host.Dispatcher.RunPosted();

        Assert.Empty(screen.Log);
        Assert.Empty(host.Failures.Failures);
    }

    // The native close can run a member, as the screen goes. Its call completes later, but the close has begun: no
    // completion is sent, and the method keeps nothing of the screen.
    [Fact]
    public void A_method_run_awaited_after_the_close_began_returns_false_sends_no_completion_and_keeps_nothing()
    {
        using var host = new LoopHarness();
        var pending = new TaskCompletionSource();
        var log = new List<string>();
        var (over, exporter) = RunAwaitedAsTheCloseBegins(host, pending.Task, log);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(over);
        Assert.False(exporter.IsAlive, "The closed screen's exporter is still reachable.");
        CompleteAndWaitForPost(host, pending.SetResult);
        host.Dispatcher.RunPosted();
        Assert.Empty(log);
    }

    // A method still running after its screen closed holds the loop, the screen's token source and the exporter's
    // route, which the close emptied: not the exporter, its sink or its view model.
    [Theory]
    [InlineData(Load)]
    [InlineData(Refresh)]
    public void A_method_run_awaited_and_still_running_keeps_nothing_of_its_closed_screen_alive(int member)
    {
        using var host = new LoopHarness();
        var pending = new TaskCompletionSource();
        var (exporter, sink, viewModel) = RunAwaitedAndClose(host, member, pending.Task);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(exporter.IsAlive, "The closed screen's exporter is still reachable.");
        Assert.False(sink.IsAlive, "The closed screen's sink is still reachable.");
        Assert.False(viewModel.IsAlive, "The closed screen's view model is still reachable.");
        var broken = new InvalidOperationException("Broken after the close.");
        CompleteAndWaitForPost(host, () => pending.SetException(broken));
        host.Dispatcher.RunPosted();
        Assert.Same(broken, Assert.Single(host.Failures.Failures));
    }

    // A standalone exporter is disposed at once, even inside a native call. A method run awaited that disposes it and
    // returns a task still running: the call says the task is running, but the screen has closed, so no completion
    // follows. The task's end raises no fault, and its outcome is reported as for a plain run after the close.
    [Theory]
    [InlineData("succeeds")]
    [InlineData("fails")]
    [InlineData("is cancelled by the screen's token")]
    public void A_method_that_disposes_its_standalone_exporter_and_returns_a_running_task_returns_false_and_sends_no_completion(
        string outcome)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Count);
        var pending = new TaskCompletionSource();
        var screenToken = CancellationToken.None;
        screen.ViewModel.RefreshTask = token =>
        {
            screenToken = token;
            screen.Exporter.Dispose();
            return pending.Task;
        };

        Assert.False(screen.Exporter.RunAwaited(Refresh, 5, NoValue));
        var broken = new InvalidOperationException("Broken after the close.");
        Action end = outcome switch
        {
            "succeeds" => pending.SetResult,
            "fails" => () => pending.SetException(broken),
            _ => () => pending.SetCanceled(screenToken),
        };
        CompleteAndWaitForPost(host, end);
        host.Dispatcher.RunPosted();

        Assert.Empty(host.Sink.Faults);
        if (outcome == "fails")
        {
            Assert.Same(broken, Assert.Single(host.Failures.Failures));
            Assert.Equal(["receive 0:1", "failure"], screen.Log);
        }
        else
        {
            Assert.Empty(host.Failures.Failures);
            Assert.Equal(["receive 0:1"], screen.Log);
        }
    }

    // The same, with the task over when the method returns: the call returns true, and the outcome is reported in it.
    [Theory]
    [InlineData("succeeded")]
    [InlineData("failed")]
    [InlineData("was cancelled by the screen's token")]
    public void A_method_that_disposes_its_standalone_exporter_and_returns_an_ended_task_returns_true(string outcome)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var broken = new InvalidOperationException("Broken before the method returned.");
        screen.ViewModel.RefreshTask = token =>
        {
            screen.Exporter.Dispose();
            return outcome switch
            {
                "succeeded" => Task.CompletedTask,
                "failed" => Task.FromException(broken),
                _ => Task.FromCanceled(token),
            };
        };

        Assert.True(screen.Exporter.RunAwaited(Refresh, 5, NoValue));
        if (outcome == "failed")
            Assert.Same(broken, Assert.Single(host.Failures.Failures));
        else
            Assert.Empty(host.Failures.Failures);

        host.Dispatcher.RunPosted();
        Assert.DoesNotContain(screen.Log, entry => entry.StartsWith("complete", StringComparison.Ordinal));
        Assert.Empty(host.Sink.Faults);
    }

    // The method that disposed its standalone exporter holds what a method run plainly holds, and no route: not the
    // exporter, its sink or its view model.
    [Theory]
    [InlineData(Load)]
    [InlineData(Refresh)]
    public void A_method_that_disposes_its_standalone_exporter_and_is_still_running_keeps_nothing_of_the_screen_alive(
        int member)
    {
        using var host = new LoopHarness();
        var pending = new TaskCompletionSource();
        var (exporter, sink, viewModel) = RunAwaitedThatDisposesItsExporter(host, member, pending.Task);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(exporter.IsAlive, "The disposed exporter is still reachable.");
        Assert.False(sink.IsAlive, "The disposed exporter's sink is still reachable.");
        Assert.False(viewModel.IsAlive, "The disposed exporter's view model is still reachable.");
        var broken = new InvalidOperationException("Broken after the close.");
        CompleteAndWaitForPost(host, () => pending.SetException(broken));
        host.Dispatcher.RunPosted();
        Assert.Same(broken, Assert.Single(host.Failures.Failures));
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("disposed")]
    [InlineData("stopped")]
    [InlineData("faulted")]
    public void A_task_that_ends_after_the_loop_has_ended_sends_no_completion(string how)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 5, NoValue);
        switch (how)
        {
            case "disposed":
                host.Dispose();
                break;
            case "stopped":
                host.StopOnAWorker();
                break;
            default:
                host.Loop.RaiseFault(new InvalidOperationException("A fault."));
                break;
        }

        OtherThread.Run(pending.SetResult);
        host.Dispatcher.RunPosted();

        Assert.Empty(screen.Log);
    }

    [Fact]
    public void A_loop_that_ends_between_the_end_of_the_task_and_its_pass_sends_no_completion()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 5, NoValue);
        CompleteAndWaitForPost(host, pending.SetResult);

        host.StopOnAWorker();
        host.Dispatcher.RunPosted();

        Assert.Empty(screen.Log);
    }

    [Theory]
    [InlineData("the failure's report")]
    [InlineData("the delivery")]
    public void A_close_that_the_pass_begins_before_the_completion_suppresses_it(string where)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host, owned: true);
        screen.Exporter.Subscribe(Count);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 5, NoValue);
        var closed = false;
        screen.CloseScreen = () => closed = true;
        if (where == "the failure's report")
        {
            host.Failures.Reporting = _ => screen.Owner!.Dispose();
            CompleteAndWaitForPost(host, () => pending.SetException(new InvalidOperationException("Broken later.")));
        }
        else
        {
            CompleteAndWaitForPost(host, pending.SetResult);

            // Queued behind the report, so the report's pass delivers it. An observer of the app's own, outside any
            // native call, closes the screen as it is delivered.
            screen.ViewModel.Count.Subscribe(new RecordingObserver<int>(then: value =>
            {
                if (value == 9)
                    screen.Owner!.Dispose();
            }));
            screen.ViewModel.Count.Set(9);
        }

        host.Dispatcher.RunNext();

        Assert.True(closed);
        Assert.DoesNotContain("complete 5", screen.Log);
        host.Dispatcher.RunPosted();
        Assert.DoesNotContain("complete 5", screen.Log);
    }

    [Fact]
    public void A_loop_that_stops_during_the_delivery_of_the_pass_sends_no_completion()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Count);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 5, NoValue);
        CompleteAndWaitForPost(host, pending.SetResult);
        screen.ViewModel.Count.Set(9);
        screen.Sink.OnReceive = host.StopOnAWorker;

        host.Dispatcher.RunNext();

        Assert.Equal(["receive 0:1", "receive 0:9"], screen.Log);
        Assert.False(host.Loop.TakesWork);
    }

    [Theory]
    [InlineData("awaited")]
    [InlineData("plain")]
    public void A_call_the_screen_makes_from_inside_a_method_keeps_its_own_id_and_the_outer_call_keeps_its_own(string outer)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var nested = screen.ViewModel.Pending();
        var nestedPlain = screen.ViewModel.Pending();
        var outerTask = new TaskCompletionSource();
        bool? nestedOver = null;
        screen.ViewModel.NestTask = () =>
        {
            // Inside the outer method, before it returns its task: an awaited call, then a plain one.
            nestedOver = screen.Exporter.RunAwaited(Load, 2, NoValue);
            screen.Exporter.Run(Load, NoValue);
            return outerTask.Task;
        };

        bool? outerOver = null;
        if (outer == "awaited")
            outerOver = screen.Exporter.RunAwaited(Nest, 1, NoValue);
        else
            screen.Exporter.Run(Nest, NoValue);

        Assert.False(nestedOver);
        Assert.Equal(outer == "awaited" ? false : null, outerOver);
        CompleteAndWaitForPost(host, nestedPlain.SetResult);
        CompleteAndWaitForPost(host, outerTask.SetResult);
        CompleteAndWaitForPost(host, nested.SetResult);
        host.Dispatcher.RunPosted();

        string[] completions = outer == "awaited" ? ["complete 1", "complete 2"] : ["complete 2"];
        Assert.Equal(completions, screen.Log);
    }

    [Fact]
    public void A_method_that_returns_nothing_returns_true_though_a_call_it_let_the_screen_make_completes_later()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var nested = screen.ViewModel.Pending();
        bool? nestedOver = null;
        screen.ViewModel.AfterIncrement = () => nestedOver = screen.Exporter.RunAwaited(Load, 2, NoValue);

        Assert.True(screen.Exporter.RunAwaited(Increment, 1, NoValue));

        Assert.False(nestedOver);
        CompleteAndWaitForPost(host, nested.SetResult);
        host.Dispatcher.RunPosted();
        Assert.Equal(["complete 2"], screen.Log);
    }

    [Fact]
    public void A_sink_that_throws_as_it_is_told_of_a_completion_is_a_fault()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 5, NoValue);
        var thrown = new InvalidOperationException("The connection is gone.");
        screen.Sink.OnComplete = () => throw thrown;

        CompleteAndWaitForPost(host, pending.SetResult);
        host.Dispatcher.RunPosted();

        Assert.Same(thrown, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void The_sink_is_told_of_a_completion_inside_a_native_call_and_may_call_in()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Count);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 5, NoValue);
        var insideACall = false;
        screen.Sink.OnComplete = () =>
        {
            insideACall = host.Loop.InNativeCall;
            screen.Exporter.Run(Increment, NoValue);
        };

        CompleteAndWaitForPost(host, pending.SetResult);
        host.Dispatcher.RunPosted();

        Assert.True(insideACall);
        Assert.Equal(["receive 0:1", "complete 5", "receive 0:2"], screen.Log);
        Assert.Empty(host.Sink.Faults);
    }

    // The check of the edit made in the pass's drain runs before the completion, so it does not compare the 7 delivered
    // with the 8 that the edit made in the completion has not delivered yet.
    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void An_edit_made_in_the_completion_after_an_edit_in_the_same_pass_is_delivered_and_is_not_a_fault()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Value);
        screen.Exporter.Subscribe(Count);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 5, NoValue);
        CompleteAndWaitForPost(host, pending.SetResult);

        // Queued behind the report, so the report's pass delivers it, and the screen edits as it is told.
        screen.ViewModel.Count.Set(2);
        screen.Sink.OnReceive = () =>
        {
            screen.Sink.OnReceive = null;
            screen.Exporter.Run(EditValue, IntBytes(7));
        };
        screen.Sink.OnComplete = () => screen.Exporter.Run(EditValue, IntBytes(8));
        host.Dispatcher.RunPosted();

        Assert.Equal(
            ["receive 1:0", "receive 0:1", "receive 0:2", "receive 1:7", "complete 5", "receive 1:8"], screen.Log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void An_edit_that_has_not_settled_when_its_pass_completes_a_call_is_a_fault_and_the_completion_is_not_sent()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Draft);
        screen.Exporter.Subscribe(Count);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 5, NoValue);
        CompleteAndWaitForPost(host, pending.SetResult);

        // As above, with an edit that delivers nothing.
        screen.ViewModel.Count.Set(2);
        screen.Sink.OnReceive = () =>
        {
            screen.Sink.OnReceive = null;
            screen.Exporter.Run(EditDraft, IntBytes(7));
        };
        host.Dispatcher.RunPosted();

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith("The edit of stream 3 of AwaitedViewModel returned before its value settled", fault.Message);
        Assert.Equal(["receive 3:0", "receive 0:1", "receive 0:2"], screen.Log);
    }

    // The edit made in the completion has a check of its own, which the turn the loop then posts runs, after that edit's
    // delivery. Here the edit never settles, so its check is a fault.
    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void An_edit_made_in_the_completion_after_an_edit_in_the_same_pass_is_checked_after_its_own_delivery()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Value);
        screen.Exporter.Subscribe(Draft);
        screen.Exporter.Subscribe(Count);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 5, NoValue);
        CompleteAndWaitForPost(host, pending.SetResult);

        // Queued behind the report, so the report's pass delivers it. The screen edits Value as it is told, and Draft,
        // which delivers nothing, inside the completion.
        screen.ViewModel.Count.Set(2);
        screen.Sink.OnReceive = () =>
        {
            screen.Sink.OnReceive = null;
            screen.Exporter.Run(EditValue, IntBytes(7));
        };
        screen.Sink.OnComplete = () => screen.Exporter.Run(EditDraft, IntBytes(7));
        host.Dispatcher.RunNext();

        Assert.Equal(
            ["receive 1:0", "receive 3:0", "receive 0:1", "receive 0:2", "receive 1:7", "complete 5"], screen.Log);
        Assert.Empty(host.Sink.Faults);

        host.Dispatcher.RunPosted();

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith("The edit of stream 3 of AwaitedViewModel returned before its value settled", fault.Message);
    }

    // The identity check of the edit made in the pass's drain also runs before the completion. The object the screen
    // subscribes to and edits inside the completion is checked after its own delivery, against the subscription then.
    [Fact]
    public void An_object_subscribed_and_edited_in_the_completion_is_checked_apart_from_the_one_edited_in_the_pass()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Value);
        screen.Exporter.Subscribe(Count);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 5, NoValue);
        CompleteAndWaitForPost(host, pending.SetResult);

        // Queued behind the report, so the report's pass delivers it. The screen edits Value as it is told. Inside the
        // completion it subscribes to a new Value, and edits that.
        screen.ViewModel.Count.Set(2);
        screen.Sink.OnReceive = () =>
        {
            screen.Sink.OnReceive = null;
            screen.Exporter.Run(EditValue, IntBytes(7));
        };
        screen.Sink.OnComplete = () =>
        {
            screen.Exporter.Unsubscribe(Value);
            screen.ViewModel.Value = new(3);
            screen.Exporter.Subscribe(Value);
            screen.Exporter.Run(EditValue, IntBytes(8));
        };
        host.Dispatcher.RunPosted();

        Assert.Equal(
            ["receive 1:0", "receive 0:1", "receive 0:2", "receive 1:7", "complete 5", "receive 1:3", "receive 1:8"],
            screen.Log);
        Assert.Empty(host.Sink.Faults);
    }

    // A check that ends the loop, as the editable's Current can, leaves the completion of its pass unsent, as a check
    // that faults does.
    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void A_loop_that_ends_in_the_check_of_an_edit_in_the_pass_that_completes_a_call_sends_no_completion()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Draft);
        screen.Exporter.Subscribe(Count);
        var pending = screen.ViewModel.Pending();
        screen.Exporter.RunAwaited(Load, 5, NoValue);
        CompleteAndWaitForPost(host, pending.SetResult);

        // As in the test of a fault, with a check whose read of Current disposes the loop.
        screen.ViewModel.Count.Set(2);
        screen.Sink.OnReceive = () =>
        {
            screen.Sink.OnReceive = null;
            screen.Exporter.Run(EditDraft, IntBytes(7));
        };
        screen.ViewModel.Draft.Reading = host.Loop.Dispose;
        host.Dispatcher.RunPosted();

        Assert.Equal(["receive 3:0", "receive 0:1", "receive 0:2"], screen.Log);
        Assert.Empty(host.Sink.Faults);
    }

    // Completing the task can queue its continuation to the thread pool. The wait is for one post more than were
    // queued before the task completed, so work queued earlier, such as a delivery turn, does not end it early.
    private static void CompleteAndWaitForPost(LoopHarness host, Action complete)
    {
        var queued = host.Dispatcher.PostedCount;
        complete();
        Assert.True(SpinWait.SpinUntil(() => host.Dispatcher.PostedCount > queued, TimeSpan.FromSeconds(10)),
            "The exporter did not post the completed task's outcome.");
    }

    // Opens a screen, runs the member awaited, whose method returns the task, and closes the screen. Only weak
    // references to its exporter, sink and view model are left.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Exporter, WeakReference Sink, WeakReference ViewModel) RunAwaitedAndClose(
        LoopHarness host, int member, Task task)
    {
        var screen = new Screen(host);
        screen.ViewModel.Loads.Enqueue(task);
        screen.ViewModel.RefreshTask = _ => task;
        Assert.False(screen.Exporter.RunAwaited(member, 5, NoValue));
        screen.Exporter.Dispose();
        return (new WeakReference(screen.Exporter), new WeakReference(screen.Sink), new WeakReference(screen.ViewModel));
    }

    // Opens a standalone screen and runs the member awaited, whose method disposes the exporter and returns the task.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Exporter, WeakReference Sink, WeakReference ViewModel) RunAwaitedThatDisposesItsExporter(
        LoopHarness host, int member, Task task)
    {
        var screen = new Screen(host);
        screen.ViewModel.Loads.Enqueue(task);
        screen.ViewModel.BeforeLoad = screen.Exporter.Dispose;
        screen.ViewModel.RefreshTask = _ =>
        {
            screen.Exporter.Dispose();
            return task;
        };
        Assert.False(screen.Exporter.RunAwaited(member, 5, NoValue));
        return (new WeakReference(screen.Exporter), new WeakReference(screen.Sink), new WeakReference(screen.ViewModel));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (bool Over, WeakReference Exporter) RunAwaitedAsTheCloseBegins(
        LoopHarness host, Task task, List<string> log)
    {
        var screen = new Screen(host, owned: true, log);
        screen.ViewModel.Loads.Enqueue(task);
        var over = true;
        screen.CloseScreen = () => over = screen.Exporter.RunAwaited(Load, 5, NoValue);
        screen.Owner!.Dispose();
        return (over, new WeakReference(screen.Exporter));
    }

    private static byte[] IntBytes(int value) =>
        new OahuWriter().WriteMessage(value, static (writer, value) => writer.WriteInt(value)).ToArray();

    private sealed class Screen
    {
        public Screen(LoopHarness host, bool owned = false, List<string>? log = null)
        {
            Exporter = new AwaitedExporter(ViewModel);
            log ??= [];
            Log = log;
            Sink = new LoggingSink(log);

            // The log only: a test that collects the screen finds nothing of it held by the harness.
            host.Failures.Reporting = LogFailures(log);
            if (owned)
                Owner = Exporter.CreateOwnedScreen(Sink, _ => CloseScreen?.Invoke());
            else
                Exporter.Connect(Sink);
        }

        public List<string> Log { get; }

        public ViewModel ViewModel { get; } = new();

        public LoggingSink Sink { get; }

        public AwaitedExporter Exporter { get; }

        public OahuScreen<LoggingSink>? Owner { get; }

        public Action? CloseScreen { get; set; }

        // Made apart from the constructor, whose closures hold the screen.
        private static Action<Exception> LogFailures(List<string> log) => _ => log.Add("failure");
    }

    private sealed class ViewModel
    {
        public StateSource<int> Count { get; } = new(1);

        public EditableSource<int> Value { get; set; } = new(0);

        // Holds what is published before its first observer, and releases it in a later pass.
        public EventSource<int> Notices { get; } = new(hold: 4);

        public UnsettledEditable Draft { get; } = new();

        public Exception Broken { get; } = new InvalidOperationException("The method broke.");

        // The task of each call of Load, in order.
        public Queue<Task> Loads { get; } = [];

        public Action? BeforeLoad { get; set; }

        public Action? AfterIncrement { get; set; }

        public Action? Released { get; set; }

        public Func<CancellationToken, Task>? RefreshTask { get; set; }

        public Func<int, CancellationToken, Task>? FetchTask { get; set; }

        // Runs inside the reader of Fetch's argument: value code.
        public Action? Reading { get; set; }

        public Func<Task>? NestTask { get; set; }

        // The task the next call of Load returns, still running.
        public TaskCompletionSource Pending()
        {
            var pending = new TaskCompletionSource();
            Loads.Enqueue(pending.Task);
            return pending;
        }

        public void Increment()
        {
            Count.Set(Count.Current + 1);
            AfterIncrement?.Invoke();
        }

        public Task Load()
        {
            BeforeLoad?.Invoke();
            return Loads.Dequeue();
        }

        public Task Refresh(CancellationToken cancellation) => RefreshTask!(cancellation);

        public Task Fetch(int value, CancellationToken cancellation) => FetchTask!(value, cancellation);

        public int Read(ref OahuReader reader)
        {
            Reading?.Invoke();
            return reader.ReadInt();
        }

        public void Throw() => throw Broken;

        public Task Nest() => NestTask!();

        public Task NoTask() => null!;

        public void Release() => Released!();
    }

    private sealed class AwaitedExporter(ViewModel viewModel) : OahuExporter("AwaitedViewModel", Hash)
    {
        protected override IDisposable? OpenStream(int stream) => stream switch
        {
            Count => Forward(stream, viewModel.Count, static (writer, value) => writer.WriteInt(value)),
            Value => Forward(stream, viewModel.Value, static (writer, value) => writer.WriteInt(value)),
            Notices => Forward(stream, viewModel.Notices, static (writer, value) => writer.WriteInt(value)),
            Draft => Forward(stream, viewModel.Draft, static (writer, value) => writer.WriteInt(value)),
            _ => null,
        };

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            switch (member)
            {
                case Increment:
                    Call(argument, viewModel.Increment);
                    break;
                case Load:
                    CallTask(argument, viewModel.Load);
                    break;
                case Refresh:
                    CallTask(argument, viewModel.Refresh);
                    break;
                case Throws:
                    Call(argument, viewModel.Throw);
                    break;
                case EditValue:
                    CallEdit(argument, static (ref OahuReader reader) => reader.ReadInt(), Value, viewModel.Value);
                    break;
                case Nest:
                    CallTask(argument, viewModel.Nest);
                    break;
                case NullTask:
                    CallTask(argument, viewModel.NoTask);
                    break;
                case Release:
                    Call(argument, viewModel.Release);
                    break;
                case Fetch:
                    CallTask(argument, viewModel.Read, viewModel.Fetch);
                    break;
                case EditDraft:
                    CallEdit(argument, static (ref OahuReader reader) => reader.ReadInt(), Draft, viewModel.Draft);
                    break;
                default:
                    break;
            }
        }
    }

    // An editable that is not Oahu's own. An edit changes its value and delivers nothing, so it never settles.
    private sealed class UnsettledEditable : IOahuEditable<int>
    {
        private int _current;

        // Runs as Current is read.
        public Action? Reading { get; set; }

        public int Current
        {
            get
            {
                Reading?.Invoke();
                return _current;
            }
        }

        public void Edit(int value) => _current = value;

        public IDisposable Subscribe(IObserver<int> observer)
        {
            observer.OnNext(_current);
            return new Nothing();
        }

        private sealed class Nothing : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    // Logs each message as "receive stream:value" and each completion as "complete id", in the order they come.
    private sealed class LoggingSink(List<string> log) : IOahuSink, IOahuScreenProvider<LoggingSink>
    {
        public Action? OnReceive { get; set; }

        public Action? OnComplete { get; set; }

        public ulong ContractHash => Hash;

        LoggingSink IOahuScreenProvider<LoggingSink>.CreateScreen(OahuExporter exporter)
        {
            exporter.Connect(this);
            return this;
        }

        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
            log.Add($"receive {stream}:{new OahuReader(message).ReadInt()}");
            OnReceive?.Invoke();
        }

        public void Complete(long call)
        {
            log.Add($"complete {call}");
            OnComplete?.Invoke();
        }
    }
}

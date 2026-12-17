using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Sources;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

/// <summary>
/// The cancel of a call the screen ran awaited: the token of the call's own that a method that takes one is given, what
/// cancels it and what does not, what its callbacks throw, the close that cancels what is left, and what a method still
/// running keeps.
/// </summary>
public sealed partial class ExporterAwaitedRunTests
{
    private const string OffThread =
        "An exporter was used on a thread other than its loop's. An exporter is used on the UI thread only.";

    private const string InValueCode =
        "An exporter was used while Oahu was running code that reads or writes a value. That code only reads: it " +
        "must not use Oahu, and must not run a nested run loop.";

    [Theory]
    [InlineData(Refresh)]
    [InlineData(Fetch)]
    public void A_cancel_cancels_the_token_of_a_waiting_call_whose_method_then_ends_cancelled_unreported_and_completes(
        int member)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Count);
        var token = CancellationToken.None;
        var pending = new TaskCompletionSource();
        Func<CancellationToken, Task> method = given =>
        {
            token = given;
            given.Register(() =>
            {
                // The method's last segment, as its token is cancelled: a change, then the end of its task.
                screen.ViewModel.Count.Set(9);
                pending.TrySetCanceled(given);
            });
            return pending.Task;
        };
        screen.ViewModel.RefreshTask = method;
        screen.ViewModel.FetchTask = (_, given) => method(given);

        Assert.False(screen.Exporter.RunAwaited(member, 7, member == Fetch ? IntBytes(3) : NoValue));
        Assert.False(token.IsCancellationRequested);
        CompleteAndWaitForPost(host, () => screen.Exporter.Cancel(7));

        // The change is delivered before the cancel returns, and the completion follows in the pass that observes the
        // end of the task.
        Assert.True(token.IsCancellationRequested);
        Assert.Equal(["receive 0:1", "receive 0:9"], screen.Log);
        host.Dispatcher.RunPosted();
        Assert.Equal(["receive 0:1", "receive 0:9", "complete 7"], screen.Log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_cancel_does_not_end_the_wait_and_a_method_that_ignores_its_token_completes_when_its_task_ends()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (tokens, tasks) = Waiting(screen.ViewModel);
        Assert.False(screen.Exporter.RunAwaited(Refresh, 7, NoValue));

        screen.Exporter.Cancel(7);
        host.Dispatcher.RunPosted();

        Assert.True(Assert.Single(tokens).IsCancellationRequested);
        Assert.Empty(screen.Log);
        CompleteAndWaitForPost(host, tasks[0].SetResult);
        host.Dispatcher.RunPosted();
        Assert.Equal(["complete 7"], screen.Log);
        Assert.Empty(host.Failures.Failures);
    }

    // A method that ignores the cancel and fails later is still reported: only a cancellation is expected.
    [Fact]
    public void A_method_that_fails_after_its_call_was_cancelled_is_reported_and_completes()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (_, tasks) = Waiting(screen.ViewModel);
        screen.Exporter.RunAwaited(Refresh, 7, NoValue);
        screen.Exporter.Cancel(7);
        var broken = new InvalidOperationException("Broken after the cancel.");

        CompleteAndWaitForPost(host, () => tasks[0].SetException(broken));
        host.Dispatcher.RunPosted();

        Assert.Same(broken, Assert.Single(host.Failures.Failures));
        Assert.Equal(["failure", "complete 7"], screen.Log);
    }

    [Fact]
    public void Cancelling_one_of_two_waiting_calls_of_a_member_leaves_the_others_token_alone()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (tokens, tasks) = Waiting(screen.ViewModel, endsWhenCancelled: true);
        Assert.False(screen.Exporter.RunAwaited(Refresh, 1, NoValue));
        Assert.False(screen.Exporter.RunAwaited(Refresh, 2, NoValue));

        CompleteAndWaitForPost(host, () => screen.Exporter.Cancel(2));
        host.Dispatcher.RunPosted();

        Assert.False(tokens[0].IsCancellationRequested);
        Assert.True(tokens[1].IsCancellationRequested);
        Assert.Equal(["complete 2"], screen.Log);
        CompleteAndWaitForPost(host, tasks[0].SetResult);
        host.Dispatcher.RunPosted();
        Assert.Equal(["complete 2", "complete 1"], screen.Log);
        Assert.False(tokens[0].IsCancellationRequested);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void Calls_the_screen_runs_awaited_from_inside_a_method_have_tokens_of_their_own_and_the_outer_keeps_its_own()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (tokens, _) = Waiting(screen.ViewModel);
        var outer = new TaskCompletionSource();
        var outerToken = CancellationToken.None;
        screen.ViewModel.FetchTask = (_, token) =>
        {
            // Inside the outer method, before it returns its task: two awaited calls, then a cancel of the first.
            outerToken = token;
            Assert.False(screen.Exporter.RunAwaited(Refresh, 2, NoValue));
            Assert.False(screen.Exporter.RunAwaited(Refresh, 3, NoValue));
            screen.Exporter.Cancel(2);
            return outer.Task;
        };

        Assert.False(screen.Exporter.RunAwaited(Fetch, 1, IntBytes(0)));

        Assert.Equal([true, false], tokens.Select(token => token.IsCancellationRequested));
        Assert.False(outerToken.IsCancellationRequested);
        screen.Exporter.Cancel(1);
        Assert.True(outerToken.IsCancellationRequested);
        Assert.False(tokens[1].IsCancellationRequested);
        screen.Exporter.Cancel(3);
        Assert.True(tokens[1].IsCancellationRequested);
    }

    // A plain run is given the screen's token, the same at each call, and no id: a cancel with any id leaves it alone.
    // An awaited method that takes no token keeps no id either.
    [Fact]
    public void A_cancel_changes_nothing_for_a_plain_run_or_an_awaited_method_that_takes_no_token()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Count);
        var (tokens, _) = Waiting(screen.ViewModel);
        var load = screen.ViewModel.Pending();
        screen.Exporter.Run(Refresh, NoValue);
        screen.Exporter.Run(Refresh, NoValue);
        Assert.False(screen.Exporter.RunAwaited(Load, 4, NoValue));
        Assert.True(screen.Exporter.RunAwaited(Increment, 5, NoValue));

        foreach (var call in new[] { 0L, 1L, 4L, 5L, -1L, long.MinValue, long.MaxValue })
            screen.Exporter.Cancel(call);

        Assert.Equal(tokens[0], tokens[1]);
        Assert.False(tokens[0].IsCancellationRequested);
        CompleteAndWaitForPost(host, load.SetResult);
        host.Dispatcher.RunPosted();
        Assert.Equal(["receive 0:1", "receive 0:2", "complete 4"], screen.Log);
        screen.Exporter.Dispose();
        Assert.True(tokens[0].IsCancellationRequested);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // The method is given its token before it runs, so a cancel the screen makes while the method's synchronous part
    // runs finds the call. The cancellation the method then lets go, or ends its task with, is expected.
    [Theory]
    [InlineData("throws it")]
    [InlineData("returns a task cancelled by it")]
    public void A_method_cancelled_while_it_runs_that_lets_a_cancellation_go_is_not_reported_and_the_call_returns_true(
        string how)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.ViewModel.RefreshTask = token =>
        {
            screen.Exporter.Cancel(6);
            if (how == "throws it")
                token.ThrowIfCancellationRequested();
            return Task.FromCanceled(token);
        };

        Assert.True(screen.Exporter.RunAwaited(Refresh, 6, NoValue));

        host.Dispatcher.RunPosted();
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(screen.Log);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("throws")]
    [InlineData("returns a task that failed with")]
    public void A_method_that_lets_a_cancellation_of_its_own_go_with_no_cancel_is_reported_as_before(string how)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var cancelled = new OperationCanceledException("The method gave up by itself.");
        screen.ViewModel.RefreshTask = _ => how == "throws" ? throw cancelled : Task.FromException(cancelled);

        Assert.True(screen.Exporter.RunAwaited(Refresh, 6, NoValue));

        Assert.Same(cancelled, Assert.Single(host.Failures.Failures));
    }

    [Theory]
    [InlineData("never given")]
    [InlineData("of a call that completed")]
    [InlineData("of a call whose task had ended when it returned")]
    [InlineData("of a call whose method threw")]
    [InlineData("of a call cancelled already")]
    [InlineData("of a call that was a fault")]
    public void A_cancel_with_an_id_that_names_no_call_that_can_be_cancelled_is_ignored(string id)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var tokens = new List<CancellationToken>();
        var pending = new TaskCompletionSource();
        var registered = 0;
        screen.ViewModel.RefreshTask = token =>
        {
            tokens.Add(token);
            token.Register(() => registered++);
            return id switch
            {
                "of a call whose task had ended when it returned" => Task.CompletedTask,
                "of a call whose method threw" => throw new InvalidOperationException("The method broke."),
                "of a call that was a fault" => null!,
                _ => pending.Task,
            };
        };
        screen.Exporter.RunAwaited(Refresh, 3, NoValue);
        if (id == "of a call that completed")
        {
            CompleteAndWaitForPost(host, pending.SetResult);
            host.Dispatcher.RunPosted();
        }
        else if (id == "of a call cancelled already")
        {
            screen.Exporter.Cancel(3);
        }

        var failures = host.Failures.Failures.Count;
        var faults = host.Sink.Faults.Count;
        var before = registered;
        screen.Exporter.Cancel(id == "never given" ? 4 : 3);
        host.Dispatcher.RunPosted();

        Assert.Equal(before, registered);
        Assert.Equal(id == "of a call cancelled already" ? 1 : 0, registered);
        Assert.Equal(failures, host.Failures.Failures.Count);
        Assert.Equal(faults, host.Sink.Faults.Count);

        // The close cancels only a call still waiting: one that can no longer be cancelled has left the table.
        screen.Exporter.Dispose();
        Assert.Equal(id is "never given" or "of a call cancelled already" ? 1 : 0, registered);
    }

    // The close cancels the screen's token first, then each call's, in the order of their ids, whatever order they
    // were run in. Nothing completes, and the cancellations the tasks then end with are not reported.
    [Theory]
    [InlineData("the exporter is disposed")]
    [InlineData("the owner is disposed")]
    public void A_close_cancels_the_token_of_each_waiting_call_after_the_screens_in_the_order_of_their_ids(string close)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host, owned: close == "the owner is disposed");
        var (tokens, _) = Waiting(screen.ViewModel, endsWhenCancelled: true);
        screen.Exporter.RunAwaited(Refresh, 9, NoValue);
        screen.Exporter.RunAwaited(Refresh, 3, NoValue);
        screen.Exporter.Run(Refresh, NoValue);
        screen.Exporter.RunAwaited(Refresh, 5, NoValue);
        var order = new List<string>();
        string[] names = ["call 9", "call 3", "screen", "call 5"];
        for (var i = 0; i < tokens.Count; i++)
        {
            var name = names[i];
            tokens[i].Register(() => order.Add(name));
        }

        if (screen.Owner is { } owner)
            owner.Dispose();
        else
            screen.Exporter.Dispose();
        Assert.True(SpinWait.SpinUntil(() => host.Dispatcher.PostedCount >= 4, TimeSpan.FromSeconds(10)));
        host.Dispatcher.RunPosted();

        Assert.Equal(["screen", "call 3", "call 5", "call 9"], order);
        Assert.Empty(screen.Log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);

        // After the close, an id is ignored as any that names no call.
        screen.Exporter.Cancel(9);
        Assert.Equal(4, order.Count);
        Assert.Empty(host.Sink.Faults);
    }

    // The close runs on the loop's thread, which has a synchronization context of its platform's. A task that the
    // close's cancel ends there has its end posted before the close returns, so the next pass runs it, and nothing is
    // left posted.
    [Fact]
    public void A_task_that_the_close_cancels_has_its_end_posted_before_the_close_returns()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (_, tasks) = Waiting(screen.ViewModel, endsWhenCancelled: true);
        Assert.False(screen.Exporter.RunAwaited(Refresh, 5, NoValue));
        host.Dispatcher.RunPosted();
        var posting = new PostingThreads(host.Dispatcher);

        UIThreadContext.Run(screen.Exporter.Dispose);

        Assert.True(tasks[0].Task.IsCanceled);
        Assert.Equal([Environment.CurrentManagedThreadId], posting.Threads);
        host.Dispatcher.RunPosted();
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(screen.Log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // The native close can run a member, as the screen goes, after the close began. Its token is cancelled by the end
    // of that close, as the screen's is.
    [Fact]
    public void A_call_run_awaited_as_the_screen_closes_has_its_token_cancelled_by_the_end_of_the_close()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host, owned: true);
        var (tokens, _) = Waiting(screen.ViewModel);
        bool? cancelledInside = null;
        screen.CloseScreen = () =>
        {
            screen.Exporter.RunAwaited(Refresh, 5, NoValue);
            cancelledInside = tokens[0].IsCancellationRequested;
        };

        screen.Owner!.Dispose();

        Assert.False(cancelledInside);
        Assert.True(Assert.Single(tokens).IsCancellationRequested);
    }

    // A standalone exporter is disposed at once, even inside the method: the call's token is cancelled then, since the
    // method was given it before it ran.
    [Fact]
    public void A_method_that_disposes_its_standalone_exporter_finds_its_own_token_cancelled()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        bool? cancelled = null;
        var pending = new TaskCompletionSource();
        screen.ViewModel.RefreshTask = token =>
        {
            screen.Exporter.Dispose();
            cancelled = token.IsCancellationRequested;
            return pending.Task;
        };

        Assert.False(screen.Exporter.RunAwaited(Refresh, 5, NoValue));

        Assert.True(cancelled);
        screen.Exporter.Cancel(5);
        CompleteAndWaitForPost(host, pending.SetCanceled);
        host.Dispatcher.RunPosted();
        Assert.Empty(screen.Log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("stopped")]
    [InlineData("faulted")]
    public void A_cancel_after_the_loop_has_ended_does_nothing_and_the_close_still_cancels_the_token(string how)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (tokens, tasks) = Waiting(screen.ViewModel);
        screen.Exporter.RunAwaited(Refresh, 5, NoValue);
        if (how == "stopped")
            host.StopOnAWorker();
        else
            host.Loop.RaiseFault(new InvalidOperationException("A fault."));
        var faults = host.Sink.Faults.Count;

        screen.Exporter.Cancel(5);
        Assert.False(tokens[0].IsCancellationRequested);

        // The task's end is not observed, so the call stays in the table until the close.
        OtherThread.Run(tasks[0].SetResult);
        host.Dispatcher.RunPosted();
        screen.Exporter.Dispose();
        Assert.True(tokens[0].IsCancellationRequested);
        Assert.Equal(faults, host.Sink.Faults.Count);
        Assert.Empty(screen.Log);
    }

    // Once the pass that observes the end of the task has begun, the call can no longer be cancelled: a cancel made as
    // its failure is reported, or as the sink is told of its completion, finds nothing.
    [Theory]
    [InlineData("its failure is reported")]
    [InlineData("its completion is sent")]
    public void A_cancel_made_as_the_end_of_the_call_is_observed_finds_nothing(string when)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (tokens, tasks) = Waiting(screen.ViewModel);
        screen.Exporter.RunAwaited(Refresh, 5, NoValue);
        if (when == "its failure is reported")
            host.Failures.Reporting = _ => screen.Exporter.Cancel(5);
        else
            screen.Sink.OnComplete = () => screen.Exporter.Cancel(5);

        CompleteAndWaitForPost(host, () => tasks[0].SetException(new InvalidOperationException("Broken later.")));
        host.Dispatcher.RunPosted();

        Assert.False(tokens[0].IsCancellationRequested);
        Assert.Single(host.Failures.Failures);
        Assert.Contains("complete 5", screen.Log);
    }

    // A call whose method threw, or whose task had failed when it returned, can no longer be cancelled before the run
    // reports the failure, so a cancel made as it is reported finds nothing.
    [Theory]
    [InlineData("threw")]
    [InlineData("returned a failed task")]
    public void A_cancel_made_as_the_run_reports_its_methods_failure_finds_nothing(string method)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var token = CancellationToken.None;
        var broken = new InvalidOperationException("The method broke.");
        screen.ViewModel.RefreshTask = given =>
        {
            token = given;
            return method == "threw" ? throw broken : Task.FromException(broken);
        };
        host.Failures.Reporting = _ => screen.Exporter.Cancel(5);

        Assert.True(screen.Exporter.RunAwaited(Refresh, 5, NoValue));

        Assert.False(token.IsCancellationRequested);
        Assert.Same(broken, Assert.Single(host.Failures.Failures));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_callback_on_a_calls_token_that_throws_is_a_failure_reported_on_the_UI_thread_before_the_cancel_returns()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (tokens, _) = Waiting(screen.ViewModel);
        screen.Exporter.RunAwaited(Refresh, 5, NoValue);
        var broke = new InvalidOperationException("A callback broke.");
        tokens[0].Register(() => throw broke);

        screen.Exporter.Cancel(5);

        Assert.Same(broke, Assert.Single(host.Failures.Failures));
        Assert.Equal(Environment.CurrentManagedThreadId, host.Failures.ThreadOf(broke));
        host.Dispatcher.RunPosted();
        Assert.Single(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
        Assert.False(host.Loop.IsFaulted);
    }

    // As for the screen's token: every callback runs, each failure is reported on its own in the order they threw,
    // and a cancellation a callback throws is expected.
    [Fact]
    public void What_the_callbacks_on_a_calls_token_throw_are_failures_one_for_each_and_a_cancellation_is_not_reported()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (tokens, _) = Waiting(screen.ViewModel);
        screen.Exporter.RunAwaited(Refresh, 5, NoValue);
        var token = tokens[0];
        var ran = new List<string>();
        var first = new InvalidOperationException("A callback broke.");
        var third = new ObjectDisposedException("What another callback used.");
        token.Register(() =>
        {
            ran.Add("first");
            throw first;
        });
        token.Register(() => throw new OperationCanceledException(token));
        token.Register(() => ran.Add("second"));
        token.Register(() =>
        {
            ran.Add("third");
            throw third;
        });

        screen.Exporter.Cancel(5);

        Assert.Equal(["third", "second", "first"], ran);
        Assert.Equal([third, first], host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // The close reports what a call's callbacks throw as it reports the screen's: a standalone exporter at once, each
    // as thrown, and an owner with its other cleanup failures, together.
    [Theory]
    [InlineData("the exporter is disposed")]
    [InlineData("the owner is disposed")]
    public void What_a_calls_callbacks_throw_as_the_screen_closes_is_reported_as_for_the_screens_token(string close)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host, owned: close == "the owner is disposed");
        var (tokens, _) = Waiting(screen.ViewModel);
        screen.Exporter.Run(Refresh, NoValue);
        screen.Exporter.RunAwaited(Refresh, 5, NoValue);
        var onScreen = new InvalidOperationException("A callback on the screen's token broke.");
        var onCall = new InvalidOperationException("A callback on the call's token broke.");
        tokens[0].Register(() => throw onScreen);
        tokens[1].Register(() => throw onCall);
        tokens[1].Register(() => throw new OperationCanceledException(tokens[1]));

        if (screen.Owner is { } owner)
            owner.Dispose();
        else
            screen.Exporter.Dispose();

        if (close == "the owner is disposed")
        {
            var together = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
            Assert.Equal<Exception>([onScreen, onCall], together.InnerExceptions);
        }
        else
        {
            Assert.Equal<Exception>([onScreen, onCall], host.Failures.Failures);
        }

        Assert.Empty(host.Sink.Faults);
    }

    // The callback disposes the exporter inside the cancel: the close cancels the screen's token and the other calls',
    // and what the cancelled call's other callbacks throw is still reported.
    [Fact]
    public void A_callback_that_disposes_the_standalone_exporter_inside_the_cancel_closes_it_and_the_cancel_goes_on()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Count);
        var (tokens, _) = Waiting(screen.ViewModel, endsWhenCancelled: true);
        screen.Exporter.Run(Refresh, NoValue);
        screen.Exporter.RunAwaited(Refresh, 5, NoValue);
        screen.Exporter.RunAwaited(Refresh, 6, NoValue);
        var broke = new InvalidOperationException("Another callback on the call's token broke.");
        tokens[1].Register(() => throw broke);
        tokens[1].Register(screen.Exporter.Dispose);

        screen.Exporter.Cancel(5);
        host.Dispatcher.RunPosted();

        Assert.All(tokens, token => Assert.True(token.IsCancellationRequested));
        Assert.Same(broke, Assert.Single(host.Failures.Failures));
        Assert.Equal(["receive 0:1", "failure"], screen.Log);
        Assert.Empty(host.Sink.Faults);
        Assert.Equal(0, screen.Exporter.SubscribedCount);
    }

    // The call is out of the table before its token is cancelled, so a callback may run the member awaited again with
    // the same id, and a cancel of it again finds nothing. What the callback changes is delivered before the cancel
    // returns.
    [Fact]
    public void A_callback_that_runs_members_inside_the_cancel_runs_them_and_may_use_the_id_again()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        screen.Exporter.Subscribe(Count);
        var (tokens, _) = Waiting(screen.ViewModel);
        screen.Exporter.RunAwaited(Refresh, 5, NoValue);
        bool? again = null;
        tokens[0].Register(() =>
        {
            screen.Exporter.Cancel(5);
            again = screen.Exporter.RunAwaited(Refresh, 5, NoValue);
            screen.Exporter.Run(Increment, NoValue);
        });

        screen.Exporter.Cancel(5);

        Assert.False(again);
        Assert.Equal(2, tokens.Count);
        Assert.False(tokens[1].IsCancellationRequested);
        Assert.Equal(["receive 0:1", "receive 0:2"], screen.Log);
        screen.Exporter.Cancel(5);
        Assert.True(tokens[1].IsCancellationRequested);
        Assert.Empty(host.Sink.Faults);
    }

    // A cancel the screen makes as it receives a message is nested: the enclosing call delivers what its callbacks
    // changed.
    [Fact]
    public void What_a_callback_changes_in_a_cancel_made_inside_a_delivery_is_delivered_by_the_enclosing_call()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (tokens, _) = Waiting(screen.ViewModel);
        screen.Exporter.RunAwaited(Refresh, 5, NoValue);
        tokens[0].Register(() => screen.ViewModel.Count.Set(9));
        var seenInside = -1;
        screen.Sink.OnReceive = () =>
        {
            screen.Sink.OnReceive = null;
            screen.Exporter.Cancel(5);
            seenInside = screen.Log.Count;
        };

        screen.Exporter.Subscribe(Count);

        Assert.Equal(1, seenInside);
        Assert.Equal(["receive 0:1", "receive 0:9"], screen.Log);
    }

    [Fact]
    public void A_cancel_on_another_thread_is_a_fault_and_cancels_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (tokens, _) = Waiting(screen.ViewModel);
        screen.Exporter.RunAwaited(Refresh, 5, NoValue);

        OtherThread.Run(() => screen.Exporter.Cancel(5));

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(OffThread, fault.Message);
        Assert.False(tokens[0].IsCancellationRequested);
    }

    [Fact]
    public void A_cancel_from_code_that_reads_a_value_is_a_fault_and_cancels_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (tokens, _) = Waiting(screen.ViewModel);
        screen.Exporter.RunAwaited(Refresh, 5, NoValue);
        screen.ViewModel.Reading = () => screen.Exporter.Cancel(5);
        screen.ViewModel.FetchTask = (_, _) => Task.CompletedTask;

        screen.Exporter.RunAwaited(Fetch, 6, IntBytes(1));

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(InValueCode, fault.Message);
        Assert.False(tokens[0].IsCancellationRequested);
    }

    // The id names the call while it can be cancelled, so a second awaited run with it of a method that takes a token
    // is a fault, and that method does not run. The first call is left as it was.
    [Theory]
    [InlineData(Refresh)]
    [InlineData(Fetch)]
    public void An_awaited_run_with_the_id_of_a_call_that_can_still_be_cancelled_is_a_fault_and_runs_nothing(int second)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (tokens, _) = Waiting(screen.ViewModel);
        var fetched = false;
        screen.ViewModel.FetchTask = (_, _) =>
        {
            fetched = true;
            return Task.CompletedTask;
        };
        screen.Exporter.RunAwaited(Refresh, 4, NoValue);

        Assert.True(screen.Exporter.RunAwaited(second, 4, second == Fetch ? IntBytes(1) : NoValue));

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(
            $"Member {second} of AwaitedViewModel was run awaited as call 4, the id of a call that has not completed and can still be " +
            "cancelled. The native side gives each call an id of its own.",
            fault.Message);
        Assert.Single(tokens);
        Assert.False(fetched);
        Assert.False(tokens[0].IsCancellationRequested);
    }

    // Calls whose methods take no token keep no id, so theirs are not checked.
    [Fact]
    public void Awaited_runs_of_a_method_that_takes_no_token_with_one_id_both_run()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var first = screen.ViewModel.Pending();
        var second = screen.ViewModel.Pending();

        Assert.False(screen.Exporter.RunAwaited(Load, 4, NoValue));
        Assert.False(screen.Exporter.RunAwaited(Load, 4, NoValue));
        CompleteAndWaitForPost(host, first.SetResult);
        CompleteAndWaitForPost(host, second.SetResult);
        host.Dispatcher.RunPosted();

        Assert.Equal(["complete 4", "complete 4"], screen.Log);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("was cancelled")]
    [InlineData("had ended when its method returned")]
    [InlineData("threw")]
    public void An_id_may_be_used_again_once_its_call_can_no_longer_be_cancelled(string first)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (tokens, tasks) = Waiting(screen.ViewModel);
        var waiting = screen.ViewModel.RefreshTask!;
        screen.ViewModel.RefreshTask = first switch
        {
            "had ended when its method returned" => _ => Task.CompletedTask,
            "threw" => _ => throw new InvalidOperationException("The method broke."),
            _ => waiting,
        };
        screen.Exporter.RunAwaited(Refresh, 4, NoValue);
        screen.ViewModel.RefreshTask = waiting;
        if (first == "completed")
        {
            CompleteAndWaitForPost(host, tasks[0].SetResult);
            host.Dispatcher.RunPosted();
        }
        else if (first == "was cancelled")
        {
            screen.Exporter.Cancel(4);
        }

        Assert.False(screen.Exporter.RunAwaited(Refresh, 4, NoValue));

        Assert.Empty(host.Sink.Faults);
        var token = tokens[^1];
        Assert.False(token.IsCancellationRequested);
        screen.Exporter.Cancel(4);
        Assert.True(token.IsCancellationRequested);
    }

    // A cancelled call that is still running has left the table, so its id may name a new call at once. When the first
    // call can no longer be cancelled, it takes nothing of the new call's out of the table.
    [Theory]
    [InlineData("its task ends later")]
    [InlineData("its method throws")]
    public void A_call_that_uses_the_id_of_a_cancelled_call_still_running_stays_cancellable_when_the_first_ends(
        string first)
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var (tokens, tasks) = Waiting(screen.ViewModel);
        var waiting = screen.ViewModel.RefreshTask!;
        if (first == "its method throws")
        {
            screen.ViewModel.RefreshTask = token =>
            {
                // Inside the first method: the screen cancels its call, and runs the member again with the same id.
                screen.ViewModel.RefreshTask = waiting;
                screen.Exporter.Cancel(4);
                Assert.False(screen.Exporter.RunAwaited(Refresh, 4, NoValue));
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            };
            Assert.True(screen.Exporter.RunAwaited(Refresh, 4, NoValue));
        }
        else
        {
            Assert.False(screen.Exporter.RunAwaited(Refresh, 4, NoValue));
            screen.Exporter.Cancel(4);
            Assert.False(screen.Exporter.RunAwaited(Refresh, 4, NoValue));
            CompleteAndWaitForPost(host, tasks[0].SetResult);
            host.Dispatcher.RunPosted();
            Assert.Equal(["complete 4"], screen.Log);
        }

        var second = tokens[^1];
        Assert.False(second.IsCancellationRequested);
        screen.Exporter.Cancel(4);
        Assert.True(second.IsCancellationRequested);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // A task can end on another thread at any moment of the run, and one read of whether it has ended decides both what
    // the run returns and when the call leaves the table: a run that returns true has left nothing to cancel, and one
    // that returns false leaves its call to the pass that observes the end. Nothing the run calls lies between two such
    // reads for a test to end the task in, so a second thread ends each task as soon as its method hands it over, and
    // the method returns a little later each time, sweeping the end across the moment the run reads it. When the run
    // read it twice, some runs saw it end between the reads, returned true and left the call in the table, and the
    // cancel after them cancelled the token of a call that was over: this test failed so on every run, mostly within
    // its first hundred calls.
    //
    // The wait for a call's outcome is long, because the second thread and the thread that posts the outcome share the
    // machine with every other test: on a loaded machine a ten second wait ran out once, for a reason that was not
    // found. A wait that runs out says what it saw, whether the task had ended by then. That does not say why: a task
    // has ended before the continuation that posts its outcome runs, so a thread kept from running looks the same
    // there as an outcome the exporter lost.
    [Fact]
    public void A_task_that_ends_on_another_thread_as_the_awaited_run_returns_leaves_nothing_to_cancel_once_over()
    {
        using var host = new LoopHarness();
        var screen = new Screen(host);
        var token = CancellationToken.None;
        TaskCompletionSource? handed = null;
        var last = Task.CompletedTask;
        var stopped = false;
        var spins = 0;
        screen.ViewModel.RefreshTask = given =>
        {
            token = given;
            var pending = new TaskCompletionSource();
            last = pending.Task;
            Volatile.Write(ref handed, pending);
            for (var i = 0; i < spins; i++)
                _ = Volatile.Read(ref stopped);

            return pending.Task;
        };
        var ender = new Thread(() =>
        {
            while (!Volatile.Read(ref stopped))
            {
                if (Interlocked.Exchange(ref handed, null) is not { } pending)
                    continue;

                pending.SetResult();
            }
        })
        {
            IsBackground = true,
        };
        ender.Start();
        try
        {
            for (var call = 0L; call < 2048; call++)
            {
                spins = (int)(call % 512);
                var queued = host.Dispatcher.PostedCount;
                if (!screen.Exporter.RunAwaited(Refresh, call, NoValue))
                {
                    if (!SpinWait.SpinUntil(() => host.Dispatcher.PostedCount > queued, TimeSpan.FromMinutes(2)))
                    {
                        Assert.Fail(
                            $"No post was observed within two minutes for call {call}. " +
                            $"The task had ended when checked: {last.IsCompleted}.");
                    }

                    host.Dispatcher.RunPosted();
                    Assert.Equal($"complete {call}", screen.Log[^1]);
                }

                screen.Exporter.Cancel(call);
                Assert.False(token.IsCancellationRequested, $"The cancel of call {call}, which was over, reached it.");
            }
        }
        finally
        {
            Volatile.Write(ref stopped, true);
            ender.Join();
        }

        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // What code the method gave its token to keeps of it holds nothing of the screen: the call's source is not the
    // exporter's once the call has completed, or once the close has emptied the table. The task still running after
    // the close holds the source as well, and the route and the table, which the close emptied.
    [Theory]
    [InlineData("its call has completed")]
    [InlineData("its call was cancelled and has completed")]
    [InlineData("its call was cancelled and the screen closed")]
    [InlineData("the screen closed")]
    public void A_calls_token_kept_after_its_method_keeps_nothing_of_the_screen_alive(string after)
    {
        using var host = new LoopHarness();
        var pending = new TaskCompletionSource();
        var (token, exporter, sink, viewModel) = RunAwaitedAndKeepItsToken(host, pending, after);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(exporter.IsAlive, "The screen's exporter is still reachable.");
        Assert.False(sink.IsAlive, "The screen's sink is still reachable.");
        Assert.False(viewModel.IsAlive, "The screen's view model is still reachable.");
        Assert.Equal(after != "its call has completed", token.IsCancellationRequested);
        GC.KeepAlive(pending);
    }

    // Runs Refresh awaited, whose method keeps its token and returns the pending task, then ends the call as the test
    // says. Only weak references to the screen's exporter, sink and view model are left, and the token.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (CancellationToken Token, WeakReference Exporter, WeakReference Sink, WeakReference ViewModel)
        RunAwaitedAndKeepItsToken(LoopHarness host, TaskCompletionSource pending, string after)
    {
        var screen = new Screen(host);
        var token = CancellationToken.None;
        screen.ViewModel.RefreshTask = given =>
        {
            token = given;
            return pending.Task;
        };
        Assert.False(screen.Exporter.RunAwaited(Refresh, 5, NoValue));
        if (after.Contains("cancelled", StringComparison.Ordinal))
            screen.Exporter.Cancel(5);
        if (after.Contains("completed", StringComparison.Ordinal))
        {
            CompleteAndWaitForPost(host, pending.SetResult);
            host.Dispatcher.RunPosted();
            Assert.Contains("complete 5", screen.Log);
        }
        else
        {
            screen.Exporter.Dispose();
        }

        return (token, new WeakReference(screen.Exporter), new WeakReference(screen.Sink),
            new WeakReference(screen.ViewModel));
    }

    // Has each run of Refresh record its token and return a task of its own, still running, in the order of the runs.
    // When the tasks end when their tokens are cancelled, they end cancelled by them.
    private static (List<CancellationToken> Tokens, List<TaskCompletionSource> Tasks) Waiting(
        ViewModel viewModel, bool endsWhenCancelled = false)
    {
        var tokens = new List<CancellationToken>();
        var tasks = new List<TaskCompletionSource>();
        viewModel.RefreshTask = token =>
        {
            tokens.Add(token);
            var pending = new TaskCompletionSource();
            tasks.Add(pending);
            if (endsWhenCancelled)
                token.Register(() => pending.TrySetCanceled(token));
            return pending.Task;
        };
        return (tokens, tasks);
    }
}

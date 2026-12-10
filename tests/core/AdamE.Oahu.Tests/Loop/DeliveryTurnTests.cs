using AdamE.Oahu.Tests.Sources;
using AdamE.Oahu.Tests.Wire;
using Xunit;
using Compared = AdamE.Oahu.Tests.Sources.StateSourceTests.Compared;
using Row = AdamE.Oahu.Tests.Sources.KeyedListSourceTests.Row;

namespace AdamE.Oahu.Tests.Loop;

public sealed class DeliveryTurnTests
{
    [Fact]
    public void A_worker_fault_after_reserving_a_batch_skips_notification_and_replay_until_the_turn_ends()
    {
        using var host = new LoopHarness();
        var rows = new KeyedListSource<Row>();
        var state = new StateSource<int>(7);
        var batch = new RecordingObserver<IReadOnlyList<ListOp<Row>>>();
        var rowReplay = new RecordingObserver<IReadOnlyList<ListOp<Row>>>();
        var stateReplay = new RecordingObserver<int>();
        rows.Subscribe(new RecordingObserver<IReadOnlyList<ListOp<Row>>>()).Dispose();
        state.Subscribe(new RecordingObserver<int>()).Dispose();
        var reserved = false;

        host.Loop.Post(() =>
        {
            // Keyed-list replay and queued delivery both build a batch between these two calls.
            reserved = host.Loop.TryBeginObserverDelivery();
            OtherThread.Run(() => host.Loop.RaiseFault(new InvalidOperationException("Worker fault")));
            host.Loop.NotifyObserver<IReadOnlyList<ListOp<Row>>>(batch, [new ListOp<Row>.Clear()]);
            rows.Subscribe(rowReplay).Dispose();
            state.Subscribe(stateReplay).Dispose();
        });
        host.Dispatcher.RunPosted();

        Assert.True(reserved);
        Assert.Empty(batch.Values);
        Assert.Empty(rowReplay.Values);
        Assert.Empty(stateReplay.Values);
        rows.Subscribe(rowReplay).Dispose();
        state.Subscribe(stateReplay).Dispose();
        Assert.IsType<ListOp<Row>.Clear>(Assert.Single(Assert.Single(rowReplay.Values)));
        Assert.Equal([7], stateReplay.Values);
        Assert.Single(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_release_waits_for_every_settlement_or_drop_handler_in_its_delivery(bool dispose)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var outermost = host.Loop.EnterNativeCall();
        host.Loop.AfterDelivery(() => log.Add("released"));
        host.Loop.WhenDelivered(() =>
        {
            log.Add("first");
            host.Loop.AfterDelivery(() => log.Add("next release"));
        }, () => log.Add("first dropped"));
        host.Loop.WhenDelivered(() => log.Add("second"), () => log.Add("second dropped"));

        if (dispose)
            host.Loop.Dispose();
        host.Loop.ExitNativeCall(outermost);

        string[] expected = dispose ? ["first dropped", "second dropped", "released"] : ["first", "second", "released"];
        Assert.Equal(expected, log);
        host.Dispatcher.RunPosted();
        if (dispose)
            Assert.Equal(expected, log);
        else
            Assert.Equal(["first", "second", "released", "next release"], log);
    }

    // A release given to a loop that has ended, inside a native call, has run by the time the outermost native call
    // ends, after the action the loop dropped, and each release runs once: nothing more runs afterwards. When it runs
    // before then is the loop's to decide, as what it releases may still guard the code in the native call.
    [Theory]
    [InlineData("disposed")]
    [InlineData("stopped")]
    [InlineData("faulted")]
    public void A_release_given_to_a_loop_that_has_ended_has_run_once_the_outermost_native_call_ends(string ended)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var outermost = host.Loop.EnterNativeCall();
        var inner = host.Loop.EnterNativeCall();
        host.Loop.WhenDelivered(() => log.Add("run"), () => log.Add("dropped"));
        host.Loop.AfterDelivery(() => log.Add("first release"));
        switch (ended)
        {
            case "disposed":
                host.Loop.Dispose();
                break;
            case "stopped":
                host.StopOnAWorker();
                break;
            default:
                OtherThread.Run(() => host.Loop.RaiseFault(new InvalidOperationException("A fault.")));
                break;
        }

        host.Loop.AfterDelivery(() => log.Add("second release"));
        host.Loop.ExitNativeCall(inner);
        host.Loop.ExitNativeCall(outermost);

        Assert.Equal(["dropped", "first release", "second release"], log);
        host.Dispatcher.RunPosted();
        Assert.Equal(["dropped", "first release", "second release"], log);
    }

    // A fault during the work a run is running drops what is queued, such as a change the work queued before it, as
    // ExporterEditTests' rejected-hash test shows. The work itself finishes, and a release given in it waits for it to
    // return, whether it was given before the fault or after.
    [Fact]
    public void A_release_given_in_a_run_after_a_fault_runs_when_the_run_ends()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        host.Loop.Post(() =>
        {
            host.Loop.AfterDelivery(() => log.Add("first release"));
            host.Loop.RaiseFault(new InvalidOperationException("A fault."));
            host.Loop.AfterDelivery(() => log.Add("second release"));
            Assert.Empty(log);
        });

        host.Dispatcher.RunPosted();

        Assert.Equal(["first release", "second release"], log);
        Assert.Equal("A fault.", Assert.Single(host.Sink.Faults).Message);
    }

    // A worker faults the loop inside TryPost, then its post is refused. If registering the second release
    // drops held sources, let the refusal reach the loop during that drop. Otherwise finish the post as soon
    // as the release is registered. Either way the second release must wait for the first and the settlement.
    [Fact]
    public void A_post_refused_during_a_faulted_turn_cannot_reorder_its_releases()
    {
        using var host = new LoopHarness();
        using var faulted = new ManualResetEventSlim();
        using var refuse = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(10);
        var log = new List<string>();
        var fault = new InvalidOperationException("The worker faulted.");
        var worker = new Thread(() => host.Loop.Post(static () => { })) { IsBackground = true };
        var waitedForRefusal = false;
        var joinTimedOut = false;
        Action finishPost = () =>
        {
            refuse.Set();
            if (!worker.Join(timeout))
                joinTimedOut = true;
        };

        host.Loop.Post(() =>
        {
            void Settlement() => log.Add("settlement");
            host.Loop.WhenDelivered(Settlement, Settlement);
            host.Loop.AfterDelivery(() => log.Add("first"));
            host.Dispatcher.Mode = PostMode.Refuses;
            host.Dispatcher.BeforePost = () =>
            {
                host.Loop.RaiseFault(fault);
                faulted.Set();
                waitedForRefusal = refuse.Wait(timeout);
            };
            worker.Start();
            try
            {
                if (!faulted.Wait(timeout, TestContext.Current.CancellationToken))
                    return;
                host.Loop.DropOnEnd(finishPost);
                host.Loop.AfterDelivery(() => log.Add("second"));
            }
            finally
            {
                finishPost();
            }
        });

        host.Dispatcher.RunPosted();

        Assert.False(joinTimedOut);
        Assert.True(waitedForRefusal);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.True(host.Loop.IsStopped);
        Assert.Equal(["settlement", "first", "second"], log);
        GC.KeepAlive(finishPost);
    }

    [Theory]
    [InlineData("the outermost native call")]
    [InlineData("the turn")]
    public void An_action_given_while_the_last_phase_of_a_delivery_runs_waits_for_the_end_of_the_turn_then_posted(string exit)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        void First()
        {
            log.Add("first");
            host.Loop.WhenDelivered(() => log.Add("second"), () => log.Add("second, dropped"));
        }

        if (exit == "the turn")
        {
            // Posted work is a run, as a turn is.
            host.Loop.Post(() => host.Loop.WhenDelivered(First, () => log.Add("first, dropped")));
            host.Dispatcher.RunNext();
        }
        else
        {
            var outermost = host.Loop.EnterNativeCall();
            host.Loop.WhenDelivered(First, () => log.Add("first, dropped"));
            host.Loop.ExitNativeCall(outermost);
        }

        // The second waits for the next such point, and the loop posts the turn that reaches it.
        Assert.Equal(["first"], log);
        Assert.Equal(1, host.Dispatcher.PostedCount);

        host.Dispatcher.RunPosted();
        Assert.Equal(["first", "second"], log);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("the outermost native call")]
    [InlineData("the turn")]
    public void An_action_that_throws_against_the_rule_still_lets_its_run_end_and_what_waited_is_posted(string exit)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        // What no action of Oahu's throws by its own rule, but want of memory can.
        var thrown = new InsufficientMemoryException("No memory left.");
        void Give()
        {
            host.Loop.WhenDelivered(() => throw thrown, () => log.Add("dropped"));

            // Work the dispatcher reaches inside the run waits for its end.
            host.Loop.Post(() => log.Add("work that waited"));
        }

        Exception? escaped;
        if (exit == "the turn")
        {
            host.Loop.Post(Give);
            escaped = Record.Exception(host.Dispatcher.RunNext);
        }
        else
        {
            var outermost = host.Loop.EnterNativeCall();
            Give();
            escaped = Record.Exception(() => host.Loop.ExitNativeCall(outermost));
        }

        // It goes on to whatever ended the run, and the run has ended: the work that waited was posted again, and the
        // loop goes on taking work.
        Assert.Same(thrown, escaped);
        Assert.False(host.Loop.IsTurnRunning);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Loop.Post(() => log.Add("later work"));
        host.Dispatcher.RunPosted();
        Assert.Equal(["work that waited", "later work"], log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_fault_in_a_settlement_drops_the_remaining_settlements_before_releasing_the_claim()
    {
        using var host = new LoopHarness();
        var fault = new InvalidOperationException("Settlement fault");
        var log = new List<string>();
        var outermost = host.Loop.EnterNativeCall();
        host.Loop.AfterDelivery(() => log.Add("released"));
        host.Loop.WhenDelivered(() =>
        {
            log.Add("first");
            host.Loop.RaiseFault(fault);
        }, () => log.Add("first dropped"));
        host.Loop.WhenDelivered(() => log.Add("second"), () => log.Add("second dropped"));

        host.Loop.ExitNativeCall(outermost);

        Assert.Equal(["first", "second dropped", "released"], log);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_fault_drops_pending_settlements_immediately_and_releases_claims_at_delivery_end(bool insideNativeCall)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        void FaultInsideCallback()
        {
            host.Loop.AfterDelivery(() => log.Add("claim released"));
            host.Loop.WhenDelivered(() => log.Add("settled"), () => log.Add("settlement dropped"));
            host.Loop.RaiseFault(new InvalidOperationException("A fault."));
            log.Add("callback finished");
        }

        if (insideNativeCall)
        {
            var outermost = host.Loop.EnterNativeCall();
            FaultInsideCallback();
            host.Loop.ExitNativeCall(outermost);
        }
        else
        {
            host.Loop.Post(FaultInsideCallback);
            host.Dispatcher.RunNext();
        }

        Assert.Equal(["settlement dropped", "callback finished", "claim released"], log);
        Assert.Single(host.Sink.Faults);
    }

    [Theory]
    [InlineData("is disposed", "inside the run that gave it")]
    [InlineData("stops", "inside the run that gave it")]
    [InlineData("is disposed", "while it waits for a turn")]
    [InlineData("stops", "while it waits for a turn")]
    [InlineData("faults", "while it waits for a turn")]
    public void A_loop_that_ends_tells_each_action_it_drops_once_and_does_not_run_it(string ends, string when)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        void Give()
        {
            host.Loop.WhenDelivered(() => log.Add("run"), () => log.Add("dropped"));
            host.Loop.WhenDelivered(() => log.Add("run"), () => log.Add("the second, dropped"));
        }
        void End()
        {
            switch (ends)
            {
                case "is disposed":
                    host.Loop.Dispose();
                    break;
                case "stops":
                    host.Dispatcher.Mode = PostMode.Refuses;
                    host.Loop.Post(static () => { });
                    host.Dispatcher.Mode = PostMode.Queues;
                    Assert.True(host.Loop.IsStopped);
                    break;
                default:
                    host.Loop.RaiseFault(new InvalidOperationException("A fault."));
                    break;
            }
        }

        if (when == "inside the run that gave it")
        {
            host.Loop.Post(() =>
            {
                Give();
                End();
                log.Add("the run goes on");
            });
            host.Dispatcher.RunNext();

            // Told where the loop ended, on its thread, before the run went on.
            Assert.Equal(["dropped", "the second, dropped", "the run goes on"], log);
        }
        else
        {
            // An action given while the last phase runs waits for the turn the loop then posts.
            host.Loop.Post(() => host.Loop.WhenDelivered(Give, () => log.Add("the giver, dropped")));
            host.Dispatcher.RunNext();
            Assert.Empty(log);

            End();
            Assert.Equal(["dropped", "the second, dropped"], log);
        }

        // Nothing more: the turn that was posted finds the loop ended, and a second end finds nothing to drop.
        host.Dispatcher.RunPosted();
        host.Loop.Dispose();
        Assert.Equal(1, log.Count(static entry => entry == "dropped"));
        Assert.Equal(1, log.Count(static entry => entry == "the second, dropped"));
        Assert.DoesNotContain("run", log);
        Assert.Equal(ends == "faults" ? 1 : 0, host.Sink.Faults.Count);
    }

    private readonly List<string> _log = [];

    [Fact]
    public void An_entry_runs_in_a_later_turn_never_during_the_call_that_queued_it()
    {
        using var host = new LoopHarness();

        host.Loop.Enqueue(new LoggingEntry("a", _log));

        Assert.Empty(_log);
        host.Dispatcher.RunPosted();
        Assert.Equal(["a"], _log);
    }

    [Fact]
    public void One_turn_is_posted_for_many_entries()
    {
        using var host = new LoopHarness();

        host.Loop.Enqueue(new LoggingEntry("a", _log));
        host.Loop.Enqueue(new LoggingEntry("b", _log));
        host.Loop.Enqueue(new LoggingEntry("c", _log));

        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunNext();
        Assert.Equal(["a", "b", "c"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_new_turn_is_posted_once_the_queue_has_emptied()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log));
        host.Dispatcher.RunPosted();

        host.Loop.Enqueue(new LoggingEntry("b", _log));

        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal(["a", "b"], _log);
    }

    [Fact]
    public void Entries_run_first_in_first_out_and_an_entry_queued_twice_runs_twice()
    {
        using var host = new LoopHarness();
        var a = new LoggingEntry("a", _log);
        var b = new LoggingEntry("b", _log);

        host.Loop.Enqueue(b);
        host.Loop.Enqueue(a);
        host.Loop.Enqueue(b);
        host.Dispatcher.RunPosted();

        Assert.Equal(["b", "a", "b"], _log);
    }

    [Fact]
    public void A_turn_runs_until_the_queue_is_empty_including_entries_queued_during_it()
    {
        using var host = new LoopHarness();
        var late = new LoggingEntry("late", _log, () => host.Loop.Enqueue(new LoggingEntry("later", _log)));
        host.Loop.Enqueue(new LoggingEntry("a", _log, () => host.Loop.Enqueue(late)));
        host.Loop.Enqueue(new LoggingEntry("b", _log));

        host.Dispatcher.RunNext();

        Assert.Equal(["a", "b", "late", "later"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(101)]
    public void A_turn_can_settle_in_100_rounds_and_faults_if_another_is_needed(int target)
    {
        using var host = new LoopHarness();
        var rounds = 0;
        void Next()
        {
            if (++rounds < target)
                host.Loop.Enqueue(new LoggingEntry("next", _log, Next));
        }

        // A wide first round must count only once.
        for (var i = 0; i < 150; i++)
            host.Loop.Enqueue(new LoggingEntry("initial", _log));
        host.Loop.Enqueue(new LoggingEntry("first", _log, Next));
        host.Dispatcher.RunNext();

        Assert.Equal(100, rounds);
        Assert.Equal(0, host.Loop.QueuedCount);
        if (target == 100)
        {
            Assert.Empty(host.Sink.Faults);
            Assert.Equal(0, host.Dispatcher.PostedCount);
        }
        else
        {
            var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
            Assert.Contains("100 rounds", fault.Message);
            Assert.Contains(nameof(LoggingEntry), fault.Message);
            Assert.Same(fault, host.Sink.TakeEnd());
        }
    }

    [Fact]
    public void Two_observers_that_each_republish_fault_mid_delivery_and_drop_the_remaining_entries()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var pending = new CountingEntry();
        var deliveries = 0;
        var observer = new RecordingObserver<int>(then: generation =>
        {
            deliveries++;
            // Bound the feedback even if the limit regresses. Eighteen doublings give 1,048,574 deliveries.
            if (generation < 18)
                source.Publish(generation + 1);
            if (deliveries == 1_000_000)
                host.Loop.Enqueue(pending);
        });
        source.Subscribe(observer);
        source.Subscribe(observer);
        source.Publish(0);

        host.Dispatcher.RunNext();

        Assert.Equal(1_000_000, deliveries);
        Assert.Equal(0, pending.Runs);
        Assert.Equal(0, host.Loop.QueuedCount);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("1,000,000 observer deliveries", fault.Message);
        Assert.Same(fault, host.Sink.TakeEnd());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void A_burst_can_deliver_up_to_one_million_values_across_sources_in_one_turn(int stateObservers)
    {
        using var host = new LoopHarness();
        var eventObserver = new CountingObserver<int>();
        var events = QueueEventBurst(eventObserver);
        var state = new StateSource<int>(0);
        var stateObserver = new CountingObserver<int>();
        for (var i = 0; i < stateObservers; i++)
            state.Subscribe(stateObserver);

        state.Set(1);
        host.Dispatcher.RunNext();

        Assert.Equal(999_999, eventObserver.Count);
        // Each state subscriber also received one immediate replay before the turn.
        Assert.Equal(stateObservers + Math.Min(stateObservers, 1), stateObserver.Count);
        if (stateObservers == 2)
        {
            Assert.Single(host.Sink.Faults);
            host.Sink.TakeEnd();
            return;
        }

        // An immediate replay outside a turn costs nothing, and the next turn has a fresh allowance.
        state.Subscribe(stateObserver);
        Assert.Equal(2 * stateObservers + 1, stateObserver.Count);
        events.Publish(0);
        host.Dispatcher.RunPosted();
        Assert.Equal(999_999 + 999, eventObserver.Count);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false, 3, 3)]
    [InlineData(true, 2, 1)]
    public void A_state_source_stops_comparing_values_for_later_observers_at_the_delivery_limit(
        bool oneDeliveryLeft, int expectedComparisons, int expectedCallbacks)
    {
        using var host = new LoopHarness();
        if (oneDeliveryLeft)
            QueueEventBurst(new CountingObserver<int>());

        var comparisons = 0;
        void OnComparison() => comparisons++;
        var state = new StateSource<Compared>(new Compared(0, OnComparison));
        var observer = new CountingObserver<Compared>();
        for (var i = 0; i < 3; i++)
            state.Subscribe(observer);
        var replayCallbacks = observer.Count;
        state.Set(new Compared(1, OnComparison));
        comparisons = 0; // Exclude the comparison made by Set.

        host.Dispatcher.RunNext();

        Assert.Equal(expectedComparisons, comparisons);
        Assert.Equal(expectedCallbacks, observer.Count - replayCallbacks);
        if (oneDeliveryLeft)
            Assert.Contains("1,000,000 observer deliveries", Assert.Single(host.Sink.Faults).Message);
        else
            Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_queued_keyed_list_batch_is_built_only_when_an_observer_can_receive_it(int deliveriesLeft)
    {
        using var host = new LoopHarness();
        var eventObserver = new CountingObserver<int>();
        QueueEventBurst(eventObserver);
        if (deliveriesLeft == 0)
        {
            var boundary = new EventSource<int>();
            boundary.Subscribe(eventObserver);
            boundary.Publish(0);
        }

        var rows = new KeyedListSource<Row>();
        var listObserver = new RecordingObserver<IReadOnlyList<ListOp<Row>>>();
        using var subscription = rows.Subscribe(listObserver);
        listObserver.Values.Clear(); // Exclude the subscription replay.
        var row = new Row("a", "A");
        var operations = Enumerable.Repeat<ListOp<Row>>(new ListOp<Row>.Clear(), 1_000_001).ToArray();
        operations[^1] = new ListOp<Row>.Insert(0, row);
        rows.Apply(operations);

        var before = GC.GetAllocatedBytesForCurrentThread();
        host.Dispatcher.RunNext();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(1_000_000 - deliveriesLeft, eventObserver.Count);
        Assert.Equal([row], rows.Items);
        if (deliveriesLeft == 0)
        {
            Assert.Empty(listObserver.Values);
            var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
            Assert.Contains("1,000,000 observer deliveries", fault.Message);
            Assert.Same(fault, host.Sink.TakeEnd());
            // Leave room for fault reporting while catching an array with a reference for every operation.
            Assert.True(allocated < 1_000_000, $"The turn allocated {allocated} bytes.");
            return;
        }

        Assert.Equal(operations, Assert.Single(listObserver.Values));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void State_and_keyed_list_subscriptions_skip_replay_inside_an_exhausted_turn()
    {
        using var host = new LoopHarness();
        var burstObserver = new CountingObserver<int>();
        QueueEventBurst(burstObserver);
        var state = new StateSource<int>(42);
        var row = new Row("a", "A");
        var rows = new KeyedListSource<Row>();
        rows.Apply([new ListOp<Row>.Insert(0, row)]);
        var stateObserver = new RecordingObserver<int>();
        var listObserver = new RecordingObserver<IReadOnlyList<ListOp<Row>>>();
        var lastAllowed = new RecordingObserver<IReadOnlyList<ListOp<Row>>>(then: _ =>
        {
            using var listSubscription = rows.Subscribe(listObserver);
            using var stateSubscription = state.Subscribe(stateObserver);
        });
        host.Loop.Enqueue(new LoggingEntry("subscribe", _log, () =>
        {
            using var finalDelivery = rows.Subscribe(lastAllowed);
        }));

        host.Dispatcher.RunNext();

        Assert.Equal(999_999, burstObserver.Count);
        Assert.Equal([new ListOp<Row>.Clear(), new ListOp<Row>.Insert(0, row)], Assert.Single(lastAllowed.Values));
        Assert.Empty(stateObserver.Values);
        Assert.Empty(listObserver.Values);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("1,000,000 observer deliveries", fault.Message);

        using var nextState = state.Subscribe(stateObserver);
        using var nextList = rows.Subscribe(listObserver);
        Assert.Equal([42], stateObserver.Values);
        Assert.Equal([new ListOp<Row>.Clear(), new ListOp<Row>.Insert(0, row)], Assert.Single(listObserver.Values));
    }

    // Nothing of Oahu's throws as a replay reaches the delivery limit: the limit's fault is raised, and raising it throws
    // nothing. Want of memory still can, in the replay or in the fault, and the caller then gets no subscription to
    // dispose. No test can run out of memory where it chooses, so this one stands in for it as the others do: the sink
    // throws as it handles the limit's fault, and the end of the process, which does not return outside the tests,
    // throws too. That leaves the subscribe.
    [Theory]
    [InlineData("a state source")]
    [InlineData("a derived state")]
    [InlineData("a keyed list")]
    public void A_subscribe_that_an_exception_leaves_as_its_replay_reaches_the_delivery_limit_leaves_nothing_subscribed(
        string source)
    {
        using var host = new LoopHarness();
        QueueEventBurst(new CountingObserver<int>());
        var state = new StateSource<int>(42);
        var doubled = OahuState.Derive(state, value => value * 2);
        var rows = new KeyedListSource<Row>();
        IDisposable Subscribe() => source switch
        {
            "a state source" => state.Subscribe(new RecordingObserver<int>()),
            "a derived state" => doubled.Subscribe(new RecordingObserver<int>()),
            _ => rows.Subscribe(new RecordingObserver<IReadOnlyList<ListOp<Row>>>()),
        };
        Exception? thrown = null;
        var lastAllowed = new EventSource<int>();
        lastAllowed.Subscribe(new RecordingObserver<int>(then: _ =>
        {
            host.Sink.Throws = true;
            host.Loop.FailFast = _ => throw new TimeoutException("Nothing expects this.");
            thrown = Record.Exception(() => Subscribe());
        }));
        lastAllowed.Publish(0);

        host.Dispatcher.RunNext();

        Assert.IsType<TimeoutException>(thrown);
        Assert.Contains("1,000,000 observer deliveries", Assert.Single(host.Sink.Faults).Message);
        Assert.Equal(0, state.ObserverCount);
        Assert.Equal(0, state.WatcherCount);
        Assert.Equal(0, rows.ObserverCount);
    }

    [Fact]
    public void The_fault_for_the_delivery_limit_reaches_the_sink_under_a_UI_culture_that_cannot_be_read()
    {
        using var host = new LoopHarness();
        QueueEventBurst(new CountingObserver<int>());
        var state = new StateSource<int>(42);
        Exception? thrown = null;
        var lastAllowed = new EventSource<int>();
        lastAllowed.Subscribe(new RecordingObserver<int>(then: _ =>
        {
            thrown = UnnamedCulture.Run(() => state.Subscribe(new RecordingObserver<int>()).Dispose());
        }));
        lastAllowed.Publish(0);

        host.Dispatcher.RunNext();

        // Nothing was thrown to the subscriber, and the sink had the fault before anything read the culture. The first
        // to read it was the sink, as it read the fault's trace, and that threw, so the loop ended the app itself.
        Assert.Null(thrown);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("1,000,000 observer deliveries", fault.Message);
        Assert.EndsWith(
            " The fault sink threw System.InvalidOperationException as it handled it.", Assert.Single(host.FailFasts));
        Assert.Contains(nameof(The_fault_for_the_delivery_limit_reaches_the_sink_under_a_UI_culture_that_cannot_be_read), fault.StackTrace);
    }

    [Fact]
    public void A_worker_fault_before_the_keyed_list_limit_report_prevents_a_second_fault()
    {
        using var host = new LoopHarness();
        var workerFault = new InvalidOperationException("Worker fault.");
        var trigger = new EventSource<int>();
        using var subscription = trigger.Subscribe(new RecordingObserver<int>(then: _ =>
        {
            // KeyedListSource commits the rows between checking the allowance and reporting the limit.
            if (!host.Loop.CanQueueKeyedListOperations(1_000_001))
            {
                OtherThread.Run(() => host.Loop.RaiseFault(workerFault));
                host.Loop.ReportKeyedListOperationLimit();
            }
        }));

        trigger.Publish(1);
        host.Dispatcher.RunNext();

        Assert.Same(workerFault, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void An_earlier_observer_fault_stops_delivery_before_the_limit()
    {
        using var host = new LoopHarness();
        QueueEventBurst(new CountingObserver<int>());
        var source = new EventSource<int>();
        var first = new FormatException("Observer failed.");
        source.Subscribe(new RecordingObserver<int>(then: _ => throw first));
        var skipped = new CountingObserver<int>();
        source.Subscribe(skipped);
        source.Publish(0);

        host.Dispatcher.RunNext();

        Assert.Equal(0, skipped.Count);
        Assert.Same(first, Assert.Single(host.Sink.Faults));
        Assert.Same(first, host.Loop.GetFirstFault()!.InnerException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_turn_that_reaches_the_delivery_limit_during_shutdown_stops_without_a_fault(bool dispose)
    {
        using var host = new LoopHarness();
        QueueEventBurst(new CountingObserver<int>());
        var source = new EventSource<int>();
        source.Subscribe(new RecordingObserver<int>(then: _ =>
        {
            if (dispose)
                host.Loop.Dispose();
            else
            {
                host.Dispatcher.Mode = PostMode.Refuses;
                host.Loop.Post(() => { });
            }
        }));
        var skipped = new CountingObserver<int>();
        source.Subscribe(skipped);
        source.Publish(0);

        host.Dispatcher.RunNext();

        Assert.Equal(0, skipped.Count);
        Assert.Empty(host.Sink.Faults);
    }

    // Queue 999,999 deliveries with room for one more observer callback in this turn.
    private static EventSource<int> QueueEventBurst(CountingObserver<int> observer)
    {
        var events = new EventSource<int>();
        for (var i = 0; i < 999; i++)
            events.Subscribe(observer);
        for (var i = 0; i < 1_001; i++)
            events.Publish(i);
        return events;
    }

    [Fact]
    public void An_entry_that_throws_in_round_100_drops_the_work_it_queued()
    {
        using var host = new LoopHarness();
        var failure = new FormatException("Delivery failed.");
        var pending = new CountingEntry();
        var round = 0;
        void Deliver()
        {
            if (++round < 100)
            {
                host.Loop.Enqueue(new LoggingEntry("next", _log, Deliver));
                return;
            }

            host.Loop.Enqueue(pending);
            throw failure;
        }

        host.Loop.Enqueue(new LoggingEntry("first", _log, Deliver));
        host.Dispatcher.RunNext();

        Assert.Equal(100, round);
        Assert.Equal(0, pending.Runs);
        Assert.Same(failure, Assert.Single(host.Sink.Faults));
        Assert.Same(failure, host.Sink.TakeEnd());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_loop_that_ends_in_round_100_drops_its_queued_work_without_a_fault(bool dispose)
    {
        using var host = new LoopHarness();
        var pending = new CountingEntry();
        var round = 0;
        void Deliver()
        {
            if (++round < 100)
            {
                host.Loop.Enqueue(new LoggingEntry("next", _log, Deliver));
                return;
            }

            host.Loop.Enqueue(pending);
            if (dispose)
            {
                host.Loop.Dispose();
                return;
            }

            host.Dispatcher.Mode = PostMode.Refuses;
            OtherThread.Run(() => host.Loop.Post(() => { }));
        }

        host.Loop.Enqueue(new LoggingEntry("first", _log, Deliver));
        host.Dispatcher.RunNext();

        Assert.Equal(100, round);
        Assert.Equal(!dispose, host.Loop.IsStopped);
        Assert.Equal(0, pending.Runs);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_turn_reports_that_it_is_running_only_while_it_runs()
    {
        using var host = new LoopHarness();
        var running = false;
        host.Loop.Enqueue(new LoggingEntry("a", _log, () => running = host.Loop.IsTurnRunning));

        Assert.False(host.Loop.IsTurnRunning);
        host.Dispatcher.RunPosted();

        Assert.True(running);
        Assert.False(host.Loop.IsTurnRunning);
    }

    [Fact]
    public void A_drain_during_a_turn_does_nothing_more_than_let_the_turn_finish_the_queue()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Enqueue(new LoggingEntry("b", _log));
            host.Loop.Drain();
            _log.Add("drain returned");
        }));

        host.Dispatcher.RunPosted();

        Assert.Equal(["a", "drain returned", "b"], _log);
    }

    [Fact]
    public void A_posted_turn_run_during_a_turn_does_nothing_and_the_running_turn_finishes_the_queue()
    {
        // A nested run loop, such as a modal pumped from an entry, runs the turn posted for "a" inside the turn the
        // drain runs.
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log, () =>
        {
            host.Loop.Enqueue(new LoggingEntry("c", _log));
            host.Dispatcher.RunPosted();
            _log.Add("pump returned");
        }));
        host.Loop.Enqueue(new LoggingEntry("b", _log));

        host.Loop.Drain();

        Assert.Equal(["a", "pump returned", "b", "c"], _log);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_drain_runs_a_turn_at_once_and_the_posted_turn_then_does_nothing()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log));
        host.Loop.Enqueue(new LoggingEntry("b", _log));

        host.Loop.Drain();

        Assert.Equal(["a", "b"], _log);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal(["a", "b"], _log);
    }

    [Fact]
    public void An_entry_queued_after_a_drain_waits_for_the_turn_already_posted()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log));
        host.Loop.Drain();

        host.Loop.Enqueue(new LoggingEntry("b", _log));

        Assert.Equal(1, host.Dispatcher.PostedCount);
        Assert.Equal(["a"], _log);
        host.Dispatcher.RunPosted();
        Assert.Equal(["a", "b"], _log);
    }

    [Fact]
    public void A_drain_with_nothing_queued_does_nothing()
    {
        using var host = new LoopHarness();

        host.Loop.Drain();

        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_drain_off_the_loops_thread_is_a_fault_thrown_to_the_caller_and_runs_nothing()
    {
        using var host = new LoopHarness();
        host.Loop.Enqueue(new LoggingEntry("a", _log));

        var thrown = OtherThread.Catch(host.Loop.Drain);

        var caught = Assert.IsType<OahuFaultException>(thrown);
        Assert.Contains("off its thread", caught.Message);
        var fault = Assert.Single(host.Sink.Faults);
        Assert.Equal(caught.Message, fault.Message);
        Assert.Empty(_log);

        // The turn posted for "a" runs nothing on the faulted loop. The sink had the fault where it was raised.
        host.Dispatcher.RunNext();
        Assert.Empty(_log);
        Assert.Same(fault, host.Sink.TakeEnd());
    }

    [Fact]
    public void A_turn_in_steady_state_allocates_nothing()
    {
        using var host = new LoopHarness();
        var a = new CountingEntry();
        var b = new CountingEntry();

        var allocated = Allocations.Smallest(() =>
        {
            host.Loop.Enqueue(a);
            host.Loop.Enqueue(b);
            host.Loop.Enqueue(a);
            host.Dispatcher.RunPosted();
        });

        Assert.Equal(0, allocated);
        Assert.Equal(2 * b.Runs, a.Runs);
    }

    [Fact]
    public void A_drained_turn_in_steady_state_allocates_nothing()
    {
        using var host = new LoopHarness();
        var a = new CountingEntry();

        var allocated = Allocations.Smallest(() =>
        {
            host.Loop.Enqueue(a);
            host.Loop.Drain();
            host.Dispatcher.RunPosted();
        });

        Assert.Equal(0, allocated);
    }
}

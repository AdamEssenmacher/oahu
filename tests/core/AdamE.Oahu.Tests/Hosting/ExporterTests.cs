using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Sources;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

public sealed class ExporterTests
{
    private const int Count = 0;
    private const int Notices = 1;
    private const int Rows = 2;
    private const int Held = 3;
    private const int Null = 4;
    private const int Trigger = 5;
    private const int Other = 6;
    private const int Custom = 7;
    private const int Replays = 8;
    private const int NoSource = 9;
    private const int NoList = 10;
    private const int NoWriter = 11;
    private const int NoRowWriter = 12;

    [Fact]
    public void Subscribing_to_a_state_sends_its_value_before_the_call_returns()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        screen.Exporter.Subscribe(Count);

        Assert.Equal([1], screen.Sink.Ints(Count));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_change_reaches_the_sink_in_the_posted_turn_and_several_changes_are_one_message()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);

        screen.ViewModel.Count.Set(2);
        screen.ViewModel.Count.Set(3);
        Assert.Equal([1], screen.Sink.Ints(Count));

        host.Dispatcher.RunPosted();
        Assert.Equal([1, 3], screen.Sink.Ints(Count));
    }

    [Fact]
    public void Events_are_not_replayed_and_each_one_published_later_is_a_message()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.ViewModel.Notices.Publish("before");

        screen.Exporter.Subscribe(Notices);
        Assert.Empty(screen.Sink.Messages);

        screen.ViewModel.Notices.Publish("one");
        screen.ViewModel.Notices.Publish("one");
        host.Dispatcher.RunPosted();
        Assert.Equal(["one", "one"], screen.Sink.Strings(Notices));
    }

    [Fact]
    public void A_keyed_list_replays_its_rows_as_one_batch_and_sends_each_later_batch_as_one_message()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.ViewModel.Rows.Apply([new ListOp<Row>.Insert(0, new Row("a", "first"))]);

        screen.Exporter.Subscribe(Rows);
        Assert.Equal(
            [Batch(new ListOp<Row>.Clear(), new ListOp<Row>.Insert(0, new Row("a", "first")))],
            screen.Sink.Bytes(Rows));

        screen.ViewModel.Rows.Apply([new ListOp<Row>.Insert(1, new Row("b", "second"))]);
        screen.ViewModel.Rows.Apply([new ListOp<Row>.Remove(0)]);
        host.Dispatcher.RunPosted();
        Assert.Equal(
            Batch(new ListOp<Row>.Insert(1, new Row("b", "second")), new ListOp<Row>.Remove(0)),
            screen.Sink.Bytes(Rows)[1]);
        Assert.Equal(2, screen.Sink.Messages.Count);
    }

    [Fact]
    public void What_an_outermost_call_changes_reaches_the_sink_before_the_call_returns()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Other);

        // Subscribing to the trigger changes the other state, as a member the screen calls would.
        screen.Exporter.Subscribe(Trigger);

        Assert.Equal([10, 11], screen.Sink.Ints(Other));
    }

    [Fact]
    public void A_call_made_while_the_sink_receives_a_message_in_a_turn_is_not_outermost()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);
        screen.Exporter.Subscribe(Other);
        var otherWhenTheCallReturned = -1;
        screen.Sink.OnReceive = stream =>
        {
            if (stream != Count)
                return;

            screen.Exporter.Subscribe(Trigger);
            otherWhenTheCallReturned = screen.Sink.Ints(Other).Count;
        };

        screen.ViewModel.Count.Set(2);
        host.Dispatcher.RunPosted();

        // The call returned before its change was delivered, and the change came later in the same turn.
        Assert.Equal(1, otherWhenTheCallReturned);
        Assert.Equal([10, 11], screen.Sink.Ints(Other));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_call_made_while_the_sink_receives_a_replay_is_drained_by_the_outer_call()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Other);
        var otherWhenTheCallReturned = -1;
        screen.Sink.OnReceive = stream =>
        {
            if (stream != Count)
                return;

            screen.Exporter.Subscribe(Trigger);
            otherWhenTheCallReturned = screen.Sink.Ints(Other).Count;
        };

        screen.Exporter.Subscribe(Count);

        Assert.Equal(1, otherWhenTheCallReturned);
        Assert.Equal([10, 11], screen.Sink.Ints(Other));
    }

    [Fact]
    public void A_call_made_while_a_stream_of_another_kind_sends_outside_a_turn_is_not_outermost()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Other);
        screen.Exporter.Subscribe(Custom);
        var otherWhenTheCallReturned = -1;
        screen.Sink.OnReceive = stream =>
        {
            if (stream != Custom)
                return;

            screen.Exporter.Subscribe(Trigger);
            otherWhenTheCallReturned = screen.Sink.Ints(Other).Count;
        };

        // A stream that is not Oahu's own may deliver outside any turn.
        screen.ViewModel.Custom.Send(5);

        Assert.Equal(1, otherWhenTheCallReturned);
        host.Dispatcher.RunPosted();
        Assert.Equal([10, 11], screen.Sink.Ints(Other));
    }

    [Fact]
    public void A_message_in_progress_keeps_its_bytes_while_the_sink_subscribes_to_another_stream()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Sink.OnReceive = stream =>
        {
            if (stream == Count)
                screen.Exporter.Subscribe(Other);
        };

        screen.Exporter.Subscribe(Count);

        // The sink records a message's bytes after its hook ran.
        Assert.Equal([1], screen.Sink.Ints(Count));
        Assert.Equal([10], screen.Sink.Ints(Other));
    }

    [Fact]
    public void An_unsubscribed_stream_sends_nothing_more_and_can_be_subscribed_again()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);

        screen.ViewModel.Count.Set(2);
        screen.Exporter.Unsubscribe(Count);
        host.Dispatcher.RunPosted();
        Assert.Equal([1], screen.Sink.Ints(Count));
        Assert.Equal(0, screen.Exporter.SubscribedCount);

        screen.Exporter.Unsubscribe(Count);
        screen.Exporter.Unsubscribe(99);
        screen.Exporter.Subscribe(Count);
        Assert.Equal([1, 2], screen.Sink.Ints(Count));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_sink_that_unsubscribes_during_its_replay_ends_the_subscription()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Sink.OnReceive = stream => screen.Exporter.Unsubscribe(stream);

        screen.Exporter.Subscribe(Count);
        Assert.Equal(0, screen.Exporter.SubscribedCount);

        screen.ViewModel.Count.Set(2);
        host.Dispatcher.RunPosted();
        Assert.Equal([1], screen.Sink.Ints(Count));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_sink_that_unsubscribes_during_a_replay_of_several_messages_receives_no_more_of_them()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Sink.OnReceive = stream => screen.Exporter.Unsubscribe(stream);

        screen.Exporter.Subscribe(Replays);

        Assert.Equal([1], screen.Sink.Ints(Replays));
        Assert.False(screen.ViewModel.Replays.IsSubscribed);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Disposing_ends_the_streams_still_subscribed_quietly()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);
        screen.Exporter.Subscribe(Rows);
        screen.ViewModel.Count.Set(2);

        screen.Exporter.Dispose();
        screen.Exporter.Dispose();
        host.Dispatcher.RunPosted();

        Assert.Equal([1], screen.Sink.Ints(Count));
        Assert.Equal(0, screen.Exporter.SubscribedCount);
        Assert.Empty(host.Sink.Faults);

        // Unsubscribing afterwards is left alone, as when the native side closes late.
        screen.Exporter.Unsubscribe(Count);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(StateSourceLoopTests.LoopEnd.Stopped)]
    [InlineData(StateSourceLoopTests.LoopEnd.Faulted)]
    [InlineData(StateSourceLoopTests.LoopEnd.Disposed)]
    public void Disposing_after_the_loop_has_ended_still_ends_the_streams(StateSourceLoopTests.LoopEnd end)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var unsubscribed = 0;
        screen.ViewModel.Custom.OnDispose = () => unsubscribed++;
        screen.Exporter.Subscribe(Count);
        screen.Exporter.Subscribe(Custom);

        switch (end)
        {
            case StateSourceLoopTests.LoopEnd.Stopped:
                host.Dispatcher.Mode = PostMode.Refuses;
                screen.ViewModel.Count.Set(2);
                Assert.True(host.Loop.IsStopped);
                break;
            case StateSourceLoopTests.LoopEnd.Faulted:
                host.Loop.RaiseFault(new InvalidOperationException("Elsewhere."));
                break;
            case StateSourceLoopTests.LoopEnd.Disposed:
                host.Dispose();
                break;
        }

        // A loop that ends unsubscribes nothing. The streams are the exporter's to end, whenever it is disposed.
        Assert.Equal(0, unsubscribed);
        Assert.Equal(2, screen.Exporter.SubscribedCount);

        screen.Exporter.Dispose();

        Assert.Equal(1, unsubscribed);
        Assert.Equal(0, screen.Exporter.SubscribedCount);
        Assert.Equal(end == StateSourceLoopTests.LoopEnd.Faulted ? 1 : 0, host.Sink.Faults.Count);
    }

    [Fact]
    public void Disposing_stops_every_stream_before_it_ends_any_of_them()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);
        screen.Exporter.Subscribe(Count);
        screen.ViewModel.Count.Set(2);

        // Ending the first stream pumps the run loop, which runs the turn posted for the second.
        screen.ViewModel.Custom.OnDispose = host.Dispatcher.RunPosted;
        screen.Exporter.Dispose();

        Assert.Equal([1], screen.Sink.Ints(Count));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_call_into_an_exporter_is_where_the_loops_thread_finds_that_another_thread_stopped_the_loop()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var source = new StateSource<int>(1);
        using var subscription = source.Subscribe(new RecordingObserver<int>());
        source.Set(2);

        // Another thread stops the loop. What is queued is left for the loop's thread to drop.
        host.StopOnAWorker();
        Assert.Equal(1, host.Loop.QueuedCount);

        // The exporter has no stream to end, so only its check of the caller can find the loop ended.
        screen.Exporter.Dispose();

        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Keyed_list_operations_queued_by_a_replay_inside_a_call_count_towards_its_drain()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Rows);

        // While the sink receives the state's replay, the list changes by more operations than a turn may queue.
        var tooMany = new ListOp<Row>[1_000_001];
        Array.Fill(tooMany, new ListOp<Row>.Clear());
        screen.Sink.OnReceive = stream =>
        {
            if (stream == Count)
                screen.ViewModel.Rows.Apply(tooMany);
        };
        screen.Exporter.Subscribe(Count);

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("keyed-list operations", fault.Message, StringComparison.Ordinal);
        Assert.Single(screen.Sink.Bytes(Rows));
    }

    [Fact]
    public void A_call_and_its_drain_share_one_allowance_of_keyed_list_operations()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Rows);

        // The state's replay queues more than half of what a turn may queue, and so does the sink when the drain
        // hands it that batch: together they are over the limit.
        var many = new ListOp<Row>[600_000];
        Array.Fill(many, new ListOp<Row>.Clear());
        var again = true;
        screen.Sink.OnReceive = stream =>
        {
            if (stream == Count)
            {
                screen.ViewModel.Rows.Apply(many);
            }
            else if (stream == Rows && again)
            {
                again = false;
                screen.ViewModel.Rows.Apply(many);
            }
        };
        screen.Exporter.Subscribe(Count);

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("keyed-list operations", fault.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_turn_pumped_inside_a_call_spends_the_calls_allowance_of_keyed_list_operations()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Rows);

        // The state's replay queues more than half of what the call may queue, pumps the run loop, which runs the
        // turn posted for them, and queues as many again.
        var many = new ListOp<Row>[600_000];
        Array.Fill(many, new ListOp<Row>.Clear());
        screen.Sink.OnReceive = stream =>
        {
            if (stream != Count)
                return;

            screen.ViewModel.Rows.Apply(many);
            host.Dispatcher.RunPosted();
            screen.ViewModel.Rows.Apply(many);
        };
        screen.Exporter.Subscribe(Count);

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("keyed-list operations", fault.Message, StringComparison.Ordinal);
        Assert.Equal(2, screen.Sink.Bytes(Rows).Count);
    }

    [Fact]
    public void Each_outermost_call_has_an_allowance_of_keyed_list_operations_of_its_own()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Rows);
        var many = new ListOp<Row>[600_000];
        Array.Fill(many, new ListOp<Row>.Clear());
        screen.Sink.OnReceive = stream =>
        {
            if (stream == Count)
                screen.ViewModel.Rows.Apply(many);
        };

        screen.Exporter.Subscribe(Count);
        screen.Exporter.Unsubscribe(Count);
        screen.Exporter.Subscribe(Count);

        Assert.Empty(host.Sink.Faults);
        Assert.Equal(3, screen.Sink.Bytes(Rows).Count);
    }

    [Theory]
    [InlineData("twice")]
    [InlineData("unknown")]
    [InlineData("null")]
    [InlineData("no source")]
    [InlineData("no list")]
    [InlineData("no writer")]
    [InlineData("no row writer")]
    [InlineData("before connect")]
    [InlineData("after dispose")]
    [InlineData("connect twice")]
    [InlineData("connect null")]
    [InlineData("connect after dispose")]
    public void A_call_that_breaks_a_rule_is_one_fault_and_throws_nothing(string rule)
    {
        using var host = new LoopHarness();
        var screen = new Screen(connect: rule != "before connect");
        switch (rule)
        {
            case "twice":
                screen.Exporter.Subscribe(Count);
                screen.Exporter.Subscribe(Count);
                Assert.Equal([1], screen.Sink.Ints(Count));
                Assert.Equal(1, screen.Exporter.SubscribedCount);
                break;
            case "unknown":
                screen.Exporter.Subscribe(99);
                break;
            case "null":
                screen.Exporter.Subscribe(Null);
                break;
            case "no source":
                screen.Exporter.Subscribe(NoSource);
                break;
            case "no list":
                screen.Exporter.Subscribe(NoList);
                break;
            case "no writer":
                screen.Exporter.Subscribe(NoWriter);
                break;
            case "no row writer":
                screen.Exporter.Subscribe(NoRowWriter);
                break;
            case "before connect":
                screen.Exporter.Subscribe(Count);
                break;
            case "after dispose":
                screen.Exporter.Dispose();
                screen.Exporter.Subscribe(Count);
                break;
            case "connect twice":
                screen.Exporter.Connect(new RecordingSink());
                break;
            case "connect null":
                screen.Exporter.Connect(null!);
                break;
            case "connect after dispose":
                var late = new SampleExporter(new SampleViewModel());
                late.Dispose();
                late.Connect(new RecordingSink());
                break;
        }

        var fault = Assert.Single(host.Sink.Faults);
        if (rule != "twice")
        {
            Assert.Equal(0, screen.Exporter.SubscribedCount);
            Assert.Empty(screen.Sink.Messages);
        }

        // A rule the exporter checks itself is a fault of Oahu's own type, with a message Oahu wrote. A number the
        // contract's exporter does not know, and a stream it opens nothing for, are both a null from OpenStream.
        var expected = rule switch
        {
            "twice" => $"Stream {Count} of SampleViewModel is subscribed already.",
            "unknown" => "OpenStream returned null for stream 99 of SampleViewModel: the contract has no stream with that number, or the " +
                "exporter opened nothing for it.",
            "null" => $"OpenStream returned null for stream {Null} of SampleViewModel: the contract has no stream with that number, or " +
                "the exporter opened nothing for it.",
            "no source" => $"Stream {NoSource} of SampleViewModel has no source: the view model's stream is null. A stream of a contract " +
                "is never null.",
            "no list" => $"Stream {NoList} of SampleViewModel has no source: the view model's keyed list is null. A stream of a contract " +
                "is never null.",
            "no writer" => $"Stream {NoWriter} of SampleViewModel has no writer: the exporter gave Forward a null one.",
            "no row writer" => $"Stream {NoRowWriter} of SampleViewModel has no writer: the exporter gave ForwardList a null one.",
            "before connect" => "The exporter has no sink yet. Connect it before subscribing.",
            "after dispose" => $"Stream {Count} of SampleViewModel was subscribed after the exporter was disposed.",
            "connect twice" => "The exporter already has its sink. A screen has one sink.",
            "connect null" => "The exporter was connected with a null sink. A screen has one sink.",
            "connect after dispose" => "The exporter was connected after it was disposed.",
            _ => throw new ArgumentOutOfRangeException(nameof(rule)),
        };
        Assert.Equal(expected, Assert.IsType<OahuFaultException>(fault).Message);
    }

    // A stream's number comes from the native side, so it can be negative, and .NET formats a negative number with
    // the current culture's sign. Reading the culture is the app's code: here it throws, as it could block.
    [Theory]
    [InlineData("twice", "a stream")]
    [InlineData("unknown", "nothing")]
    [InlineData("no source", "no source")]
    [InlineData("no list", "no list")]
    [InlineData("no writer", "no writer")]
    [InlineData("no row writer", "no row writer")]
    [InlineData("after dispose", "a stream")]
    [InlineData("completes", "a stream")]
    [InlineData("fails", "a stream")]
    public void A_fault_that_names_a_negative_stream_is_written_without_reading_the_apps_culture(string rule, string opens)
    {
        using var host = new LoopHarness();
        var stream = new InlineStream();
        var exporter = new AnyNumberExporter(opens, stream);
        exporter.Connect(new RecordingSink());
        if (rule is "twice" or "completes" or "fails")
            exporter.Subscribe(-9);
        if (rule == "after dispose")
            exporter.Dispose();

        var escaped = UnreadableCulture.Run(() =>
        {
            switch (rule)
            {
                case "completes":
                    stream.Complete();
                    break;
                case "fails":
                    stream.Fail(new InvalidOperationException("The stream broke."));
                    break;
                default:
                    exporter.Subscribe(-9);
                    break;
            }
        });

        Assert.Null(escaped);
        var expected = rule switch
        {
            "twice" => "Stream -9 of AnyNumberViewModel is subscribed already.",
            "unknown" => "OpenStream returned null for stream -9 of AnyNumberViewModel: the contract has no stream with that number, or the " +
                "exporter opened nothing for it.",
            "no source" => "Stream -9 of AnyNumberViewModel has no source: the view model's stream is null. A stream of a contract is never " +
                "null.",
            "no list" => "Stream -9 of AnyNumberViewModel has no source: the view model's keyed list is null. A stream of a contract is " +
                "never null.",
            "no writer" => "Stream -9 of AnyNumberViewModel has no writer: the exporter gave Forward a null one.",
            "no row writer" => "Stream -9 of AnyNumberViewModel has no writer: the exporter gave ForwardList a null one.",
            "after dispose" => "Stream -9 of AnyNumberViewModel was subscribed after the exporter was disposed.",
            "completes" => "Stream -9 of AnyNumberViewModel completed. A stream of a contract never completes.",
            "fails" => "Stream -9 of AnyNumberViewModel failed. A stream of a contract never fails.",
            _ => throw new ArgumentOutOfRangeException(nameof(rule)),
        };
        Assert.Equal(expected, Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults)).Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Forwarding_outside_OpenStream_is_thrown_to_the_code_that_called_and_is_no_fault(bool withSource)
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        // No call from the native side is in progress to end, so nothing would raise a fault thrown here: the caller
        // is told, whatever else is wrong with what it passed.
        var forward = Record.Exception(() => screen.Exporter.ForwardOutsideOpenStream(withSource));
        var forwardList = Record.Exception(() => screen.Exporter.ForwardListOutsideOpenStream(withSource));

        Assert.Equal(
            "Forward and ForwardList are called from OpenStream only.",
            Assert.IsType<InvalidOperationException>(forward).Message);
        Assert.Equal(
            "Forward and ForwardList are called from OpenStream only.",
            Assert.IsType<InvalidOperationException>(forwardList).Message);
        Assert.Empty(host.Sink.Faults);
        Assert.Equal(0, screen.Exporter.SubscribedCount);
    }

    [Fact]
    public void A_rule_the_exporter_checks_ends_the_app_with_the_message_Oahu_wrote()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);

        // A sink that throws has the loop end the process itself, with the message the default end gives the fault.
        host.Sink.Throws = true;
        screen.Exporter.Subscribe(Count);

        Assert.Equal(
            [
                $"An Oahu fault ended the app: AdamE.Oahu.OahuFaultException: Stream {Count} of SampleViewModel is subscribed already. " +
                "The fault sink threw System.InvalidOperationException as it handled it.",
            ],
            host.FailFasts);
    }

    [Fact]
    public void A_native_fault_reaches_the_loop_on_its_reporting_thread()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var worker = new Thread(() => screen.Exporter.ReportFault("Stream 4 received a null buffer."));
        worker.Start();
        worker.Join();

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal("Stream 4 received a null buffer.", fault.Message);
        Assert.Equal(worker.ManagedThreadId, host.Sink.ThreadOf(fault));
        Assert.NotNull(host.Sink.TraceWhenReported(fault));
        Assert.Same(fault, host.Loop.GetFirstFault()?.InnerException);
    }

    [Fact]
    public void A_platform_fault_delivers_the_original_exception_to_the_host()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var cause = new InvalidOperationException("Buffer access failed.");

        screen.Exporter.ReportFault("The platform port failed.", cause);

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal("The platform port failed.", fault.Message);
        Assert.Same(cause, fault.InnerException);
        Assert.NotNull(host.Sink.TraceWhenReported(fault));
    }

    [Fact]
    public void A_call_on_another_thread_is_a_fault_and_does_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        var worker = new Thread(() =>
        {
            screen.Exporter.Subscribe(Count);
            screen.Exporter.Unsubscribe(Count);
            screen.Exporter.Dispose();
        });
        worker.Start();
        worker.Join();

        Assert.Equal(3, host.Sink.Faults.Count);
        Assert.All(host.Sink.Faults, fault => Assert.IsType<OahuFaultException>(fault));
        Assert.Empty(screen.Sink.Messages);
        Assert.Equal(0, screen.Exporter.SubscribedCount);
    }

    [Fact]
    public void A_sink_that_throws_is_a_fault_that_reaches_neither_the_caller_nor_the_stream()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var thrown = new InvalidOperationException("The sink threw.");
        screen.Sink.OnReceive = _ => throw thrown;

        screen.Exporter.Subscribe(Custom);
        screen.ViewModel.Custom.Send(5);

        Assert.Same(thrown, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void A_stream_that_delivers_on_another_thread_is_one_fault_and_sends_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);

        var worker = new Thread(() => screen.ViewModel.Custom.Send(5));
        worker.Start();
        worker.Join();

        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Empty(screen.Sink.Messages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_stream_that_completes_or_fails_is_a_fault(bool fails)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);
        var error = new InvalidOperationException("The stream failed.");

        if (fails)
            screen.ViewModel.Custom.Fail(error);
        else
            screen.ViewModel.Custom.Complete();

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("Stream 7 of SampleViewModel", fault.Message, StringComparison.Ordinal);
        if (fails)
            Assert.Same(error, fault.InnerException);
    }

    // A stream that is not Oahu's own may keep the observer it was given, and use it after the subscription has ended.
    // What it does then is checked as it was before: the observer has let go of the screen, not of the loop.
    [Theory]
    [InlineData("unsubscribed")]
    [InlineData("disposed")]
    public void A_stream_that_delivers_after_its_subscription_ended_sends_nothing_and_is_no_fault(string ended)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        End(screen, ended);

        screen.ViewModel.Custom.Send(5);

        Assert.Empty(screen.Sink.Messages);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("unsubscribed")]
    [InlineData("disposed")]
    public void A_stream_that_delivers_on_another_thread_after_its_subscription_ended_is_still_one_fault(string ended)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        End(screen, ended);

        var worker = new Thread(() => screen.ViewModel.Custom.Send(5));
        worker.Start();
        worker.Join();

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(
            "An exporter was used on a thread other than its loop's. An exporter is used on the UI thread only.",
            fault.Message);
        Assert.Empty(screen.Sink.Messages);
    }

    [Theory]
    [InlineData("unsubscribed", false)]
    [InlineData("unsubscribed", true)]
    [InlineData("disposed", false)]
    [InlineData("disposed", true)]
    public void A_stream_that_completes_or_fails_after_its_subscription_ended_is_still_a_fault(string ended, bool fails)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        End(screen, ended);
        var error = new InvalidOperationException("The stream failed.");

        if (fails)
            screen.ViewModel.Custom.Fail(error);
        else
            screen.ViewModel.Custom.Complete();

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(
            fails
                ? "Stream 7 of SampleViewModel failed. A stream of a contract never fails."
                : "Stream 7 of SampleViewModel completed. A stream of a contract never completes.",
            fault.Message);
        if (fails)
            Assert.Same(error, fault.InnerException);
    }

    // Subscribes the stream that keeps its observer, and ends the subscription in the way named.
    private static void End(Screen screen, string ended)
    {
        screen.ViewModel.Custom.KeepsItsObserver = true;
        screen.Exporter.Subscribe(Custom);
        if (ended == "unsubscribed")
            screen.Exporter.Unsubscribe(Custom);
        else
            screen.Exporter.Dispose();
    }

    [Fact]
    public void A_value_that_does_not_encode_is_a_fault_and_sends_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);

        screen.ViewModel.Custom.Send(-1);
        Assert.Single(host.Sink.Faults);
        Assert.Empty(screen.Sink.Messages);
    }

    [Fact]
    public void An_exporter_needs_a_loop_on_the_thread_that_creates_it()
    {
        Exception? thrown = null;
        var worker = new Thread(() => thrown = Record.Exception(() => new SampleExporter(new SampleViewModel())));
        worker.Start();
        worker.Join();

        Assert.IsType<InvalidOperationException>(thrown);
    }

    [Fact]
    public void Held_events_are_not_released_by_a_run_loop_pumped_inside_the_subscribing_call()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.ViewModel.Held.Publish("first");
        screen.ViewModel.Held.Publish("second");
        screen.Sink.OnReceive = stream =>
        {
            if (stream != Count)
                return;

            // While it receives the state's replay, the native side subscribes to the events, and then something
            // pumps the run loop before the call returns.
            screen.Exporter.Subscribe(Held);
            host.Dispatcher.RunPosted();
            host.Dispatcher.RunPosted();
        };

        screen.Exporter.Subscribe(Count);
        Assert.Empty(screen.Sink.Strings(Held));

        // The release was posted again when the outermost call returned.
        host.Dispatcher.RunPosted();
        Assert.Equal(["first", "second"], screen.Sink.Strings(Held));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Held_events_arrive_after_the_subscribing_call_and_its_drain()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.ViewModel.Held.Publish("first");

        screen.Exporter.Subscribe(Held);
        Assert.Empty(screen.Sink.Messages);

        host.Dispatcher.RunPosted();
        Assert.Equal(["first"], screen.Sink.Strings(Held));
    }

    private static byte[] Batch(params ListOp<Row>[] operations)
    {
        var writer = new OahuWriter();
        writer.WriteBatch(operations, WriteRow);
        return writer.GetCompletedSpan().ToArray();
    }

    private static void WriteRow(OahuWriter writer, Row row)
    {
        writer.WriteString(row.Key);
        writer.WriteString(row.Text);
    }

    public sealed record Row(string Key, string Text) : IOahuKeyed;

    private sealed class Screen
    {
        public Screen(bool connect = true)
        {
            Exporter = new SampleExporter(ViewModel);
            if (connect)
                Exporter.Connect(Sink);
        }

        public SampleViewModel ViewModel { get; } = new();

        public RecordingSink Sink { get; } = new();

        public SampleExporter Exporter { get; }
    }

    private sealed class SampleViewModel
    {
        public StateSource<int> Count { get; } = new(1);

        public EventSource<string> Notices { get; } = new();

        public KeyedListSource<Row> Rows { get; } = new();

        public EventSource<string> Held { get; } = new(hold: 4);

        public StateSource<int> Other { get; } = new(10);

        public InlineStream Custom { get; } = new();

        public ReplaysTwo Replays { get; } = new();
    }

    // A stream that is not Oahu's own: it delivers during the call that sends, outside any turn.
    private sealed class InlineStream : IObservable<int>
    {
        private IObserver<int>? _observer;

        public Action? OnDispose { get; set; }

        /// <summary>Whether it keeps the observer it was given once the subscription is disposed.</summary>
        public bool KeepsItsObserver { get; set; }

        public IDisposable Subscribe(IObserver<int> observer)
        {
            _observer = observer;
            return new Unsubscriber(this);
        }

        public void Send(int value) => _observer?.OnNext(value);

        public void Complete() => _observer?.OnCompleted();

        public void Fail(Exception error) => _observer?.OnError(error);

        private sealed class Unsubscriber(InlineStream stream) : IDisposable
        {
            public void Dispose()
            {
                if (!stream.KeepsItsObserver)
                    stream._observer = null;
                stream.OnDispose?.Invoke();
            }
        }
    }

    // A stream that is not Oahu's own, which sends two values to a new observer before Subscribe returns.
    private sealed class ReplaysTwo : IObservable<int>
    {
        public bool IsSubscribed { get; private set; }

        public IDisposable Subscribe(IObserver<int> observer)
        {
            IsSubscribed = true;
            observer.OnNext(1);
            observer.OnNext(2);
            return new Unsubscriber(this);
        }

        private sealed class Unsubscriber(ReplaysTwo stream) : IDisposable
        {
            public void Dispose() => stream.IsSubscribed = false;
        }
    }

    // Subscribing to it changes the view model's other state, as a member the screen calls would.
    private sealed class ChangesOther(SampleViewModel viewModel) : IObservable<int>
    {
        public IDisposable Subscribe(IObserver<int> observer)
        {
            viewModel.Other.Set(viewModel.Other.Current + 1);
            return new Nothing();
        }

        private sealed class Nothing : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    private sealed class SampleExporter(SampleViewModel viewModel)
        : OahuExporter("SampleViewModel", 0x53414D504C45564DUL)
    {
        protected override IDisposable? OpenStream(int stream) => stream switch
        {
            Count => Forward(stream, viewModel.Count, static (writer, value) => writer.WriteInt(value)),
            Notices => Forward(stream, viewModel.Notices, static (writer, value) => writer.WriteString(value)),
            Rows => ForwardList(stream, viewModel.Rows, WriteRow),
            Held => Forward(stream, viewModel.Held, static (writer, value) => writer.WriteString(value)),
            Null => null,
            Trigger => Forward(stream, new ChangesOther(viewModel), static (writer, value) => writer.WriteInt(value)),
            Other => Forward(stream, viewModel.Other, static (writer, value) => writer.WriteInt(value)),
            Custom => Forward(stream, viewModel.Custom, static (writer, value) => writer.WriteCount(value)),
            Replays => Forward(stream, viewModel.Replays, static (writer, value) => writer.WriteInt(value)),
            NoSource => Forward<int>(stream, null!, static (writer, value) => writer.WriteInt(value)),
            NoList => ForwardList<Row>(stream, null!, WriteRow),
            NoWriter => Forward(stream, viewModel.Count, null!),
            NoRowWriter => ForwardList(stream, viewModel.Rows, null!),
            _ => null,
        };

        public IDisposable ForwardOutsideOpenStream(bool withSource) =>
            Forward(Count, withSource ? viewModel.Count : null!, static (writer, value) => writer.WriteInt(value));

        public IDisposable ForwardListOutsideOpenStream(bool withList) =>
            ForwardList(Rows, withList ? viewModel.Rows : null!, WriteRow);

        // Members are tested in ExporterMemberTests.
        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
        }
    }

    // Opens any number it is asked for, a negative one too, as the one thing it is made to open.
    private sealed class AnyNumberExporter(string opens, InlineStream source)
        : OahuExporter("AnyNumberViewModel", 0x414E594E554D4245UL)
    {
        protected override IDisposable? OpenStream(int stream) => opens switch
        {
            "a stream" => Forward(stream, source, WriteInt),
            "no source" => Forward<int>(stream, null!, WriteInt),
            "no list" => ForwardList<Row>(stream, null!, WriteRow),
            "no writer" => Forward(stream, source, null!),
            "no row writer" => ForwardList(stream, new KeyedListSource<Row>(), null!),
            _ => null,
        };

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
        }

        private static void WriteInt(OahuWriter writer, int value) => writer.WriteInt(value);
    }

    private sealed class RecordingSink : IOahuSink
    {
        public List<(int Stream, byte[] Bytes)> Messages { get; } = [];

        public Action<int>? OnReceive { get; set; }

        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
            OnReceive?.Invoke(stream);
            Messages.Add((stream, message.ToArray()));
        }

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");

        public List<byte[]> Bytes(int stream) =>
            [.. Messages.Where(message => message.Stream == stream).Select(message => message.Bytes)];

        public List<int> Ints(int stream) => [.. Bytes(stream).Select(bytes => new OahuReader(bytes).ReadInt())];

        public List<string> Strings(int stream) =>
            [.. Bytes(stream).Select(bytes => new OahuReader(bytes).ReadString())];
    }
}

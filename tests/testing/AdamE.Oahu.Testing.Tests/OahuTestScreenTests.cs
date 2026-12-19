using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using AdamE.Oahu.Testing.Previews;
using Xunit;

namespace AdamE.Oahu.Testing.Tests;

/// <summary>
/// The test screen: a real screen over the registered exporter, whose model holds only what crossed as bytes, and whose
/// members run through the exporter with their arguments encoded.
/// </summary>
public sealed class OahuTestScreenTests
{
    private static Values Sample(Shape shape) => new(
        true, -3, long.MinValue, 1.5, "héllo 😀", DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123),
        TimeSpan.FromTicks(-12_345), new OahuColor(1, 2, 3, 4), Level.Low, shape, new Point(-1, 2), null, "a note",
        OahuList.Create<string?>("a", null, ""), OahuList.Create(OahuList.Create(1), OahuList<int>.Empty, OahuList.Create(2, 3)),
        new Node("root", OahuList.Create(new Node("leaf", OahuList<Node>.Empty))), new DateOnly(2024, 2, 29),
        new TimeOnly(23, 59, 59, 999).Add(TimeSpan.FromTicks(9_999)), DateOnly.MinValue, TimeOnly.MinValue,
        OahuList.Create(DateOnly.MaxValue, new DateOnly(1969, 12, 31)), OahuList.Create(TimeOnly.MaxValue, new TimeOnly(9, 15)),
        OahuBytes.Create([0xde, 0xad, 0xbe, 0xef]), OahuBytes.Empty, OahuList.Create(OahuBytes.Empty, OahuBytes.Create([0x00])));

    // Values.

    [Fact]
    public void Each_kind_of_value_crosses_both_ways_as_new_objects()
    {
        using var test = new OahuTestLoop();
        var viewModel = new ValuesViewModel();
        using var screen = test.Open<IValuesViewModel>(viewModel);

        Assert.Null(screen.Model.Last.Current);
        foreach (var value in new[] { Sample(new Shape.Dot()), Sample(new Shape.Circle(new Point(5, 6), 0.25)) with { Where = null, Maybe = 9, Note = null, Level = Level.High, MaybeDay = null, MaybeTime = null, Days = OahuList<DateOnly>.Empty, Content = OahuBytes.Empty, MaybeContent = null, Contents = OahuList<OahuBytes>.Empty } })
        {
            test.Run(() => screen.Model.Send(value));

            Assert.Equal(value, viewModel.Received);
            Assert.NotSame(value, viewModel.Received);
            Assert.Equal(value, screen.Model.Last.Current);
            Assert.NotSame(viewModel.Last.Current, screen.Model.Last.Current);
            Assert.NotSame(viewModel.Received!.Tree, screen.Model.Last.Current!.Tree);
        }

        Assert.Equal(2, screen.Received(model => model.Sent).Count);
        screen.Close();
        test.Finish();
    }

    // A bytes value crosses as bytes, into an array of its own, and a value that holds one shows its length alone.
    [Fact]
    public void A_bytes_value_crosses_into_bytes_of_its_own_and_shows_only_its_length()
    {
        using var test = new OahuTestLoop();
        var viewModel = new ValuesViewModel();
        using var screen = test.Open<IValuesViewModel>(viewModel);
        var sent = Sample(new Shape.Dot());

        test.Run(() => screen.Model.Send(sent));

        var shown = screen.Model.Last.Current!;
        Assert.Equal(sent.Content, shown.Content);
        Assert.True(System.Runtime.InteropServices.MemoryMarshal.TryGetArray(sent.Content.AsMemory(), out var before));
        Assert.True(System.Runtime.InteropServices.MemoryMarshal.TryGetArray(shown.Content.AsMemory(), out var after));
        Assert.NotSame(before.Array, after.Array);
        var text = shown.ToString();
        Assert.Contains("Content = OahuBytes(4 bytes), MaybeContent = OahuBytes(0 bytes)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("dead", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("222", text, StringComparison.Ordinal);
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void An_argument_the_wire_format_refuses_is_a_fault_and_runs_nothing()
    {
        using var test = new OahuTestLoop();
        var viewModel = new ValuesViewModel();
        var screen = test.Open<IValuesViewModel>(viewModel);

        var fault = Assert.Throws<OahuFaultException>(() =>
            test.Run(() => screen.Model.Send(Sample(new Shape.Dot()) with { Text = null! })));

        Assert.Contains("Values.Text is null", fault.ToString(), StringComparison.Ordinal);
        Assert.Null(viewModel.Received);
    }

    // Outside a run a member call is a run of its own, and throws the fault as any call that faults does.
    [Fact]
    public void An_argument_refused_outside_a_run_throws_the_fault()
    {
        using var test = new OahuTestLoop();
        var viewModel = new ValuesViewModel();
        var screen = test.Open<IValuesViewModel>(viewModel);

        var fault = Assert.Throws<OahuFaultException>(() => screen.Model.Send(Sample(new Shape.Dot()) with { Text = null! }));

        Assert.Contains("Values.Text is null", fault.ToString(), StringComparison.Ordinal);
        Assert.Null(viewModel.Received);
    }

    [Fact]
    public void An_awaited_call_whose_argument_is_refused_is_not_left_waiting()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        var screen = test.Open<IBoardViewModel>(viewModel);
        Task? rename = null;

        var fault = Assert.Throws<OahuFaultException>(() => test.Run(() => { rename = screen.Model.Rename(null!); }));

        Assert.Contains("Rename", fault.ToString(), StringComparison.Ordinal);
        Assert.True(rename!.IsCompletedSuccessfully);
        Assert.Equal("", viewModel.Title.Current);
    }

    // Streams.

    [Fact]
    public void A_state_shows_its_replay_at_once_and_receives_each_value_after_it()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        test.Run(() => viewModel.Count.Set(3));
        using var screen = test.Open<IBoardViewModel>(viewModel);

        Assert.Equal(3, screen.Model.Count.Current);
        test.Run(() => screen.Model.Increment());
        test.Run(() => screen.Model.Increment());

        Assert.Equal([3, 4, 5], screen.Received(model => model.Count));
        Assert.Equal(5, screen.Model.Count.Current);
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void Events_receive_each_occurrence_after_the_open_and_replay_nothing()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        test.Run(() => viewModel.Messages.Publish("before"));
        using var screen = test.Open<IBoardViewModel>(viewModel);

        Assert.Empty(screen.Received(model => model.Messages));
        test.Run(() =>
        {
            viewModel.Messages.Publish("one");
            viewModel.Messages.Publish("two");
        });

        Assert.Equal(["one", "two"], screen.Received(model => model.Messages));
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void A_keyed_list_holds_its_rows_and_receives_its_replay_then_each_batch()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        test.Run(() => viewModel.CardSource.Reconcile([new CardRow("a", "First")]));
        using var screen = test.Open<IBoardViewModel>(viewModel);

        Assert.Equal([new CardRow("a", "First")], screen.Model.Cards.Items);
        test.Run(() => screen.Model.Add("Second"));

        var batches = screen.Received(model => model.Cards);
        Assert.Equal(2, batches.Count);
        Assert.Equal([new ListOp<CardRow>.Clear(), new ListOp<CardRow>.Insert(0, new CardRow("a", "First"))], batches[0]);
        Assert.Equal([new ListOp<CardRow>.Insert(1, new CardRow("c1", "Second"))], batches[1]);
        Assert.Equal([new CardRow("a", "First"), new CardRow("c1", "Second")], screen.Model.Cards.Items);
        Assert.NotSame(viewModel.CardSource.Items[1], screen.Model.Cards.Items[1]);
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void Received_is_a_copy_taken_when_it_is_read()
    {
        using var test = new OahuTestLoop();
        using var screen = test.Open<IBoardViewModel>(new BoardViewModel());

        var before = screen.Received(model => model.Count);
        test.Run(() => screen.Model.Increment());

        Assert.Equal([0], before);
        Assert.Equal([0, 1], screen.Received(model => model.Count));
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void Received_refuses_a_stream_that_is_not_one_of_the_screens_model()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        using var screen = test.Open<IBoardViewModel>(viewModel);
        using var other = test.Open<IBoardViewModel>(new BoardViewModel());

        var own = Assert.Throws<ArgumentException>(() => screen.Received(_ => viewModel.Count));
        Assert.Throws<ArgumentException>(() => screen.Received(_ => other.Model.Count));
        Assert.Throws<ArgumentNullException>(() => screen.Received<int>(null!));

        Assert.Contains("a stream of this screen's Model", own.Message, StringComparison.Ordinal);
        screen.Close();
        other.Close();
        test.Finish();
    }

    [Fact]
    public void Subscribing_to_a_stream_of_the_model_says_to_read_what_crossed()
    {
        using var test = new OahuTestLoop();
        using var screen = test.Open<IBoardViewModel>(new BoardViewModel());

        var state = Assert.Throws<NotSupportedException>(() => screen.Model.Count.Subscribe(new Observer<int>(_ => { })));
        Assert.Throws<NotSupportedException>(() => screen.Model.Title.Subscribe(new Observer<string>(_ => { })));
        Assert.Throws<NotSupportedException>(() => screen.Model.Messages.Subscribe(new Observer<string>(_ => { })));
        Assert.Throws<NotSupportedException>(() =>
            screen.Model.Cards.Subscribe(new Observer<IReadOnlyList<ListOp<CardRow>>>(_ => { })));

        Assert.Contains("screen.Received(model => model.Count)", state.Message, StringComparison.Ordinal);
        Assert.Contains("the view model's own stream", state.Message, StringComparison.Ordinal);
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void A_record_or_union_case_with_a_second_constructor_of_the_same_names_opens()
    {
        using var test = new OahuTestLoop();
        using var screen = test.Open<IAmountsViewModel>(new AmountsViewModel());

        Assert.Equal(new Amount(12), screen.Model.Total.Current);
        Assert.Equal(new Change.By(3), screen.Model.Last.Current);
        screen.Close();
        test.Finish();
    }

    // Edits.

    [Theory]
    [InlineData("accepted", "accepted")]
    [InlineData("  changed ", "changed")]
    [InlineData("refuse", "kept")]
    public void An_edit_returns_once_its_settled_value_has_crossed(string proposed, string settled)
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        test.Run(() => viewModel.Title.Set("kept"));
        using var screen = test.Open<IBoardViewModel>(viewModel);

        string? afterEdit = null;
        test.Run(() =>
        {
            screen.Model.Title.Edit(proposed);
            afterEdit = screen.Model.Title.Current;
        });

        Assert.Equal(settled, afterEdit);
        Assert.Equal(settled, viewModel.Title.Current);
        screen.Close();
        test.Finish();
    }

    // Methods.

    [Fact]
    public void An_awaited_method_returns_after_what_it_changed_has_crossed()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        using var screen = test.Open<IBoardViewModel>(viewModel);

        IReadOnlyList<int>? afterSave = null;
        test.Run(async () =>
        {
            await screen.Model.Save();
            afterSave = screen.Received(model => model.Count);
        });

        Assert.Equal([0, 100, 101], afterSave);
        Assert.Equal(101, screen.Model.Count.Current);
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void A_method_that_fails_is_a_failure_and_its_awaited_call_still_returns()
    {
        using var test = new OahuTestLoop();
        using var screen = test.Open<IBoardViewModel>(new BoardViewModel());

        test.Run(() => screen.Model.Break());
        test.Run(() => screen.Model.Fail());

        Assert.Collection(test.TakeFailures(),
            failure => Assert.Equal("The save broke.", failure.Exception.Message),
            failure => Assert.Equal("The board broke.", failure.Exception.Message));
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void Cancelling_the_token_of_an_awaited_call_cancels_the_methods_token_and_the_call_returns()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        using var screen = test.Open<IBoardViewModel>(viewModel);
        using var cancellation = new CancellationTokenSource();

        test.Run(async () =>
        {
            var load = screen.Model.Load(cancellation.Token);
            Assert.False(load.IsCompleted);
            // The cancel reaches the method in a later pass, never inside the cancel itself.
            cancellation.Cancel();
            Assert.False(viewModel.LoadToken.IsCancellationRequested);
            await load;
        });

        Assert.True(viewModel.LoadCancelled);
        Assert.Empty(test.TakeFailures());
        screen.Close();
        test.Finish();
    }

    // A callback is an observer of the view model's own stream: a member it calls while the exporter is sending runs in
    // the core's delivery, and its change crosses after the delivery, in order.
    [Fact]
    public void A_member_called_from_an_observer_of_the_view_models_stream_crosses_after_the_delivery()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        using var screen = test.Open<IBoardViewModel>(viewModel);
        IReadOnlyList<int>? afterNestedCall = null;
        test.Run(() => viewModel.Count.Subscribe(new Observer<int>(value =>
        {
            if (value != 1)
                return;
            screen.Model.Increment();
            afterNestedCall = screen.Received(model => model.Count);
        })));

        test.Run(() => screen.Model.Increment());

        Assert.Equal([0, 1], afterNestedCall);
        Assert.Equal([0, 1, 2], screen.Received(model => model.Count));
        screen.Close();
        test.Finish();
    }

    // Feedback through such a callback is held by the core's own limit on a delivery turn's rounds.
    [Fact]
    public void Feedback_from_an_observer_of_the_view_models_stream_is_a_fault_of_the_delivery_turn()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        var screen = test.Open<IBoardViewModel>(viewModel);
        test.Run(() => viewModel.Count.Subscribe(new Observer<int>(value =>
        {
            if (value > 0)
                screen.Model.Increment();
        })));

        var fault = Assert.Throws<OahuFaultException>(() => test.Run(() => screen.Model.Increment()));

        Assert.Contains("did not settle", fault.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_contract_that_is_internal_or_nested_in_an_internal_class_opens()
    {
        using var test = new OahuTestLoop();
        using var hidden = test.Open<IHiddenViewModel>(new HiddenViewModel());
        using var panel = test.Open<HiddenPanels.IPanelViewModel>(new HiddenPanels.PanelViewModel());

        test.Run(() => hidden.Model.Increment());

        Assert.Equal(1, hidden.Model.Count.Current);
        Assert.Equal("panel", panel.Model.Name.Current);
        hidden.Close();
        panel.Close();
        test.Finish();
    }

    [Fact]
    public void Members_called_after_an_await_and_a_task_method_that_throws_at_once_report_their_failures()
    {
        using var test = new OahuTestLoop();
        using var screen = test.Open<IBoardViewModel>(new BoardViewModel());

        test.Run(async () =>
        {
            await Task.Yield();
            screen.Model.Fail();
            var rejected = screen.Model.Reject();
            Assert.True(rejected.IsCompletedSuccessfully);
            await rejected;
        });

        Assert.Collection(test.TakeFailures(),
            failure => Assert.Equal("The board broke.", failure.Exception.Message),
            failure => Assert.Equal("The board refused.", failure.Exception.Message));
        screen.Close();
        test.Finish();
    }

    // Faults.

    [Fact]
    public void A_batch_that_breaks_a_rule_is_refused_whole_as_a_fault()
    {
        using var test = new OahuTestLoop();
        var cards = new ScriptedCards();
        var screen = test.Open<IBoardViewModel>(new BoardViewModel(cards));
        test.RunAsNativeCall(() => cards.Deliver([new ListOp<CardRow>.Insert(0, new CardRow("a", "A"))]));

        var fault = Assert.Throws<OahuFaultException>(() => test.RunAsNativeCall(() => cards.Deliver(
            [new ListOp<CardRow>.Insert(1, new CardRow("b", "B")), new ListOp<CardRow>.Insert(5, new CardRow("c", "C"))])));

        Assert.Contains("Stream 3, Cards: the batch is not valid at the operation at position 1", fault.ToString(), StringComparison.Ordinal);
        Assert.Equal([new CardRow("a", "A")], screen.Model.Cards.Items);
    }

    // The close.

    // Outside a run the call runs queued work before it returns, so the token is watched before that work runs.
    [Fact]
    public void A_token_cancelled_before_a_call_outside_a_run_reaches_a_method_that_always_has_work_queued()
    {
        using var test = new OahuTestLoop { RunTimeout = TimeSpan.FromSeconds(5) };
        var viewModel = new BoardViewModel { LoadPolls = true };
        using var screen = test.Open<IBoardViewModel>(viewModel);

        var load = screen.Model.Load(new CancellationToken(true));

        Assert.True(load.IsCompletedSuccessfully);
        Assert.True(viewModel.LoadCancelled);
        Assert.Empty(test.TakeFailures());
        screen.Close();
        test.Finish();
    }

    // The test's thread calls while others do, and each of theirs is refused before it touches the waiting calls.
    [Fact]
    public void Awaited_calls_on_other_threads_are_refused_and_leave_the_waiting_calls_alone()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        using var screen = test.Open<IBoardViewModel>(viewModel);
        using var cancellation = new CancellationTokenSource();
        var load = screen.Model.Load(cancellation.Token);

        var thrown = new ConcurrentQueue<Exception?>();
        var threads = Enumerable.Range(0, 4).Select(worker => new Thread(() =>
        {
            for (var index = 0; index < 200; index++)
                thrown.Enqueue(Record.Exception(() => { _ = screen.Model.Save(); }));
        })).ToList();
        threads.ForEach(thread => thread.Start());
        for (var index = 0; index < 200; index++)
            Assert.True(screen.Model.Save().IsCompletedSuccessfully);
        threads.ForEach(thread => thread.Join());

        Assert.Equal(800, thrown.Count);
        Assert.All(thrown, refused => Assert.IsType<InvalidOperationException>(refused));
        Assert.False(load.IsCompleted);
        cancellation.Cancel();
        test.RunPosted();
        Assert.True(load.IsCompletedSuccessfully);
        Assert.Empty(test.TakeFailures());
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void The_model_of_a_closed_screen_keeps_what_crossed_and_not_the_view_model()
    {
        using var test = new OahuTestLoop();
        var (model, viewModel) = OpenAndClose(test);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(viewModel.IsAlive);
        Assert.Equal(1, model.Count.Current);
        test.Finish();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (IBoardViewModel Model, WeakReference ViewModel) OpenAndClose(OahuTestLoop test)
    {
        var viewModel = new BoardViewModel();
        var screen = test.Open<IBoardViewModel>(viewModel);
        screen.Model.Increment();
        screen.Close();
        return (screen.Model, new WeakReference(viewModel));
    }

    [Fact]
    public void Closing_cancels_the_tokens_returns_waiting_calls_and_runs_nothing_after()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        var owned = new Owned();
        var screen = test.Open<IBoardViewModel>(viewModel, owned);
        Task? load = null;
        test.Run(() => { load = screen.Model.Load(CancellationToken.None); });

        Assert.False(load!.IsCompleted);
        Assert.Equal(0, owned.Disposals);
        screen.Close();

        Assert.True(screen.IsClosed);
        Assert.True(load.IsCompletedSuccessfully);
        Assert.True(viewModel.LoadToken.IsCancellationRequested);
        Assert.Equal(1, owned.Disposals);

        test.Run(() =>
        {
            screen.Model.Increment();
            Assert.True(screen.Model.Save().IsCompletedSuccessfully);
        });
        Assert.Equal(0, viewModel.Count.Current);
        Assert.Equal(0, screen.Model.Count.Current);
        Assert.Equal([0], screen.Received(model => model.Count));

        // The cancelled load ends in a later pass, and a cancellation after the close is no failure.
        test.RunPosted();
        Assert.True(viewModel.LoadCancelled);
        Assert.Empty(test.TakeFailures());
        screen.Close();
        Assert.Equal(1, owned.Disposals);
        test.Finish();
    }

    [Fact]
    public void Finish_names_a_screen_still_open()
    {
        var test = new OahuTestLoop();
        var screen = test.Open<IBoardViewModel>(new BoardViewModel());

        var open = Assert.Throws<InvalidOperationException>(test.Finish);

        Assert.Contains("1 screen(s) still open, of contract(s) BoardViewModel", open.Message, StringComparison.Ordinal);
        screen.Close();
    }

    // The type argument is checked with the arguments, before the thread and the test loop.
    [Fact]
    public void Open_refuses_a_null_view_model_a_class_or_another_thread_and_leaves_owned_untouched()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();
        Exception? onOtherThread = null;
        Exception? classOnOtherThread = null;
        var thread = new Thread(() =>
        {
            onOtherThread = Record.Exception(() => test.Open<IBoardViewModel>(new BoardViewModel(), owned));
            classOnOtherThread = Record.Exception(() => test.Open(new BoardViewModel(), owned));
        });

        Assert.Throws<ArgumentNullException>(() => test.Open<IBoardViewModel>(null!, owned));
        var notInterface = Assert.Throws<InvalidOperationException>(() => test.Open(new BoardViewModel(), owned));
        thread.Start();
        thread.Join();
        test.Finish();
        var classAfterTheEnd = Assert.Throws<InvalidOperationException>(() => test.Open(new BoardViewModel(), owned));

        Assert.StartsWith(
            "Open takes the contract interface as its type argument", notInterface.Message, StringComparison.Ordinal);
        Assert.Equal(notInterface.Message, Assert.IsType<InvalidOperationException>(classOnOtherThread).Message);
        Assert.Equal(notInterface.Message, classAfterTheEnd.Message);
        Assert.Equal(
            "Open must be called on the thread that created the test loop.",
            Assert.IsType<InvalidOperationException>(onOtherThread).Message);
        Assert.Equal(0, owned.Disposals);
    }

    [Fact]
    public void Open_of_an_unregistered_contract_disposes_owned_and_records_what_it_throws()
    {
        using var test = new OahuTestLoop();
        var broke = new ArgumentException("Owned broke.");
        var owned = new Owned(() => throw broke);

        var thrown = Record.Exception(() => test.Open<IUnregistered>(new Child(), owned));

        Assert.IsType<InvalidOperationException>(thrown);
        Assert.Equal(1, owned.Disposals);
        var failure = Assert.Single(test.TakeFailures());
        Assert.Same(broke, failure.Exception);
        Assert.Equal(("Unregistered", null), (failure.ContractName, failure.MemberName));
        test.Finish();
    }

    // A replay the exporter cannot write faults the loop as the screen is created.
    private static ValuesViewModel Unwritable()
    {
        var viewModel = new ValuesViewModel();
        viewModel.Last.Set(Sample(new Shape.Dot()) with { Text = null! });
        return viewModel;
    }

    [Fact]
    public void Open_outside_a_run_throws_a_fault_of_the_replay_and_disposes_owned()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();

        var fault = Assert.Throws<OahuFaultException>(() => test.Open<IValuesViewModel>(Unwritable(), owned));

        Assert.Contains("Values.Text is null", fault.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, owned.Disposals);
        // Outside a run nothing ended the test loop, so Finish throws the loop's first fault too.
        Assert.Equal(fault.Message, Assert.Throws<OahuFaultException>(test.Finish).Message);
        Assert.Equal(1, owned.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_in_a_run_throws_a_fault_of_the_replay_and_records_no_screen(bool inNativeCall)
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();
        void Open() => test.Open<IValuesViewModel>(Unwritable(), owned);

        var fault = inNativeCall
            ? Assert.Throws<OahuFaultException>(() => test.RunAsNativeCall(Open))
            : Assert.Throws<OahuFaultException>(() => test.Run(Open));

        Assert.Contains("Values.Text is null", fault.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, owned.Disposals);
        // The run threw the fault, so Finish checks for screens still open, and finds none.
        test.Finish();
        Assert.Equal(1, owned.Disposals);
    }

    // Inside a native call the close waits for a later pass, and the fault ends the test loop before it comes.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_open_that_faults_leaves_nothing_subscribed(bool inNativeCall)
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel(new ScriptedCards(replays: false));
        var owned = new Owned();
        var cards = (ScriptedCards)((IBoardViewModel)viewModel).Cards;
        void Open() => test.Open<IBoardViewModel>(viewModel, owned);

        var fault = inNativeCall
            ? Assert.Throws<OahuFaultException>(() => test.RunAsNativeCall(Open))
            : Assert.Throws<OahuFaultException>(() => test.Run(Open));

        Assert.Contains("Cards, sent no value", fault.ToString(), StringComparison.Ordinal);
        Assert.False(cards.IsSubscribed);
        Assert.Equal(1, owned.Disposals);
        test.Finish();
    }

    [Fact]
    public void A_close_that_a_fault_overtakes_still_closes_the_screen()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        var owned = new Owned();
        var screen = test.Open<IBoardViewModel>(viewModel, owned);
        Task? load = null;
        test.Run(() => { load = screen.Model.Load(CancellationToken.None); });

        Assert.Throws<OahuFaultException>(() => test.RunAsNativeCall(() =>
        {
            screen.Close();
            Assert.False(screen.IsClosed);
            test.Open<IBoardViewModel>(new BoardViewModel(new ScriptedCards(replays: false)));
        }));

        Assert.True(screen.IsClosed);
        Assert.True(load!.IsCompletedSuccessfully);
        Assert.True(viewModel.LoadToken.IsCancellationRequested);
        Assert.Equal(1, owned.Disposals);
        test.Finish();
        Assert.Equal(1, owned.Disposals);
    }

    // Changes cross as the outermost native call ends, whatever the calls inside it have returned.
    [Fact]
    public void Inside_a_native_call_changes_cross_once_that_call_returns()
    {
        using var test = new OahuTestLoop();
        var screen = test.Open<IBoardViewModel>(new BoardViewModel());

        test.RunAsNativeCall(() =>
        {
            screen.Model.Title.Edit("edited");
            Assert.Equal("", screen.Model.Title.Current);
            Assert.True(screen.Model.Rename("renamed").IsCompletedSuccessfully);
            Assert.Equal("", screen.Model.Title.Current);
        });

        Assert.Equal("renamed", screen.Model.Title.Current);
        screen.Close();
        test.Finish();
    }

    private sealed class Observer<T>(Action<T> next) : IObserver<T>
    {
        public void OnNext(T value) => next(value);

        public void OnError(Exception error) => throw error;

        public void OnCompleted()
        {
        }
    }
}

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
        OahuList.Create(DateOnly.MaxValue, new DateOnly(1969, 12, 31)), OahuList.Create(TimeOnly.MaxValue, new TimeOnly(9, 15)));

    // Values.

    [Fact]
    public void Each_kind_of_value_crosses_both_ways_as_new_objects()
    {
        using var test = new OahuTestLoop();
        var viewModel = new ValuesViewModel();
        using var screen = test.Open<IValuesViewModel>(viewModel);
        var sent = 0;
        using var _ = screen.Model.Sent.Subscribe(new Observer<OahuUnit>(_ => sent++));

        Assert.Null(screen.Model.Last.Current);
        foreach (var value in new[] { Sample(new Shape.Dot()), Sample(new Shape.Circle(new Point(5, 6), 0.25)) with { Where = null, Maybe = 9, Note = null, Level = Level.High, MaybeDay = null, MaybeTime = null, Days = OahuList<DateOnly>.Empty } })
        {
            test.Run(() => screen.Model.Send(value));

            Assert.Equal(value, viewModel.Received);
            Assert.NotSame(value, viewModel.Received);
            Assert.Equal(value, screen.Model.Last.Current);
            Assert.NotSame(viewModel.Last.Current, screen.Model.Last.Current);
            Assert.NotSame(viewModel.Received!.Tree, screen.Model.Last.Current!.Tree);
        }

        Assert.Equal(2, sent);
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

    // Streams.

    [Fact]
    public void A_state_shows_its_replay_at_once_and_gives_each_new_observer_its_value_first()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        test.Run(() => viewModel.Count.Set(3));
        using var screen = test.Open<IBoardViewModel>(viewModel);

        Assert.Equal(3, screen.Model.Count.Current);
        var seen = new List<int>();
        using var subscription = screen.Model.Count.Subscribe(new Observer<int>(seen.Add));
        test.Run(() => screen.Model.Increment());

        Assert.Equal([3, 4], seen);
        Assert.Equal(4, screen.Model.Count.Current);
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void Events_deliver_what_crosses_while_subscribed_and_replay_nothing()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        using var screen = test.Open<IBoardViewModel>(viewModel);
        test.Run(() => viewModel.Messages.Publish("before"));

        var seen = new List<string>();
        using (screen.Model.Messages.Subscribe(new Observer<string>(seen.Add)))
            test.Run(() => viewModel.Messages.Publish("during"));
        test.Run(() => viewModel.Messages.Publish("after"));

        Assert.Equal(["during"], seen);
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void A_keyed_list_holds_its_rows_and_gives_a_new_observer_a_replay_then_each_batch()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        test.Run(() => viewModel.CardSource.Reconcile([new CardRow("a", "First")]));
        using var screen = test.Open<IBoardViewModel>(viewModel);

        Assert.Equal([new CardRow("a", "First")], screen.Model.Cards.Items);
        var batches = new List<IReadOnlyList<ListOp<CardRow>>>();
        using var subscription = screen.Model.Cards.Subscribe(new Observer<IReadOnlyList<ListOp<CardRow>>>(batches.Add));
        test.Run(() => screen.Model.Add("Second"));

        Assert.Equal(2, batches.Count);
        Assert.Equal([new ListOp<CardRow>.Clear(), new ListOp<CardRow>.Insert(0, new CardRow("a", "First"))], batches[0]);
        Assert.Equal([new ListOp<CardRow>.Insert(1, new CardRow("c1", "Second"))], batches[1]);
        Assert.Equal([new CardRow("a", "First"), new CardRow("c1", "Second")], screen.Model.Cards.Items);
        Assert.NotSame(viewModel.CardSource.Items[1], screen.Model.Cards.Items[1]);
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
        var seen = new List<int>();
        using var subscription = screen.Model.Count.Subscribe(new Observer<int>(seen.Add));

        int? afterSave = null;
        test.Run(async () =>
        {
            await screen.Model.Save();
            afterSave = screen.Model.Count.Current;
        });

        Assert.Equal(101, afterSave);
        Assert.Equal([0, 100, 101], seen);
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
            failure => Assert.Equal("The save broke.", failure.Message),
            failure => Assert.Equal("The board broke.", failure.Message));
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

    [Fact]
    public void An_observer_that_calls_a_member_sees_its_change_after_its_own_message()
    {
        using var test = new OahuTestLoop();
        using var screen = test.Open<IBoardViewModel>(new BoardViewModel());
        var seen = new List<int>();
        int? afterNestedCall = null;
        using var subscription = screen.Model.Count.Subscribe(new Observer<int>(value =>
        {
            seen.Add(value);
            if (value != 1)
                return;
            screen.Model.Increment();
            afterNestedCall = screen.Model.Count.Current;
        }));

        test.Run(() => screen.Model.Increment());

        Assert.Equal([0, 1, 2], seen);
        Assert.Equal(1, afterNestedCall);
        Assert.Equal(2, screen.Model.Count.Current);
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void A_new_observer_that_changes_its_state_as_it_receives_the_first_value_sees_both_once_in_order()
    {
        using var test = new OahuTestLoop();
        using var screen = test.Open<IBoardViewModel>(new BoardViewModel());
        var seen = new List<int>();
        int[]? whenTheCallReturned = null;

        using var subscription = screen.Model.Count.Subscribe(new Observer<int>(value =>
        {
            seen.Add(value);
            if (value != 0)
                return;
            screen.Model.Increment();
            whenTheCallReturned = [.. seen];
        }));

        // The change crossed during the call, and is applied once the first value's delivery has returned.
        Assert.Equal([0], whenTheCallReturned!);
        Assert.Equal([0, 1], seen);
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void A_new_observer_that_changes_its_keyed_list_as_it_receives_the_replay_sees_both_once_in_order()
    {
        using var test = new OahuTestLoop();
        using var screen = test.Open<IBoardViewModel>(new BoardViewModel());
        var batches = new List<IReadOnlyList<ListOp<CardRow>>>();

        using var subscription = screen.Model.Cards.Subscribe(new Observer<IReadOnlyList<ListOp<CardRow>>>(batch =>
        {
            batches.Add(batch);
            if (batches.Count == 1)
                screen.Model.Add("First");
        }));

        Assert.Equal(2, batches.Count);
        Assert.Equal([new ListOp<CardRow>.Clear()], batches[0]);
        Assert.Equal([new ListOp<CardRow>.Insert(0, new CardRow("c0", "First"))], batches[1]);
        screen.Close();
        test.Finish();
    }

    // As for the core's sources: disposing a subscription stops delivery to it at once, later in the same delivery too.
    [Fact]
    public void An_observer_disposed_by_an_earlier_one_in_a_delivery_is_not_called_with_it()
    {
        using var test = new OahuTestLoop();
        using var screen = test.Open<IBoardViewModel>(new BoardViewModel());
        var second = new List<int>();
        IDisposable? secondSubscription = null;
        using var first = screen.Model.Count.Subscribe(new Observer<int>(value =>
        {
            if (value == 1)
                secondSubscription!.Dispose();
        }));
        secondSubscription = screen.Model.Count.Subscribe(new Observer<int>(second.Add));

        test.Run(() => screen.Model.Increment());

        Assert.Equal([0], second);
        screen.Close();
        test.Finish();
    }

    // The core runs a close requested in a delivery after it, so the delivery reaches every observer, and then each ends.
    [Fact]
    public void A_close_requested_by_an_observer_waits_for_the_delivery_to_reach_the_rest()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        using var screen = test.Open<IBoardViewModel>(viewModel);
        var second = new List<int>();
        var ended = 0;
        using var first = screen.Model.Count.Subscribe(new Observer<int>(value =>
        {
            if (value == 1)
                screen.Close();
        }));
        using var other = screen.Model.Count.Subscribe(new Observer<int>(second.Add, () => ended++));

        test.Run(viewModel.Increment);

        Assert.True(screen.IsClosed);
        Assert.Equal([0, 1], second);
        Assert.Equal(1, ended);
        test.Finish();
    }

    [Fact]
    public void A_contract_that_is_internal_or_nested_in_an_internal_class_opens()
    {
        using var test = new OahuTestLoop();
        using var hidden = test.Open<IHiddenViewModel>(new HiddenViewModel());
        using var panel = test.Open<Panels.IPanelViewModel>(new Panels.PanelViewModel());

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
            failure => Assert.Equal("The board broke.", failure.Message),
            failure => Assert.Equal("The board refused.", failure.Message));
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

    [Fact]
    public void Closing_cancels_the_tokens_returns_waiting_calls_ends_observers_and_runs_nothing_after()
    {
        using var test = new OahuTestLoop();
        var viewModel = new BoardViewModel();
        var owned = new Owned();
        var screen = test.Open<IBoardViewModel>(viewModel, owned);
        var ended = 0;
        using var subscription = screen.Model.Count.Subscribe(new Observer<int>(_ => { }, () => ended++));
        Task? load = null;
        test.Run(() => { load = screen.Model.Load(CancellationToken.None); });

        Assert.False(load!.IsCompleted);
        Assert.Equal(0, owned.Disposals);
        screen.Close();

        Assert.True(screen.IsClosed);
        Assert.True(load.IsCompletedSuccessfully);
        Assert.True(viewModel.LoadToken.IsCancellationRequested);
        Assert.Equal(1, ended);
        Assert.Equal(1, owned.Disposals);

        test.Run(() =>
        {
            screen.Model.Increment();
            Assert.True(screen.Model.Save().IsCompletedSuccessfully);
        });
        Assert.Equal(0, viewModel.Count.Current);
        Assert.Equal(0, screen.Model.Count.Current);
        var late = new List<int>();
        screen.Model.Count.Subscribe(new Observer<int>(late.Add, () => late.Add(-1)));
        Assert.Equal([0, -1], late);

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

    [Fact]
    public void Open_refuses_a_class_or_an_unregistered_contract_and_leaves_owned_untouched()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();

        Assert.Throws<InvalidOperationException>(() => test.Open(new BoardViewModel(), owned));
        Assert.Throws<InvalidOperationException>(() => test.Open<IUnregistered>(new Child(), owned));

        Assert.Equal(0, owned.Disposals);
        test.Finish();
    }

    private sealed class Observer<T>(Action<T> next, Action? completed = null) : IObserver<T>
    {
        public void OnNext(T value) => next(value);

        public void OnError(Exception error) => throw error;

        public void OnCompleted() => completed?.Invoke();
    }
}

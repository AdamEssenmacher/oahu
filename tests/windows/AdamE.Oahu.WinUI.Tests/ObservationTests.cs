using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.WinUI.Tests;

public sealed class ObservationTests : IDisposable
{
    private readonly Queue<Action> _queue = [];
    private readonly List<Exception> _faults = [];
    private readonly List<Exception> _ended = [];
    private readonly OahuLoop _loop;

    public ObservationTests()
    {
        var host = new WinUIThreadHost(action => { _queue.Enqueue(action); return true; },
            new OahuHostOptions { OnFault = _faults.Add }, _ended.Add);
        _loop = host.CreateLoop();
    }

    public void Dispose() => _loop.Dispose();

    private sealed record Row(string Key) : IOahuKeyed;

    [Fact]
    public void Replays_share_one_initial_refresh_and_related_changes_share_the_end_of_the_turn()
    {
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var rows = new KeyedListSource<Row>();
        var snapshots = new List<(int, int, int)>();
        using var view = OahuObservations.Attach(() => snapshots.Add((count.Current, doubled.Current, rows.Items.Count)),
            group =>
            {
                group.Observe(count);
                group.Observe(doubled);
                group.Observe(rows);
                Assert.Empty(snapshots);
            });
        Assert.Equal([(1, 2, 0)], snapshots);
        Assert.Empty(_queue);
        count.Set(2);
        rows.Reconcile([new Row("A")]);
        count.Set(3);
        Assert.Single(snapshots);
        _queue.Dequeue()();
        Assert.Equal([(1, 2, 0), (3, 6, 1)], snapshots);
        Assert.Empty(_queue);
        rows.Reconcile([]);
        _queue.Dequeue()();
        Assert.Equal((3, 6, 0), snapshots.Last());
    }

    [Fact]
    public void Events_are_individual_and_an_event_can_change_a_state_in_the_same_turn()
    {
        var events = new EventSource<int>();
        var value = new EditableSource<int>(0);
        var log = new List<string>();
        using var view = OahuObservations.Attach(() => log.Add($"refresh {value.Current}"), group =>
        {
            group.Observe(value);
            group.Observe(events, n =>
            {
                log.Add($"event {n}");
                value.Edit(value.Current + n);
            });
        });
        value.Edit(1);
        events.Publish(2);
        events.Publish(2);
        _queue.Dequeue()();
        Assert.Equal(["refresh 0", "event 2", "event 2", "refresh 5"], log);
        events.Publish(0);
        _queue.Dequeue()();
        Assert.Equal("event 0", log.Last());
    }

    [Fact]
    public void Disposing_during_delivery_suppresses_pending_refresh_and_later_events_only_for_that_view()
    {
        var events = new EventSource<int>();
        var value = new StateSource<int>(0);
        int calls = 0, refreshes = 0, other = 0;
        using var first = OahuObservations.Attach(() => refreshes++, group =>
        {
            group.Observe(value);
            group.Observe(events, _ => { calls++; group.Dispose(); });
        });
        using var second = OahuObservations.Attach(() => other++, group => group.Observe(value));
        value.Set(1);
        events.Publish(0);
        events.Publish(1);
        _queue.Dequeue()();
        value.Set(2);
        _queue.Dequeue()();
        Assert.Equal((1, 1, 3), (calls, refreshes, other));
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.Observe(value));
        Assert.Throws<InvalidOperationException>(() => second.Observe(value));
    }

    [Fact]
    public void Replacing_a_view_while_its_refresh_is_pending_only_replays_the_new_model()
    {
        var old = new StateSource<int>(1);
        var replacement = new StateSource<int>(10);
        var swap = new EventSource<int>();
        var shown = new List<int>();
        OahuObservations? next = null;
        using var first = OahuObservations.Attach(() => shown.Add(old.Current), group =>
        {
            group.Observe(old);
            group.Observe(swap, _ =>
            {
                group.Dispose();
                next = OahuObservations.Attach(() => shown.Add(replacement.Current),
                    view => view.Observe(replacement));
            });
        });
        old.Set(2);
        swap.Publish(1);
        _queue.Dequeue()();
        using var second = next;
        old.Set(3);
        replacement.Set(11);
        _queue.Dequeue()();
        Assert.Equal([1, 10, 11], shown);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Failed_setup_or_initial_refresh_unsubscribes(bool failInSetup)
    {
        var events = new EventSource<int>();
        int calls = 0;
        var error = new InvalidOperationException();
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() =>
            OahuObservations.Attach(() => throw error, group =>
            {
                group.Observe(events, _ => calls++);
                if (failInSetup) throw error;
            })));
        events.Publish(1);
        while (_queue.TryDequeue(out var work)) work();
        Assert.Equal(0, calls);
    }

    [Fact]
    public void A_refresh_can_schedule_another_turn_and_disposal_must_stay_on_the_ui_thread()
    {
        var value = new StateSource<int>(0);
        var snapshots = new List<int>();
        using var view = OahuObservations.Attach(() =>
        {
            snapshots.Add(value.Current);
            if (value.Current == 1) value.Set(2);
        }, group => group.Observe(value));
        Exception? error = null;
        var worker = new Thread(() => error = Record.Exception(view.Dispose));
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
        Assert.IsType<InvalidOperationException>(error);
        value.Set(1);
        _queue.Dequeue()();
        Assert.Equal([0, 1], snapshots);
        _queue.Dequeue()();
        Assert.Equal([0, 1, 2], snapshots);
    }

    [Fact]
    public void A_throwing_refresh_after_delivery_reaches_the_host_fault_handler()
    {
        var value = new StateSource<int>(0);
        var error = new ArithmeticException();
        using var view = OahuObservations.Attach(() =>
        {
            if (value.Current != 0) throw error;
        }, group => group.Observe(value));
        value.Set(1);
        _queue.Dequeue()();
        Assert.Same(error, Assert.Single(_faults));
        Assert.Same(error, Assert.Single(_ended));
    }
}

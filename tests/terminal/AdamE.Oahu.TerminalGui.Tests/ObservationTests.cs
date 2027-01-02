using Xunit;

namespace AdamE.Oahu.TerminalGui.Tests;

/// <summary>One view's group of observations: which deliveries share a refresh, and when it stops.</summary>
public sealed class ObservationTests
{
    private sealed record Row(string Key) : IOahuKeyed;

    [Fact]
    public void Replays_share_one_initial_refresh_and_related_changes_share_the_end_of_the_turn() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var count = new StateSource<int>(1);
        var doubled = OahuState.Derive(count, value => value * 2);
        var rows = new KeyedListSource<Row>();
        var snapshots = new List<(int, int, int)>();
        using var view = OahuObservations.Attach(
            () => snapshots.Add((count.Current, doubled.Current, rows.Items.Count)),
            group =>
            {
                group.Observe(count);
                group.Observe(doubled);
                group.Observe(rows);
                Assert.Empty(snapshots);
            });
        Assert.Equal([(1, 2, 0)], snapshots);

        count.Set(2);
        rows.Reconcile([new Row("A")]);
        count.Set(3);
        Assert.Single(snapshots);
        host.Pump();
        Assert.Equal([(1, 2, 0), (3, 6, 1)], snapshots);
        host.Pump();
        Assert.Equal(2, snapshots.Count);

        rows.Reconcile([]);
        host.Pump();
        Assert.Equal((3, 6, 0), snapshots.Last());
    });

    [Fact]
    public void An_events_handler_runs_when_the_turn_has_returned_and_what_it_changes_is_delivered_in_the_next_pass() =>
        UiThread.Run(() =>
        {
            using var host = new ManualHost();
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

            // The handlers run for each occurrence, before the turn's refresh, which shows what they left.
            host.Pump();
            Assert.Equal(["refresh 0", "event 2", "event 2", "refresh 5"], log);

            // Their edits are a turn of their own.
            host.Pump();
            Assert.Equal(["refresh 0", "event 2", "event 2", "refresh 5", "refresh 5"], log);

            events.Publish(0);
            host.Pump();
            Assert.Equal("event 0", log.Last());
            Assert.Equal(6, log.Count);
            Assert.Empty(host.Ended);
        });

    [Fact]
    public void An_events_handler_runs_outside_the_loops_turn_so_a_session_it_begins_hears_the_loop() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var events = new EventSource<string>();
        var count = new StateSource<int>(0);
        var behind = new List<int>();
        var inDialog = new List<int>();
        var handled = new List<string>();
        using var view = OahuObservations.Attach(() => behind.Add(count.Current), group =>
        {
            group.Observe(count);
            group.Observe(events, occurrence =>
            {
                handled.Add(occurrence);
                if (occurrence != "Oops")
                    return;

                // What a handler that shows a dialog does: the dialog's views observe, and its session iterates the
                // main loop, which runs passes of the host's queue, until the dialog closes.
                using var dialog = OahuObservations.Attach(() => inDialog.Add(count.Current), inner => inner.Observe(count));

                // The session's first pass runs what waited behind this handler: the second occurrence's handler,
                // and the refresh of the view behind the dialog.
                host.Pump();
                Assert.Equal(["Oops", "Again"], handled);
                Assert.Equal([0, 1], behind);

                count.Set(7);
                Assert.Equal([1], inDialog);
                host.Pump();
                Assert.Equal([1, 7], inDialog);
                Assert.Equal([0, 1, 7], behind);
            });
        });
        count.Set(1);
        events.Publish("Oops");
        events.Publish("Again");
        host.Pump();
        Assert.Empty(host.Ended);
        Assert.Equal([1, 7], inDialog);
        Assert.Equal([0, 1, 7], behind);
        Assert.Equal(["Oops", "Again"], handled);
    });

    [Fact]
    public void Disposing_during_delivery_suppresses_the_pending_refresh_and_later_events_only_for_that_view() =>
        UiThread.Run(() =>
        {
            using var host = new ManualHost();
            var events = new EventSource<int>();
            var value = new StateSource<int>(0);
            int calls = 0, refreshes = 0, other = 0;
            using var first = OahuObservations.Attach(() => refreshes++, group =>
            {
                group.Observe(value);
                group.Observe(events, _ =>
                {
                    calls++;
                    group.Dispose();
                });
            });
            using var second = OahuObservations.Attach(() => other++, group => group.Observe(value));
            value.Set(1);
            events.Publish(0);
            events.Publish(1);
            host.Pump();
            value.Set(2);
            host.Pump();
            Assert.Equal((1, 1, 3), (calls, refreshes, other));

            first.Dispose();
            Assert.Throws<ObjectDisposedException>(() => first.Observe(value));
            Assert.Throws<InvalidOperationException>(() => second.Observe(value));
        });

    [Fact]
    public void Replacing_a_view_while_its_refresh_is_pending_only_replays_the_new_model() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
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
                next = OahuObservations.Attach(
                    () => shown.Add(replacement.Current), view => view.Observe(replacement));
            });
        });
        old.Set(2);
        swap.Publish(1);
        host.Pump();
        using var second = next;
        old.Set(3);
        replacement.Set(11);
        host.Pump();
        Assert.Equal([1, 10, 11], shown);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Failed_setup_or_initial_refresh_unsubscribes(bool failInSetup) => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var events = new EventSource<int>();
        var calls = 0;
        var error = new InvalidOperationException();
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() =>
            OahuObservations.Attach(() => throw error, group =>
            {
                group.Observe(events, _ => calls++);
                if (failInSetup)
                    throw error;
            })));
        events.Publish(1);
        host.Pump();
        host.Pump();
        Assert.Equal(0, calls);
    });

    [Fact]
    public void A_refresh_can_schedule_another_turn_and_disposal_must_stay_on_the_ui_thread() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var value = new StateSource<int>(0);
        var snapshots = new List<int>();
        using var view = OahuObservations.Attach(() =>
        {
            snapshots.Add(value.Current);
            if (value.Current == 1)
                value.Set(2);
        }, group => group.Observe(value));

        Exception? error = null;
        var worker = new Thread(() => error = Record.Exception(view.Dispose));
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
        Assert.IsType<InvalidOperationException>(error);

        value.Set(1);
        host.Pump();
        Assert.Equal([0, 1], snapshots);
        host.Pump();
        Assert.Equal([0, 1, 2], snapshots);
    });

    [Fact]
    public void A_throwing_refresh_after_delivery_reaches_the_host_fault_handler() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var value = new StateSource<int>(0);
        var error = new ArithmeticException();
        using var view = OahuObservations.Attach(() =>
        {
            if (value.Current != 0)
                throw error;
        }, group => group.Observe(value));
        value.Set(1);
        host.Pump();
        Assert.Same(error, Assert.Single(host.Faults));
        Assert.Same(error, Assert.Single(host.Ended).Cause);
    });

    [Fact]
    public void A_source_that_delivers_outside_the_hosts_queue_refreshes_at_once() => UiThread.Run(() =>
    {
        // No host: a view attached in a unit test of its own, whose source calls its observers directly.
        var source = new Direct();
        var refreshes = 0;
        using var view = OahuObservations.Attach(() => refreshes++, group => group.Observe(source));
        Assert.Equal(1, refreshes);
        source.Set(5);
        Assert.Equal(2, refreshes);
    });

    private sealed class Direct : IOahuState<int>
    {
        private IObserver<int>? _observer;

        public int Current { get; private set; }

        public IDisposable Subscribe(IObserver<int> observer)
        {
            _observer = observer;
            observer.OnNext(Current);
            return new Cleanup(() => _observer = null);
        }

        internal void Set(int value)
        {
            Current = value;
            _observer?.OnNext(value);
        }
    }
}

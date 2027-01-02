using System.Collections.Specialized;
using Terminal.Gui.Views;
using Xunit;

namespace AdamE.Oahu.TerminalGui.Tests;

/// <summary>The keyed-list data source: whole batches, rows' text, and what follows a row's key.</summary>
public sealed class ListSourceTests
{
    private sealed record Row(string Key, string Text) : IOahuKeyed;

    private static Row[] Rows(params string[] keys) => [.. keys.Select(key => new Row(key, key.ToLowerInvariant()))];

    [Fact]
    public void The_replay_fills_the_rows_before_the_view_first_asks_and_each_batch_is_one_change() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var rows = new KeyedListSource<Row>();
        rows.Reconcile(Rows("A", "B"));
        host.Pump();
        using var view = new ListView();
        using var source = OahuListSource<Row>.Bind(view, rows, row => row.Text);
        Assert.Same(source, view.Source);
        Assert.Equal(["a", "b"], source.ToList().Cast<string>());
        Assert.Equal(Rows("A", "B"), source.Rows);

        var changes = new List<(NotifyCollectionChangedAction Action, int Count)>();
        source.CollectionChanged += (_, e) => changes.Add((e.Action, source.Count));
        var before = source.Rows;
        rows.Apply(
        [
            new ListOp<Row>.Insert(2, new Row("C", "c")),
            new ListOp<Row>.Move(2, 0),
            new ListOp<Row>.Replace(1, new Row("A", "first")),
            new ListOp<Row>.Remove(2),
        ]);
        Assert.Empty(changes);
        host.Pump();

        // One change for the four operations, raised when all of them had been applied.
        Assert.Equal([(NotifyCollectionChangedAction.Reset, 2)], changes);
        Assert.Equal(["c", "first"], source.ToList().Cast<string>());
        Assert.Equal([new Row("C", "c"), new Row("A", "first")], source.Rows);
        Assert.Equal(Rows("A", "B"), before);
        Assert.Equal(5, source.MaxItemLength);
        Assert.Empty(host.Ended);
    });

    [Fact]
    public void A_batch_that_is_not_valid_changes_nothing_and_is_a_fault() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var list = new Scripted<Row>();
        using var view = new ListView();
        using var source = OahuListSource<Row>.Bind(view, list, row => row.Text);
        list.Send(new ListOp<Row>.Insert(0, new Row("A", "a")), new ListOp<Row>.Insert(1, new Row("B", "b")));
        var changes = 0;
        source.CollectionChanged += (_, _) => changes++;
        var before = source.Rows;

        // The first two operations are valid. The third inserts a key the list already has.
        var error = Assert.Throws<InvalidOperationException>(() => list.Send(
            new ListOp<Row>.Remove(0),
            new ListOp<Row>.Insert(1, new Row("C", "c")),
            new ListOp<Row>.Insert(0, new Row("B", "again"))));
        Assert.Contains("Operation 2 of 3", error.Message, StringComparison.Ordinal);
        Assert.Contains("keeps the rows it had", error.Message, StringComparison.Ordinal);
        Assert.Same(before, source.Rows);
        Assert.Equal(["a", "b"], source.ToList().Cast<string>());
        Assert.Equal(0, changes);

        foreach (var batch in new ListOp<Row>[][]
        {
            [new ListOp<Row>.Remove(2)],
            [new ListOp<Row>.Insert(3, new Row("C", "c"))],
            [new ListOp<Row>.Move(0, 2)],
            [new ListOp<Row>.Replace(0, new Row("B", "b"))],
            [new ListOp<Row>.Clear(), new ListOp<Row>.Remove(0)],
            [null!],
        })
        {
            Assert.Throws<InvalidOperationException>(() => list.Send(batch));
            Assert.Same(before, source.Rows);
        }

        Assert.Equal(0, changes);
    });

    [Fact]
    public void A_keyed_list_that_delivers_a_batch_that_is_not_valid_faults_the_loop() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var events = new EventSource<int>();
        var list = new Scripted<Row>();
        using var view = new ListView();
        using var source = OahuListSource<Row>.Bind(view, list, row => row.Text);
        // The delivery of an event stands in for the loop's delivery of the batch.
        using var relay = events.Subscribe(new Observer<int>(_ => list.Send(new ListOp<Row>.Remove(0))));
        events.Publish(0);
        host.Pump();

        var fault = Assert.IsType<InvalidOperationException>(Assert.Single(host.Faults));
        Assert.Same(fault, Assert.Single(host.Ended).Cause);
        Assert.Empty(source.Rows);
    });

    [Fact]
    public void The_selection_and_the_marks_follow_their_rows() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var rows = new KeyedListSource<Row>();
        using var view = new ListView();
        using var source = OahuListSource<Row>.Bind(view, rows, row => row.Text);
        Assert.Null(view.SelectedItem);
        rows.Reconcile(Rows("A", "B", "C", "D"));
        host.Pump();
        Assert.Null(view.SelectedItem);

        view.SelectedItem = 1;
        source.SetMark(1, true);
        source.SetMark(3, true);
        source.SetMark(9, true);
        Assert.False(source.IsMarked(0));
        Assert.True(source.IsMarked(1));
        Assert.False(source.IsMarked(-1));

        // B moves to the end, and a row is inserted above.
        rows.Reconcile(Rows("Z", "A", "C", "D", "B"));
        host.Pump();
        Assert.Equal(4, view.SelectedItem);
        Assert.Equal([false, false, false, true, true], Enumerable.Range(0, 5).Select(source.IsMarked));

        // The selected row goes: the row that takes its index is selected, and a mark does not pass to another row.
        rows.Reconcile(Rows("Z", "A", "C", "D"));
        host.Pump();
        Assert.Equal(3, view.SelectedItem);
        Assert.Equal([false, false, false, true], Enumerable.Range(0, 4).Select(source.IsMarked));
        rows.Reconcile(Rows("Z", "A", "C", "D", "B"));
        host.Pump();
        Assert.False(source.IsMarked(4));
        source.SetMark(3, false);
        Assert.False(source.IsMarked(3));

        rows.Reconcile([]);
        host.Pump();
        Assert.Null(view.SelectedItem);
        Assert.Equal(0, source.Count);
        Assert.Equal(0, source.MaxItemLength);
    });

    [Fact]
    public void A_batch_raises_the_selection_event_once_for_the_row_that_stays_selected() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var rows = new KeyedListSource<Row>();
        using var view = new ListView();
        using var source = OahuListSource<Row>.Bind(view, rows, row => row.Text);
        rows.Reconcile(Rows("A", "B", "C", "D", "E"));
        host.Pump();
        view.SelectedItem = 2;

        // What an app does with the event: it reads the row at the index it is given.
        var selected = new List<string>();
        view.ValueChanged += (_, e) => selected.Add(e.NewValue is { } index ? source.Rows[index].Key : "none");

        // C moves to the top of a shorter list, whose last index is below the one C had.
        rows.Reconcile(Rows("C", "A"));
        host.Pump();
        Assert.Equal(0, view.SelectedItem);
        Assert.Equal(["C"], selected);

        // The selected row keeps its index: no event.
        rows.Reconcile(Rows("C", "A", "B"));
        host.Pump();
        Assert.Equal(["C"], selected);

        // The selected row goes and the row that takes its index is selected. The index is the same, so the list
        // view raises no event.
        rows.Reconcile(Rows("A", "B"));
        host.Pump();
        Assert.Equal(0, view.SelectedItem);
        Assert.Equal(["C"], selected);

        rows.Reconcile([]);
        host.Pump();
        Assert.Null(view.SelectedItem);
        Assert.Equal("none", selected.Last());
        Assert.Empty(host.Ended);
    });

    [Fact]
    public void A_rows_text_is_read_once_when_the_row_arrives_and_shown_printable() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var rows = new KeyedListSource<Row>();
        var calls = new List<string>();
        using var view = new ListView();
        using var source = OahuListSource<Row>.Bind(view, rows, row =>
        {
            calls.Add(row.Key);
            return row.Text;
        });
        rows.Reconcile([new Row("A", "one\ttwo\nthree"), new Row("B", "日本"), new Row("C", "\u001b[2J\u007f\u0085")]);
        host.Pump();
        Assert.Equal(["A", "B", "C"], calls);

        var texts = source.ToList().Cast<string>().ToArray();
        Assert.Equal("one\u2409two\u240athree", texts[0]);
        Assert.Equal("日本", texts[1]);
        Assert.DoesNotContain(texts[2], char.IsControl);
        Assert.EndsWith("[2J", texts[2][..4], StringComparison.Ordinal);
        Assert.Equal(13, source.MaxItemLength);

        // A move and an unchanged row ask for no text again.
        rows.Reconcile([new Row("B", "日本"), new Row("A", "one\ttwo\nthree")]);
        host.Pump();
        Assert.Equal(["A", "B", "C"], calls);
        rows.Reconcile([new Row("B", "two"), new Row("A", "one\ttwo\nthree")]);
        host.Pump();
        Assert.Equal(["A", "B", "C", "B"], calls);
    });

    [Fact]
    public void A_disposed_source_keeps_its_rows_and_stops_following_the_list() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var rows = new KeyedListSource<Row>();
        rows.Reconcile(Rows("A"));
        using var view = new ListView();
        var source = OahuListSource<Row>.Bind(view, rows, row => row.Text);
        var changes = 0;
        source.CollectionChanged += (_, _) => changes++;

        source.Dispose();
        source.Dispose();
        rows.Reconcile(Rows("A", "B"));
        host.Pump();
        Assert.Equal(Rows("A"), source.Rows);
        Assert.Equal(0, changes);
        Assert.Empty(host.Ended);
    });

    [Fact]
    public void A_suspended_source_applies_batches_without_raising_the_change() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var rows = new KeyedListSource<Row>();
        using var view = new ListView();
        using var source = OahuListSource<Row>.Bind(view, rows, row => row.Text);
        var changes = 0;
        source.CollectionChanged += (_, _) => changes++;
        source.SuspendCollectionChangedEvent = true;
        rows.Reconcile(Rows("A"));
        host.Pump();
        Assert.Equal((1, 0), (source.Count, changes));
        source.SuspendCollectionChangedEvent = false;
        rows.Reconcile(Rows("A", "B"));
        host.Pump();
        Assert.Equal((2, 1), (source.Count, changes));
    });

    [Fact]
    public void Binding_checks_its_arguments() => UiThread.Run(() =>
    {
        using var view = new ListView();
        var rows = new KeyedListSource<Row>();
        Assert.Throws<ArgumentNullException>(() => OahuListSource<Row>.Bind(null!, rows, row => row.Text));
        Assert.Throws<ArgumentNullException>(() => OahuListSource<Row>.Bind(view, null!, row => row.Text));
        Assert.Throws<ArgumentNullException>(() => OahuListSource<Row>.Bind(view, rows, null!));
        Assert.Null(view.Source);
    });

    /// <summary>A keyed list that sends exactly the batches a test gives it, valid or not, as it is told to.</summary>
    private sealed class Scripted<T> : IOahuKeyedList<T> where T : IOahuKeyed
    {
        private IObserver<IReadOnlyList<ListOp<T>>>? _observer;

        public IReadOnlyList<T> Items => [];

        public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<T>>> observer)
        {
            _observer = observer;
            observer.OnNext([new ListOp<T>.Clear()]);
            return new Cleanup(() => _observer = null);
        }

        internal void Send(params ListOp<T>[] batch) => _observer?.OnNext(batch);
    }
}

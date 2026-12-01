using AdamE.Oahu.Tests.Loop;
using Xunit;
using Batch = System.Collections.Generic.IReadOnlyList<AdamE.Oahu.ListOp<AdamE.Oahu.Tests.Sources.KeyedListSourceTests.Row>>;
using Op = AdamE.Oahu.ListOp<AdamE.Oahu.Tests.Sources.KeyedListSourceTests.Row>;
using Row = AdamE.Oahu.Tests.Sources.KeyedListSourceTests.Row;

namespace AdamE.Oahu.Tests.Sources;

public sealed class KeyedListReconcileTests
{
    private static readonly Row A = new("a", "A");
    private static readonly Row B = new("b", "B");
    private static readonly Row C = new("c", "C");
    private static readonly Row D = new("d", "D");
    private static readonly Row E = new("e", "E");

    [Fact]
    public void An_empty_list_is_filled_by_inserts()
    {
        using var list = new Observed();
        var source = list.Source;

        source.Reconcile([A, B]);

        Assert.Equal([A, B], source.Items);
        Assert.Equal([new Op.Insert(0, A), new Op.Insert(1, B)], Assert.Single(list.Batches()));
    }

    [Fact]
    public void Rows_that_are_the_lists_rows_already_change_and_deliver_nothing()
    {
        using var list = new Observed(A, B, C);
        var source = list.Source;
        var before = source.Items;

        source.Reconcile([new Row("a", "A"), B, C]);

        Assert.Same(before, source.Items);
        Assert.Empty(list.Batches());
    }

    [Fact]
    public void A_row_whose_key_is_gone_is_removed_and_a_new_one_inserted()
    {
        using var list = new Observed(A, B, C);
        var source = list.Source;

        source.Reconcile([A, D, C]);

        Assert.Equal([A, D, C], source.Items);
        Assert.Equal([new Op.Remove(1), new Op.Insert(1, D)], Assert.Single(list.Batches()));
    }

    [Fact]
    public void A_kept_row_whose_value_differs_is_replaced_and_an_equal_one_is_not()
    {
        using var list = new Observed(A, B);
        var source = list.Source;
        var changed = B with { Text = "Changed" };

        source.Reconcile([new Row("a", "A"), changed]);

        Assert.Equal([new Op.Replace(1, changed)], Assert.Single(list.Batches()));
    }

    [Fact]
    public void With_no_key_in_common_the_batch_is_a_clear_and_the_inserts()
    {
        using var list = new Observed(A, B);
        var source = list.Source;

        source.Reconcile([C, D]);

        Assert.Equal([new Op.Clear(), new Op.Insert(0, C), new Op.Insert(1, D)], Assert.Single(list.Batches()));
    }

    [Fact]
    public void No_rows_clear_the_list()
    {
        using var list = new Observed(A, B);
        var source = list.Source;

        source.Reconcile([]);

        Assert.Empty(source.Items);
        Assert.Equal([new Op.Clear()], Assert.Single(list.Batches()));
    }

    [Fact]
    public void A_row_moved_from_one_end_to_the_other_is_one_move()
    {
        using (var toEnd = new Observed(A, B, C, D, E))
        {
            toEnd.Source.Reconcile([B, C, D, E, A]);
            Assert.Equal([new Op.Move(0, 4)], Assert.Single(toEnd.Batches()));
        }

        using (var toStart = new Observed(A, B, C, D, E))
        {
            toStart.Source.Reconcile([E, A, B, C, D]);
            Assert.Equal([new Op.Move(4, 0)], Assert.Single(toStart.Batches()));
        }
    }

    [Fact]
    public void A_large_reversal_applies_one_move_for_each_row_but_one()
    {
        var rows = Enumerable.Range(0, 1025).Select(i => new Row($"k{i}", "")).ToArray();
        var reversed = rows.Reverse().ToArray();
        using var list = new Observed(rows);

        list.Source.Reconcile(reversed);

        var batch = Assert.Single(list.Batches());
        Assert.Equal(rows.Length - 1, batch.Count);
        Assert.All(batch, operation => Assert.IsType<Op.Move>(operation));
        var held = rows.ToList();
        Apply(held, batch);
        Assert.Equal(reversed, held);
        Assert.Equal(reversed, list.Source.Items);
    }

    [Fact]
    public void A_kept_row_is_moved_and_replaced_and_never_removed_and_inserted()
    {
        using var list = new Observed(A, B, C, D);
        var source = list.Source;
        var changed = A with { Text = "Changed" };

        source.Reconcile([E, D, changed, B]);

        Assert.Equal([E, D, changed, B], source.Items);
        var batch = Assert.Single(list.Batches());
        Assert.Equal([E], batch.OfType<Op.Insert>().Select(insert => insert.Item));
        Assert.Single(batch.OfType<Op.Remove>());
        Assert.Equal([new Op.Replace(2, changed)], batch.OfType<Op.Replace>());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Random_lists_end_as_given_with_kept_rows_only_moved_or_replaced(int seed)
    {
        var random = new Random(seed);
        for (var round = 0; round < 200; round++)
        {
            var old = RandomRows(random, random.Next(0, 12));
            var next = RandomRows(random, random.Next(0, 12));
            using var list = new Observed([.. old]);
            var source = list.Source;
            var held = new List<Row>(old);

            source.Reconcile(next);

            Assert.Equal(next, source.Items);
            var delivered = list.Batches();
            var batch = delivered.Count == 0 ? [] : Assert.Single(delivered);
            Apply(held, batch);
            Assert.Equal(next, held);

            // A kept row keeps its identity: only the new rows are inserted, and only the rows that are gone removed.
            var oldKeys = old.Select(row => row.Key).ToHashSet();
            var nextKeys = next.Select(row => row.Key).ToHashSet();
            var inserted = batch.OfType<Op.Insert>().Select(insert => insert.Item.Key).ToList();
            Assert.Equal(nextKeys.Except(oldKeys).Order(), inserted.Order());
            if (!batch.OfType<Op.Clear>().Any())
                Assert.Equal(oldKeys.Except(nextKeys).Count(), batch.OfType<Op.Remove>().Count());
        }
    }

    [Fact]
    public void Rows_that_are_not_valid_throw_and_change_nothing()
    {
        using var list = new Observed(A);
        var source = list.Source;
        var before = source.Items;

        Assert.Throws<ArgumentNullException>(() => source.Reconcile(null!));
        var nullRow = Assert.Throws<ArgumentException>(() => source.Reconcile([B, null!]));
        var nullKey = Assert.Throws<ArgumentException>(() => source.Reconcile([new Row(null!, "No key")]));
        var nul = Assert.Throws<ArgumentException>(() => source.Reconcile([new Row("k\0", "Nul")]));
        var lone = Assert.Throws<ArgumentException>(() => source.Reconcile([new Row("k\uD800", "Lone")]));
        var twice = Assert.Throws<ArgumentException>(() => source.Reconcile([B, C, new Row("b", "Again")]));

        Assert.All([nullRow, nullKey, nul, lone, twice], thrown => Assert.Equal("rows", thrown.ParamName));
        Assert.Contains("position 2", twice.Message);
        Assert.Same(before, source.Items);
        Assert.Empty(list.Batches());
    }

    [Fact]
    public void Off_the_loops_thread_it_is_a_fault_whatever_the_rows_are_and_changes_nothing()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<Row>();
        source.Apply([new Op.Insert(0, A)]);
        var enumerated = false;

        var change = OtherThread.Catch(() => source.Reconcile([B]));
        var same = OtherThread.Catch(() => source.Reconcile(Rows()));

        Assert.IsType<OahuFaultException>(change);
        Assert.IsType<OahuFaultException>(same);
        Assert.False(enumerated);
        Assert.Equal([A], source.Items);

        IEnumerable<Row> Rows()
        {
            enumerated = true;
            yield return A;
        }
    }

    [Fact]
    public void On_a_thread_with_no_loop_before_binding_it_changes_the_rows()
    {
        var source = new KeyedListSource<Row>();

        OtherThread.Run(() => source.Reconcile([A, B]));

        Assert.Equal([A, B], source.Items);
    }

    [Fact]
    public void Before_binding_no_other_thread_changes_the_rows_between_working_out_the_batch_and_applying_it()
    {
        var source = new KeyedListSource<PausingRow>();
        using var comparing = new ManualResetEventSlim();
        using var moved = new ManualResetEventSlim();
        var first = new PausingRow("a", null);
        var second = new PausingRow("b", null);
        source.Apply([new ListOp<PausingRow>.Insert(0, first), new ListOp<PausingRow>.Insert(1, second)]);

        // The reconcile compares the kept row, and waits there for the other thread's move to get through. It must
        // not: the batch worked out for [a, b], a remove at 0, would then remove the wrong row.
        var movedDuringReconcile = false;
        var pausing = new PausingRow("b", () =>
        {
            comparing.Set();
            movedDuringReconcile = moved.Wait(TimeSpan.FromMilliseconds(250));
        });
        Exception? moveThrew = null;
        var mover = new Thread(() =>
        {
            if (!comparing.Wait(TimeSpan.FromSeconds(30)))
                return;
            moveThrew = Record.Exception(() => source.Apply([new ListOp<PausingRow>.Move(0, 1)]));
            moved.Set();
        })
        {
            IsBackground = true,
        };
        mover.Start();

        OtherThread.Run(() => source.Reconcile([pausing]));
        Assert.True(mover.Join(TimeSpan.FromSeconds(30)));

        // The move waited for the reconcile, and then was not valid for the one row left.
        Assert.False(movedDuringReconcile);
        Assert.IsType<ArgumentException>(moveThrew);
        Assert.Equal("b", Assert.Single(source.Items).Key);
    }

    [Fact]
    public void A_row_whose_Equals_changes_the_source_during_Reconcile_is_refused_and_nothing_changes()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<PausingRow>();
        var first = new PausingRow("a", null);
        var second = new PausingRow("b", null);
        source.Apply([new ListOp<PausingRow>.Insert(0, first), new ListOp<PausingRow>.Insert(1, second)]);
        var meddling = new PausingRow("b", () => source.Apply([new ListOp<PausingRow>.Move(0, 1)]));

        Assert.Throws<InvalidOperationException>(() => source.Reconcile([meddling]));

        Assert.Equal(["a", "b"], source.Items.Select(row => row.Key));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rows_are_not_checked_or_compared_off_the_loops_thread_when_the_source_was_bound_while_they_were_read(
        bool withNullRow)
    {
        // Filled before this thread has a loop, so the source is unbound when the worker starts.
        var source = new KeyedListSource<PausingRow>();
        source.Apply([new ListOp<PausingRow>.Insert(0, new PausingRow("a", null))]);
        using var host = new LoopHarness();
        var compared = false;
        using var reading = new ManualResetEventSlim();
        using var bound = new ManualResetEventSlim();

        IEnumerable<PausingRow> Rows()
        {
            reading.Set();
            Assert.True(bound.Wait(TimeSpan.FromSeconds(30)));
            yield return new PausingRow("a", () => compared = true);
            if (withNullRow)
                yield return null!;
        }

        Exception? thrown = null;
        var worker = new Thread(() => thrown = Record.Exception(() => source.Reconcile(Rows())))
        {
            IsBackground = true,
        };

        // The worker reads the rows while the source is unbound; this thread binds it before the worker goes on.
        worker.Start();
        Assert.True(reading.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        using var subscription = source.Subscribe(new RecordingObserver<IReadOnlyList<ListOp<PausingRow>>>());
        bound.Set();
        Assert.True(worker.Join(TimeSpan.FromSeconds(30)));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.False(compared);
    }

    [Fact]
    public void Before_binding_the_source_is_not_bound_while_the_rows_are_checked()
    {
        var source = new KeyedListSource<SlowKeyRow>();
        using var host = new LoopHarness();
        using var checking = new ManualResetEventSlim();
        using var subscribed = new ManualResetEventSlim();
        var subscribedDuringCheck = false;
        var once = 0;
        var row = new SlowKeyRow("a", () =>
        {
            if (Interlocked.Exchange(ref once, 1) == 1)
                return;
            checking.Set();
            subscribedDuringCheck = subscribed.Wait(TimeSpan.FromMilliseconds(250));
        });
        Exception? thrown = null;
        var worker = new Thread(() => thrown = Record.Exception(() => source.Reconcile([row])))
        {
            IsBackground = true,
        };
        worker.Start();
        Assert.True(checking.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        // The subscribe binds the source, so it waits for the reconcile, and its observer receives the row.
        var observer = new RecordingObserver<IReadOnlyList<ListOp<SlowKeyRow>>>();
        using var subscription = source.Subscribe(observer);
        subscribed.Set();
        Assert.True(worker.Join(TimeSpan.FromSeconds(30)));

        Assert.False(subscribedDuringCheck);
        Assert.Null(thrown);
        Assert.Equal(2, Assert.Single(observer.Values).Count);
        Assert.Empty(host.Sink.Faults);
    }

    public enum Use
    {
        Apply,
        ApplyThenClear,
        Reconcile,
        Subscribe,
    }

    // Every way a row's own code can use its source while the source works with that row, from Apply and from
    // Reconcile, on a source that is bound and on one that is not. The row is one the list has already, so its key is
    // read as the batch is worked out and as it is checked, and it tries at every read. Each try is refused, the batch
    // that ran the row's code is the only change, and the source and its observer hold the same rows afterwards.
    [Theory]
    [CombinatorialLike]
    public void A_row_whose_Key_uses_the_source_during_a_batch_is_refused_and_nothing_else_changes(
        Use use, bool reconcile, bool bound)
    {
        var source = new KeyedListSource<SlowKeyRow>();
        var other = new SlowKeyRow("b", null);
        var late = new RecordingObserver<IReadOnlyList<ListOp<SlowKeyRow>>>();
        var armed = false;
        var refusals = new List<Exception?>();
        var kept = new SlowKeyRow("a", () =>
        {
            if (!armed)
                return;

            refusals.Add(Record.Exception(() =>
            {
                switch (use)
                {
                    case Use.Apply:
                        source.Apply([new ListOp<SlowKeyRow>.Insert(0, other)]);
                        break;
                    case Use.ApplyThenClear:
                        source.Apply([new ListOp<SlowKeyRow>.Insert(0, other)]);
                        source.Apply([new ListOp<SlowKeyRow>.Clear()]);
                        break;
                    case Use.Reconcile:
                        source.Reconcile([other]);
                        break;
                    default:
                        source.Subscribe(late);
                        break;
                }
            }));
        });

        // Filled before this thread has a loop, so the source is unbound unless an observer subscribes.
        source.Apply([new ListOp<SlowKeyRow>.Insert(0, kept)]);
        using var host = new LoopHarness();
        var observer = new RecordingObserver<IReadOnlyList<ListOp<SlowKeyRow>>>();
        var subscription = bound ? source.Subscribe(observer) : null;
        var replacement = new SlowKeyRow("a", null);

        armed = true;
        if (reconcile)
            source.Reconcile([replacement]);
        else
            source.Apply([new ListOp<SlowKeyRow>.Replace(0, replacement)]);
        armed = false;
        host.Dispatcher.RunPosted();

        // The row's code caught each refusal, so the batch that ran it went on, and is the only change.
        Assert.NotEmpty(refusals);
        Assert.All(refusals, refusal => Assert.IsType<InvalidOperationException>(refusal));
        Assert.Equal([replacement], source.Items);
        Assert.Empty(late.Values);
        Assert.Equal(bound ? 1 : 0, source.ObserverCount);
        if (bound)
        {
            Assert.Equal(2, observer.Values.Count);
            Assert.Equal([new ListOp<SlowKeyRow>.Replace(0, replacement)], observer.Values[1]);
        }

        // The source still works, and a new observer receives the row.
        using var after = source.Subscribe(late);
        Assert.Equal(2, Assert.Single(late.Values).Count);
        subscription?.Dispose();
    }

    [Fact]
    public void A_refusal_a_rows_code_lets_go_ends_the_batch_and_nothing_changes()
    {
        using var host = new LoopHarness();
        var source = new KeyedListSource<SlowKeyRow>();
        var observer = new RecordingObserver<IReadOnlyList<ListOp<SlowKeyRow>>>();
        using var subscription = source.Subscribe(observer);
        var meddling = new SlowKeyRow("a", () => source.Apply([new ListOp<SlowKeyRow>.Clear()]));

        Assert.Throws<InvalidOperationException>(() => source.Reconcile([meddling]));
        Assert.Throws<InvalidOperationException>(
            () => source.Apply([new ListOp<SlowKeyRow>.Insert(0, meddling)]));
        host.Dispatcher.RunPosted();

        Assert.Empty(source.Items);
        Assert.Single(observer.Values);

        // The source is not left busy.
        source.Apply([new ListOp<SlowKeyRow>.Insert(0, new SlowKeyRow("b", null))]);
        Assert.Single(source.Items);
    }

    private sealed class CombinatorialLikeAttribute : Xunit.v3.DataAttribute
    {
        public override ValueTask<IReadOnlyCollection<Xunit.ITheoryDataRow>> GetData(
            System.Reflection.MethodInfo testMethod, Xunit.Sdk.DisposalTracker disposalTracker)
        {
            var rows = new List<Xunit.ITheoryDataRow>();
            foreach (var use in Enum.GetValues<Use>())
            {
                foreach (var reconcile in new[] { false, true })
                {
                    foreach (var bound in new[] { false, true })
                        rows.Add(new Xunit.TheoryDataRow<Use, bool, bool>(use, reconcile, bound));
                }
            }

            return new(rows);
        }

        public override bool SupportsDiscoveryEnumeration() => true;
    }

    // A row that runs an action when its key is read.
    private sealed record SlowKeyRow(string Name, Action? WhenKeyRead) : IOahuKeyed
    {
        public string Key
        {
            get
            {
                WhenKeyRead?.Invoke();
                return Name;
            }
        }
    }

    // A row that runs an action when it is compared with another, as the diff does for a kept row.
    private sealed record PausingRow(string Key, Action? WhenCompared) : IOahuKeyed
    {
        public bool Equals(PausingRow? other)
        {
            WhenCompared?.Invoke();
            other?.WhenCompared?.Invoke();
            return other is not null && Key == other.Key;
        }

        public override int GetHashCode() => Key.GetHashCode(StringComparison.Ordinal);
    }

    // A source with the rows, on a loop, and the batches its observer is delivered after that.
    private sealed class Observed : IDisposable
    {
        private readonly LoopHarness _host = new();
        private readonly RecordingObserver<Batch> _observer = new();

        public Observed(params Row[] rows)
        {
            Source.Apply([.. rows.Select((row, index) => (Op)new Op.Insert(index, row))]);
            Source.Subscribe(_observer);
            _observer.Values.Clear();
        }

        public KeyedListSource<Row> Source { get; } = new();

        public List<Batch> Batches()
        {
            _host.Dispatcher.RunPosted();
            return _observer.Values;
        }

        public void Dispose() => _host.Dispose();
    }

    private static List<Row> RandomRows(Random random, int count)
    {
        var keys = Enumerable.Range(0, 14).Select(number => "k" + number).ToArray();
        random.Shuffle(keys);
        return [.. keys.Take(count).Select(key => new Row(key, random.Next(0, 2) == 0 ? "One" : "Two"))];
    }

    private static void Apply(List<Row> rows, Batch batch)
    {
        foreach (var operation in batch)
        {
            switch (operation)
            {
                case Op.Insert(var index, var row):
                    rows.Insert(index, row);
                    break;
                case Op.Remove(var index):
                    rows.RemoveAt(index);
                    break;
                case Op.Move(var from, var to):
                    var moved = rows[from];
                    rows.RemoveAt(from);
                    rows.Insert(to, moved);
                    break;
                case Op.Replace(var index, var row):
                    rows[index] = row;
                    break;
                case Op.Clear:
                    rows.Clear();
                    break;
            }
        }
    }
}

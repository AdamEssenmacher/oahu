using System.Runtime.CompilerServices;
using Xunit;

namespace AdamE.Oahu.Testing.Tests;

/// <summary>
/// The keyed-list check: it passes Oahu's own source through every kind of change, and fails at the first operation
/// of a hand-written list that breaks a rule of a batch.
/// </summary>
public sealed class OahuKeyedListCheckTests
{
    private static readonly Row A = new("a");
    private static readonly Row B = new("b");
    private static readonly Row C = new("c");
    private static readonly Row D = new("d");

    // Passes over KeyedListSource<T>.

    [Fact]
    public void A_source_passes_through_inserts_removes_moves_replaces_reconcile_and_clear()
    {
        using var test = new OahuTestLoop();
        var source = new KeyedListSource<Row>();
        using var check = OahuKeyedListCheck<Row>.Attach(source);
        Assert.Empty(check.Rows);

        void Step(Action change)
        {
            test.Run(change);
            check.VerifyMatchesItems();
            Assert.Equal(source.Items, check.Rows);
        }

        Step(() => source.Apply([new ListOp<Row>.Insert(0, A), new ListOp<Row>.Insert(1, B), new ListOp<Row>.Insert(2, C)]));
        Step(() => source.Apply([new ListOp<Row>.Insert(1, D), new ListOp<Row>.Remove(0)]));
        Step(() => source.Apply([new ListOp<Row>.Move(0, 2), new ListOp<Row>.Move(2, 1)]));
        Step(() => source.Apply([new ListOp<Row>.Replace(0, new Row("b", "new")), new ListOp<Row>.Remove(2)]));
        Step(() => source.Apply([new ListOp<Row>.Remove(0), new ListOp<Row>.Insert(0, new Row("b", "back"))]));
        Step(() => source.Reconcile([C, new Row("b", "reconciled"), A, new Row("e")]));
        Step(() => source.Reconcile([new Row("e"), A]));
        Step(() => source.Apply([new ListOp<Row>.Clear(), new ListOp<Row>.Insert(0, D)]));
        Step(() => source.Apply([new ListOp<Row>.Clear()]));

        Assert.Empty(check.Rows);
        Assert.Null(check.FirstFault);
        test.Finish();
    }

    [Fact]
    public void A_late_attach_receives_the_rows_as_its_replay_and_follows_later_batches()
    {
        using var test = new OahuTestLoop();
        var source = new KeyedListSource<Row>();
        test.Run(() => source.Apply([new ListOp<Row>.Insert(0, A), new ListOp<Row>.Insert(1, B), new ListOp<Row>.Insert(2, C)]));

        using var check = OahuKeyedListCheck<Row>.Attach(source);

        Assert.Equal([A, B, C], check.Rows);
        check.VerifyMatchesItems();
        test.Run(() => source.Apply([new ListOp<Row>.Move(2, 0)]));
        check.VerifyMatchesItems();
        Assert.Equal([C, A, B], check.Rows);
        Assert.Null(check.FirstFault);
        test.Finish();
    }

    [Fact]
    public void Two_checks_on_one_source_each_keep_their_own_copy()
    {
        using var test = new OahuTestLoop();
        var source = new KeyedListSource<Row>();
        using var first = OahuKeyedListCheck<Row>.Attach(source);
        test.Run(() => source.Apply([new ListOp<Row>.Insert(0, A)]));
        using var second = OahuKeyedListCheck<Row>.Attach(source);
        test.Run(() => source.Apply([new ListOp<Row>.Insert(1, B)]));

        first.VerifyMatchesItems();
        second.VerifyMatchesItems();
        Assert.Equal([A, B], second.Rows);
        test.Finish();
    }

    // Fails at the first operation that breaks a rule.

    [Fact]
    public void A_valid_operation_then_an_invalid_one_reports_the_second_with_the_count_after_the_first()
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var failure = Assert.Throws<OahuKeyedListCheckException>(
            () => list.Deliver(new ListOp<Row>.Insert(1, B), new ListOp<Row>.Insert(5, C)));

        Assert.Equal(2, failure.BatchNumber);
        Assert.Equal(1, failure.Position);
        Assert.Equal(2, failure.RowCount);
        Assert.Equal(
            "Batch 2 of the keyed list is not valid at the operation at position 1, Insert(5, the row with the key " +
            "\"c\"), where the copy has 2 rows: the index 5 is not from 0 to 2.",
            failure.Message);
        Assert.Same(failure, check.FirstFault);
        Assert.Equal([A], check.Rows);
    }

    [Fact]
    public void An_insert_of_a_key_the_copy_has_fails()
    {
        var failure = FailsAt(
            [A, B], [new ListOp<Row>.Remove(0), new ListOp<Row>.Insert(1, new Row("b", "again"))], position: 1, rowCount: 1);
        Assert.EndsWith("the row at index 0 already has the key of the row it inserts.", failure.Message);
    }

    [Fact]
    public void A_key_can_be_used_again_after_its_row_is_removed_in_the_same_batch()
    {
        var list = new ScriptedList(A, B);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        list.Deliver(new ListOp<Row>.Remove(0), new ListOp<Row>.Insert(1, new Row("a", "again")));

        Assert.Equal([B, new Row("a", "again")], check.Rows);
        Assert.Null(check.FirstFault);
    }

    [Fact]
    public void An_insert_of_a_null_row_fails()
    {
        var failure = FailsAt([A], [new ListOp<Row>.Insert(0, null!)], position: 0, rowCount: 1);
        Assert.Contains("Insert(0, null)", failure.Message, StringComparison.Ordinal);
        Assert.EndsWith("its row is null.", failure.Message);
    }

    [Fact]
    public void An_insert_of_a_row_whose_key_is_null_fails()
    {
        var failure = FailsAt([A], [new ListOp<Row>.Insert(1, new Row(null!))], position: 0, rowCount: 1);
        Assert.Contains("Insert(1, a row with a null key)", failure.Message, StringComparison.Ordinal);
        Assert.EndsWith("the row's key is null.", failure.Message);
    }

    [Fact]
    public void A_replace_with_a_null_row_or_a_row_whose_key_is_null_fails()
    {
        Assert.EndsWith(
            "its row is null.", FailsAt([A], [new ListOp<Row>.Replace(0, null!)], position: 0, rowCount: 1).Message);
        Assert.EndsWith(
            "a replace keeps the key of the row it replaces.",
            FailsAt([A], [new ListOp<Row>.Replace(0, new Row(null!))], position: 0, rowCount: 1).Message);
    }

    [Fact]
    public void A_key_with_U0000_or_a_lone_surrogate_fails()
    {
        Assert.EndsWith(
            "the row's key \"x\\u0000\" has U+0000 or a lone surrogate at index 1.",
            FailsAt([], [new ListOp<Row>.Insert(0, new Row("x\0"))], position: 0, rowCount: 0).Message);
        Assert.EndsWith(
            "the row's key \"\\uD800y\" has U+0000 or a lone surrogate at index 0.",
            FailsAt([], [new ListOp<Row>.Insert(0, new Row("\uD800y"))], position: 0, rowCount: 0).Message);
        Assert.EndsWith(
            "the row's key \"\\uDC00\" has U+0000 or a lone surrogate at index 0.",
            FailsAt([], [new ListOp<Row>.Insert(0, new Row("\uDC00"))], position: 0, rowCount: 0).Message);
        Assert.EndsWith(
            "a replace keeps the key of the row it replaces.",
            FailsAt([A], [new ListOp<Row>.Replace(0, new Row("\uDC00"))], position: 0, rowCount: 1).Message);
    }

    [Fact]
    public void A_surrogate_pair_U_FFFD_and_an_empty_key_pass()
    {
        var list = new ScriptedList();
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        list.Deliver(
            new ListOp<Row>.Insert(0, new Row("\uD83D\uDE00")),
            new ListOp<Row>.Insert(1, new Row("\uFFFD")),
            new ListOp<Row>.Insert(2, new Row("")));

        Assert.Equal(3, check.Rows.Count);
        Assert.Null(check.FirstFault);
    }

    [Fact]
    public void A_replace_that_changes_the_key_fails()
    {
        var failure = FailsAt([A, B], [new ListOp<Row>.Replace(1, C)], position: 0, rowCount: 2);
        Assert.EndsWith("a replace keeps the key of the row it replaces.", failure.Message);
    }

    [Fact]
    public void An_index_out_of_range_fails_for_each_operation()
    {
        Assert.EndsWith(
            "the index -1 is not from 0 to 2.",
            FailsAt([A, B], [new ListOp<Row>.Insert(-1, C)], position: 0, rowCount: 2).Message);
        Assert.EndsWith(
            "the index is 0, and the list has no rows.",
            FailsAt([A], [new ListOp<Row>.Clear(), new ListOp<Row>.Remove(0)], position: 1, rowCount: 0).Message);
        Assert.EndsWith(
            "Move(2, 0), where the copy has 2 rows: the index 2 is not from 0 to 1.",
            FailsAt([A, B], [new ListOp<Row>.Move(2, 0)], position: 0, rowCount: 2).Message);
        Assert.EndsWith(
            "Move(0, 2), where the copy has 2 rows: the index 2 is not from 0 to 1.",
            FailsAt([A, B], [new ListOp<Row>.Move(0, 2)], position: 0, rowCount: 2).Message);
        Assert.EndsWith(
            "the index 2 is not from 0 to 1.",
            FailsAt([A, B], [new ListOp<Row>.Replace(2, C)], position: 0, rowCount: 2).Message);
    }

    [Fact]
    public void A_null_operation_fails()
    {
        var failure = FailsAt([A], [new ListOp<Row>.Remove(0), null!], position: 1, rowCount: 0);
        Assert.Contains("position 1, null,", failure.Message, StringComparison.Ordinal);
        Assert.EndsWith("it is null.", failure.Message);
    }

    [Fact]
    public void An_empty_batch_fails()
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var failure = Assert.Throws<OahuKeyedListCheckException>(() => list.Deliver());

        Assert.Equal(2, failure.BatchNumber);
        Assert.Null(failure.Position);
        Assert.Equal(1, failure.RowCount);
        Assert.Equal(
            "Batch 2 of the keyed list is not valid, where the copy has 1 rows: it is empty, and a delivered batch is " +
            "never empty.",
            failure.Message);
    }

    [Fact]
    public void A_null_batch_fails()
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var failure = Assert.Throws<OahuKeyedListCheckException>(() => list.DeliverBatch(null!));

        Assert.Null(failure.Position);
        Assert.EndsWith("it is null.", failure.Message);
    }

    [Fact]
    public void An_insert_past_the_count_is_a_check_fault_not_an_argument_exception()
    {
        var failure = FailsAt([A], [new ListOp<Row>.Insert(2, B)], position: 0, rowCount: 1);
        Assert.EndsWith("the index 2 is not from 0 to 1.", failure.Message);
    }

    [Fact]
    public void Keys_that_differ_only_in_normalization_are_two_keys()
    {
        var composed = new Row("\u00E9");
        var decomposed = new Row("e\u0301");
        var list = new ScriptedList();
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        list.Deliver(new ListOp<Row>.Insert(0, composed), new ListOp<Row>.Insert(1, decomposed));

        Assert.Equal([composed, decomposed], check.Rows);
        Assert.Null(check.FirstFault);

        var failure = FailsAt([composed], [new ListOp<Row>.Replace(0, decomposed)], position: 0, rowCount: 1);
        Assert.EndsWith("a replace keeps the key of the row it replaces.", failure.Message);
    }

    [Fact]
    public void A_fault_the_list_swallows_is_thrown_again_by_VerifyMatchesItems()
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        list.DeliverSwallowing(new ListOp<Row>.Remove(1));

        var fault = Assert.IsType<OahuKeyedListCheckException>(check.FirstFault);
        Assert.Same(fault, Assert.Throws<OahuKeyedListCheckException>(check.VerifyMatchesItems));
        Assert.EndsWith("the index 1 is not from 0 to 0.", fault.Message);
    }

    // The replay.

    [Fact]
    public void A_replay_that_does_not_begin_with_a_clear_fails()
    {
        var list = new ScriptedList(A) { Replay = [new ListOp<Row>.Insert(0, A)] };

        var failure = Assert.Throws<OahuKeyedListCheckException>(() => OahuKeyedListCheck<Row>.Attach(list));

        Assert.Equal(1, failure.BatchNumber);
        Assert.Equal(0, failure.Position);
        Assert.Equal(0, failure.RowCount);
        Assert.EndsWith("the replay begins with a Clear.", failure.Message);
    }

    [Fact]
    public void A_replay_with_an_insert_out_of_order_or_another_operation_fails()
    {
        var list = new ScriptedList(A, B)
        {
            Replay = [new ListOp<Row>.Clear(), new ListOp<Row>.Insert(0, B), new ListOp<Row>.Insert(0, A)],
        };
        var failure = Assert.Throws<OahuKeyedListCheckException>(() => OahuKeyedListCheck<Row>.Attach(list));
        Assert.Equal(2, failure.Position);
        Assert.Equal(1, failure.RowCount);
        Assert.EndsWith("an operation of the replay after its Clear is an Insert at the next index, 1.", failure.Message);

        list = new ScriptedList(A)
        {
            Replay = [new ListOp<Row>.Clear(), new ListOp<Row>.Insert(0, A), new ListOp<Row>.Move(0, 0)],
        };
        failure = Assert.Throws<OahuKeyedListCheckException>(() => OahuKeyedListCheck<Row>.Attach(list));
        Assert.Equal(2, failure.Position);
    }

    [Fact]
    public void An_empty_replay_fails()
    {
        var list = new ScriptedList { Replay = [] };

        var failure = Assert.Throws<OahuKeyedListCheckException>(() => OahuKeyedListCheck<Row>.Attach(list));

        Assert.Equal(1, failure.BatchNumber);
        Assert.Null(failure.Position);
        Assert.EndsWith("it is empty, and a delivered batch is never empty.", failure.Message);
    }

    [Fact]
    public void A_list_that_delivers_no_replay_during_subscribe_fails_and_is_unsubscribed()
    {
        var list = new ScriptedList(A) { Replay = null };

        var failure = Assert.Throws<OahuKeyedListCheckException>(() => OahuKeyedListCheck<Row>.Attach(list));

        Assert.Null(failure.BatchNumber);
        Assert.StartsWith("The keyed list delivered no replay during Subscribe", failure.Message, StringComparison.Ordinal);
        Assert.Null(list.Observer);
    }

    [Fact]
    public void Attaching_to_a_source_whose_loop_faulted_in_the_running_turn_reports_no_replay_and_the_run_throws_the_loop_fault()
    {
        using var test = new OahuTestLoop();
        var trigger = new StateSource<int>(0);
        var bound = new StateSource<int>(0);
        var source = new KeyedListSource<Row>();
        OahuKeyedListCheckException? attached = null;
        Exception? offThread = null;
        trigger.Subscribe(new Observer<int>(value =>
        {
            if (value == 0)
                return;

            // A fault that the observer does not throw: a bound source set on another thread.
            var thread = new Thread(() => offThread = Record.Exception(() => bound.Set(1)));
            thread.Start();
            thread.Join();
            attached = Assert.Throws<OahuKeyedListCheckException>(() => OahuKeyedListCheck<Row>.Attach(source));
        }));
        bound.Subscribe(new Observer<int>());

        var fault = Assert.Throws<OahuFaultException>(() => test.Run(() => trigger.Set(1)));

        Assert.IsType<OahuFaultException>(offThread);
        Assert.NotNull(attached);
        Assert.StartsWith("The keyed list delivered no replay during Subscribe", attached.Message, StringComparison.Ordinal);
        Assert.IsNotType<OahuKeyedListCheckException>(fault.InnerException);
    }

    [Fact]
    public void A_Subscribe_that_returns_no_subscription_fails_Attach()
    {
        var list = new ScriptedList(A) { ReturnsNoSubscription = true };

        var failure = Assert.Throws<OahuKeyedListCheckException>(() => OahuKeyedListCheck<Row>.Attach(list));

        Assert.Equal("The keyed list's Subscribe returned no subscription.", failure.Message);
        Assert.Null(failure.BatchNumber);
        Assert.Equal(1, failure.RowCount);
    }

    [Fact]
    public void Attach_throws_the_fault_it_recorded_during_Subscribe_when_the_list_swallowed_it()
    {
        var list = new ScriptedList(A) { ReturnsNoSubscription = true, SwallowsReplayFault = true, Replay = [new ListOp<Row>.Remove(0)] };

        var failure = Assert.Throws<OahuKeyedListCheckException>(() => OahuKeyedListCheck<Row>.Attach(list));

        Assert.EndsWith("the replay begins with a Clear.", failure.Message);
        Assert.Equal(1, failure.BatchNumber);
    }

    // The other rules of a stream.

    [Fact]
    public void A_list_that_completes_or_fails_fails_the_check()
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        var completed = Assert.Throws<OahuKeyedListCheckException>(() => list.Observer!.OnCompleted());
        Assert.Equal("The keyed list completed. A keyed list never completes.", completed.Message);

        list = new ScriptedList(A);
        using var second = OahuKeyedListCheck<Row>.Attach(list);
        var error = new InvalidOperationException("broken");
        var failed = Assert.Throws<OahuKeyedListCheckException>(() => list.Observer!.OnError(error));
        Assert.Same(error, failed.InnerException);
        Assert.Same(failed, second.FirstFault);

        list = new ScriptedList(A);
        using var third = OahuKeyedListCheck<Row>.Attach(list);
        var nothing = Assert.Throws<OahuKeyedListCheckException>(() => list.Observer!.OnError(null!));
        Assert.Equal("The keyed list failed with no exception. A keyed list never fails.", nothing.Message);
    }

    [Fact]
    public void A_batch_with_a_negative_count_fails()
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var failure = Assert.Throws<OahuKeyedListCheckException>(() => list.DeliverBatch(new CountedBatch(-1)));

        Assert.EndsWith("where the copy has 1 rows: its Count is -1.", failure.Message);
        Assert.Equal([A], check.Rows);
    }

    [Fact]
    public void A_fault_that_loses_to_a_fault_found_during_it_throws_nothing()
    {
        // The outer batch passes the check for an earlier fault, then, while the check reads its operation, the list
        // delivers another batch, which fails first, and swallows that fault. The outer batch's own broken rule, its
        // null operation, then loses: the check throws nothing more.
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        var outer = new CountedBatch(1) { Reading = list.DeliverSwallowingNull };

        list.DeliverBatch(outer);

        var first = Assert.IsType<OahuKeyedListCheckException>(check.FirstFault);
        Assert.Equal(3, first.BatchNumber);
        Assert.EndsWith(Nested, first.Message);
        Assert.Equal([A], check.Rows);
    }

    [Fact]
    public void A_valid_batch_checked_while_a_fault_was_recorded_is_not_applied()
    {
        // As above, but the outer batch's operation is a valid Clear: the fault recorded while it was checked comes
        // first, so the check applies nothing after it.
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        var outer = new CountedBatch(1) { Reading = list.DeliverSwallowingNull, Operation = new ListOp<Row>.Clear() };

        list.DeliverBatch(outer);

        Assert.Equal(3, check.FirstFault?.BatchNumber);
        Assert.Equal([A], check.Rows);
        Assert.Same(check.FirstFault, Assert.Throws<OahuKeyedListCheckException>(check.VerifyMatchesItems));
    }

    private const string Nested =
        "it was delivered while the check was still applying batch 2: a keyed list delivers a batch only once its " +
        "observer has returned from the one before.";

    [Fact]
    public void A_valid_batch_delivered_while_another_is_applied_fails_and_neither_is_applied()
    {
        // The list delivers a valid batch from the outer batch's indexer, and lets the check's exception go through
        // the outer batch's callback.
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        var outer = new CountedBatch(1)
        {
            Reading = () => list.Deliver(new ListOp<Row>.Insert(1, B)),
            Operation = new ListOp<Row>.Clear(),
        };

        var failure = Assert.Throws<OahuKeyedListCheckException>(() => list.DeliverBatch(outer));

        Assert.Same(failure, check.FirstFault);
        Assert.Equal(
            "Batch 3 of the keyed list is not valid, where the copy has 1 rows: " + Nested, failure.Message);
        Assert.Equal(3, failure.BatchNumber);
        Assert.Null(failure.Position);
        Assert.Equal(1, failure.RowCount);
        Assert.Equal([A], check.Rows);
    }

    [Fact]
    public void A_batch_delivered_from_another_batch_s_Count_fails()
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        var outer = new CountedBatch(1) { Counting = () => list.Deliver(new ListOp<Row>.Insert(1, B)) };

        var failure = Assert.Throws<OahuKeyedListCheckException>(() => list.DeliverBatch(outer));

        Assert.Equal(3, failure.BatchNumber);
        Assert.EndsWith(Nested, failure.Message);
        Assert.Equal([A], check.Rows);
    }

    [Fact]
    public void Batches_one_after_another_and_a_batch_from_the_Items_getter_are_not_nested()
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        list.Deliver(new ListOp<Row>.Insert(1, B));
        list.Deliver(new ListOp<Row>.Remove(0));

        // A list that brings its batches up to date when Items is read.
        list.Items = [B, C];
        list.ReadingItems = () =>
        {
            list.ReadingItems = null;
            list.Deliver(new ListOp<Row>.Insert(1, C));
        };
        check.VerifyMatchesItems();

        Assert.Null(check.FirstFault);
        Assert.Equal([B, C], check.Rows);
    }
    [Fact]
    public void A_batch_on_another_thread_fails()
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        Exception? thrown = null;

        var thread = new Thread(() => thrown = Record.Exception(() => list.Deliver(new ListOp<Row>.Remove(0))));
        thread.Start();
        thread.Join();

        var failure = Assert.IsType<OahuKeyedListCheckException>(thrown);
        Assert.Contains("delivered on a thread other than the one that attached the check", failure.Message, StringComparison.Ordinal);
        Assert.Equal([A], check.Rows);
    }

    [Fact]
    public void A_batch_after_dispose_fails()
    {
        var list = new ScriptedList(A) { KeepsObserverOnDispose = true };
        var check = OahuKeyedListCheck<Row>.Attach(list);
        check.Dispose();
        check.Dispose();

        var failure = Assert.Throws<OahuKeyedListCheckException>(() => list.Deliver(new ListOp<Row>.Remove(0)));

        Assert.Contains("after the check disposed its subscription", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void After_a_fault_the_check_applies_nothing_and_throws_nothing_more()
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        var first = Assert.Throws<OahuKeyedListCheckException>(() => list.Deliver(new ListOp<Row>.Remove(3)));

        list.Deliver(new ListOp<Row>.Insert(1, B));
        list.Deliver();

        Assert.Same(first, check.FirstFault);
        Assert.Equal([A], check.Rows);
        var again = Assert.Throws<OahuKeyedListCheckException>(check.VerifyMatchesItems);
        Assert.Same(first, again);
    }

    // Items.

    [Fact]
    public void VerifyMatchesItems_catches_items_that_disagree_with_the_batches()
    {
        var list = new ScriptedList(A, B);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        check.VerifyMatchesItems();

        list.Items = [A, B, C];
        var count = Assert.Throws<OahuKeyedListCheckException>(check.VerifyMatchesItems);
        Assert.Equal("The keyed list's Items differs from the check's copy after batch 1: Items has 3 rows, and the copy has 2.", count.Message);
        Assert.Null(count.BatchNumber);
        Assert.Equal(2, count.RowCount);

        list.Items = [B, A];
        var order = Assert.Throws<OahuKeyedListCheckException>(check.VerifyMatchesItems);
        Assert.EndsWith("the row at index 0 of Items has the key \"b\", and the copy's has \"a\".", order.Message);

        list.Items = [A, new Row("b", "changed")];
        var value = Assert.Throws<OahuKeyedListCheckException>(check.VerifyMatchesItems);
        Assert.EndsWith("the rows at index 1 both have the key \"b\", and are not equal.", value.Message);

        Assert.Null(check.FirstFault);
    }

    [Fact]
    public void VerifyMatchesItems_names_a_null_Items_a_null_row_and_a_null_key()
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        list.Items = null!;
        var items = Assert.Throws<OahuKeyedListCheckException>(check.VerifyMatchesItems);
        Assert.Equal("The keyed list's Items differs from the check's copy after batch 1: Items is null.", items.Message);

        list.Items = [null!];
        var row = Assert.Throws<OahuKeyedListCheckException>(check.VerifyMatchesItems);
        Assert.EndsWith("the row at index 0 of Items is null, and the copy's has the key \"a\".", row.Message);

        list.Items = [new Row(null!)];
        var key = Assert.Throws<OahuKeyedListCheckException>(check.VerifyMatchesItems);
        Assert.EndsWith("the row at index 0 of Items has a null key, and the copy's has \"a\".", key.Message);
        Assert.Equal(1, key.RowCount);

        Assert.Null(check.FirstFault);
    }

    [Fact]
    public void A_faulty_batch_the_Items_getter_delivers_and_swallows_is_thrown_by_VerifyMatchesItems()
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        list.ReadingItems = list.DeliverSwallowingNull;

        var thrown = Assert.Throws<OahuKeyedListCheckException>(check.VerifyMatchesItems);

        Assert.Same(check.FirstFault, thrown);
        Assert.EndsWith("it is null.", thrown.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_faulty_batch_delivered_from_the_count_or_indexer_of_Items_is_thrown_by_VerifyMatchesItems(bool indexer)
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        list.Items = indexer
            ? new HookedRows([A]) { Reading = list.DeliverSwallowingNull }
            : new HookedRows([A]) { Counting = list.DeliverSwallowingNull };

        var thrown = Assert.Throws<OahuKeyedListCheckException>(check.VerifyMatchesItems);

        Assert.Same(check.FirstFault, thrown);
        Assert.EndsWith("it is null.", thrown.Message);
    }

    [Fact]
    public void A_valid_batch_delivered_from_the_indexer_of_Items_is_in_the_copy_VerifyMatchesItems_compares()
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        var changed = new Row("a", "changed");
        HookedRows? rows = null;
        rows = new HookedRows([changed])
        {
            Reading = () =>
            {
                rows!.Reading = null;
                list.Deliver(new ListOp<Row>.Replace(0, changed));
            },
        };
        list.Items = rows;

        check.VerifyMatchesItems();

        Assert.Null(check.FirstFault);
        Assert.Equal([changed], check.Rows);
    }

    [Fact]
    public void A_batch_a_row_s_Equals_delivers_while_VerifyMatchesItems_compares_fails_the_call()
    {
        var list = new HookList();
        using var check = OahuKeyedListCheck<HookRow>.Attach(list);
        HookRow.Comparing = () =>
        {
            HookRow.Comparing = null;
            list.Observer!.OnNext([new ListOp<HookRow>.Insert(1, new HookRow("b"))]);
            list.Items = [new HookRow("a"), new HookRow("b")];
        };

        try
        {
            var thrown = Assert.Throws<OahuKeyedListCheckException>(check.VerifyMatchesItems);

            Assert.Equal(
                "The keyed list delivered batch 2 while VerifyMatchesItems compared its rows, from a row's own Key or " +
                "Equals: call it again once the list has delivered its batches.",
                thrown.Message);
            Assert.Null(check.FirstFault);
            check.VerifyMatchesItems();
        }
        finally
        {
            HookRow.Comparing = null;
        }
    }

    // Under the test loop.

    [Fact]
    public void A_broken_rule_in_a_delivery_turn_reaches_the_test_loop_with_the_forwarding_observer_on_the_stack()
    {
        using var test = new OahuTestLoop();
        var list = new InsertsTwiceList();
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var fault = Assert.Throws<OahuFaultException>(() => test.Run(() => list.Source.Apply([new ListOp<Row>.Insert(0, A)])));

        var failure = Assert.IsType<OahuKeyedListCheckException>(fault.InnerException);
        Assert.Same(failure, check.FirstFault);
        Assert.Equal(2, failure.BatchNumber);
        Assert.Equal(1, failure.Position);
        Assert.Equal(1, failure.RowCount);
        Assert.EndsWith("the row at index 0 already has the key of the row it inserts.", failure.Message);
        Assert.Contains(nameof(InsertsTwiceList.ForwardEachInsertTwice), failure.StackTrace, StringComparison.Ordinal);
        Assert.Empty(check.Rows);
    }

    // Arguments and threads.

    [Fact]
    public void Attach_refuses_a_null_list()
    {
        var thrown = Assert.Throws<ArgumentNullException>(() => OahuKeyedListCheck<Row>.Attach(null!));
        Assert.Equal("list", thrown.ParamName);
    }

    [Fact]
    public void VerifyMatchesItems_and_Dispose_refuse_another_thread()
    {
        var list = new ScriptedList(A);
        using var check = OahuKeyedListCheck<Row>.Attach(list);
        Exception? verify = null;
        Exception? dispose = null;

        var thread = new Thread(() =>
        {
            verify = Record.Exception(check.VerifyMatchesItems);
            dispose = Record.Exception(check.Dispose);
        });
        thread.Start();
        thread.Join();

        Assert.IsType<InvalidOperationException>(verify);
        Assert.IsType<InvalidOperationException>(dispose);
        Assert.NotNull(list.Observer);
    }

    // A list built from rows, which replays them in Subscribe and fails the check with the batch it is given.
    private static OahuKeyedListCheckException FailsAt(Row[] rows, ListOp<Row>[] batch, int position, int rowCount)
    {
        var list = new ScriptedList(rows);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var failure = Assert.Throws<OahuKeyedListCheckException>(() => list.DeliverBatch(batch));

        Assert.Equal(2, failure.BatchNumber);
        Assert.Equal(position, failure.Position);
        Assert.Equal(rowCount, failure.RowCount);
        Assert.Same(failure, check.FirstFault);
        Assert.Equal(rows, check.Rows);
        return failure;
    }

    public sealed record Row(string Key, string Text = "") : IOahuKeyed;

    private sealed class Observer<T>(Action<T>? then = null) : IObserver<T>
    {
        public void OnNext(T value) => then?.Invoke(value);

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }

    /// <summary>
    /// A keyed list that is not Oahu's own: it replays <see cref="Replay"/> in <see cref="Subscribe"/>, if not null,
    /// and calls its observer itself with each batch a test delivers.
    /// </summary>
    private sealed class ScriptedList : IOahuKeyedList<Row>
    {
        public ScriptedList(params Row[] rows)
        {
            Items = rows;
            Replay = [new ListOp<Row>.Clear(), .. rows.Select((row, index) => new ListOp<Row>.Insert(index, row))];
        }

        public IReadOnlyList<Row> Items
        {
            get
            {
                ReadingItems?.Invoke();
                return _items;
            }
            set => _items = value;
        }

        private IReadOnlyList<Row> _items = [];

        public Action? ReadingItems { get; set; }

        public IReadOnlyList<ListOp<Row>>? Replay { get; init; }

        public bool KeepsObserverOnDispose { get; init; }

        public bool ReturnsNoSubscription { get; init; }

        public bool SwallowsReplayFault { get; init; }

        public IObserver<IReadOnlyList<ListOp<Row>>>? Observer { get; private set; }

        public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<Row>>> observer)
        {
            Observer = observer;
            try
            {
                if (Replay is not null)
                    observer.OnNext(Replay);
            }
            catch (OahuKeyedListCheckException) when (SwallowsReplayFault)
            {
            }

            return ReturnsNoSubscription ? null! : new Unsubscribe(this);
        }

        public void Deliver(params ListOp<Row>[] batch) => DeliverBatch(batch);

        public void DeliverBatch(IReadOnlyList<ListOp<Row>> batch) => Observer!.OnNext(batch);

        // Delivers the batch and swallows what the observer throws, as a careless list might.
        public void DeliverSwallowing(params ListOp<Row>[] batch)
        {
            try
            {
                Observer!.OnNext(batch);
            }
            catch (OahuKeyedListCheckException)
            {
            }
        }

        // Delivers a null batch and swallows what the observer throws.
        public void DeliverSwallowingNull()
        {
            try
            {
                Observer!.OnNext(null!);
            }
            catch (OahuKeyedListCheckException)
            {
            }
        }

        private sealed class Unsubscribe(ScriptedList list) : IDisposable
        {
            public void Dispose()
            {
                if (!list.KeepsObserverOnDispose)
                    list.Observer = null;
            }
        }
    }

    /// <summary>
    /// A batch that reports <paramref name="count"/> and, as each operation is read, runs <see cref="Reading"/>
    /// and gives <see cref="Operation"/>, null unless set.
    /// </summary>
    private sealed class CountedBatch(int count) : IReadOnlyList<ListOp<Row>>
    {
        public Action? Reading { get; init; }

        public ListOp<Row>? Operation { get; init; }

        public Action? Counting { get; init; }

        public int Count
        {
            get
            {
                Counting?.Invoke();
                return count;
            }
        }

        public ListOp<Row> this[int index]
        {
            get
            {
                Reading?.Invoke();
                return Operation!;
            }
        }

        public IEnumerator<ListOp<Row>> GetEnumerator() => throw new NotSupportedException();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Rows whose count and indexer run <see cref="Counting"/> and <see cref="Reading"/>.</summary>
    private sealed class HookedRows(Row[] rows) : IReadOnlyList<Row>
    {
        public Action? Counting { get; set; }

        public Action? Reading { get; set; }

        public int Count
        {
            get
            {
                Counting?.Invoke();
                return rows.Length;
            }
        }

        public Row this[int index]
        {
            get
            {
                Reading?.Invoke();
                return rows[index];
            }
        }

        public IEnumerator<Row> GetEnumerator() => ((IEnumerable<Row>)rows).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>A row whose Equals runs <see cref="Comparing"/>.</summary>
    public sealed record HookRow(string Key) : IOahuKeyed
    {
        [ThreadStatic]
        private static Action? _comparing;

        public static Action? Comparing
        {
            get => _comparing;
            set => _comparing = value;
        }

        public bool Equals(HookRow? other)
        {
            Comparing?.Invoke();
            return other is not null && string.Equals(Key, other.Key, StringComparison.Ordinal);
        }

        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Key);
    }

    /// <summary>A list of <see cref="HookRow"/> that replays one row, "a", and is changed by the test.</summary>
    private sealed class HookList : IOahuKeyedList<HookRow>
    {
        public IReadOnlyList<HookRow> Items { get; set; } = [new HookRow("a")];

        public IObserver<IReadOnlyList<ListOp<HookRow>>>? Observer { get; private set; }

        public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<HookRow>>> observer)
        {
            Observer = observer;
            observer.OnNext([new ListOp<HookRow>.Clear(), new ListOp<HookRow>.Insert(0, new HookRow("a"))]);
            return new Nothing();
        }

        private sealed class Nothing : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    /// <summary>
    /// An adapter that delegates to a <see cref="KeyedListSource{T}"/> and forwards its batches with each insert
    /// repeated, so that a batch with an insert gives two rows one key.
    /// </summary>
    private sealed class InsertsTwiceList : IOahuKeyedList<Row>
    {
        public KeyedListSource<Row> Source { get; } = new();

        public IReadOnlyList<Row> Items => Source.Items;

        public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<Row>>> observer) =>
            Source.Subscribe(new Forward(observer));

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ForwardEachInsertTwice(IObserver<IReadOnlyList<ListOp<Row>>> observer, IReadOnlyList<ListOp<Row>> batch)
        {
            var forwarded = new List<ListOp<Row>>();
            foreach (var operation in batch)
            {
                forwarded.Add(operation);
                if (operation is ListOp<Row>.Insert)
                    forwarded.Add(operation);
            }

            observer.OnNext(forwarded);
        }

        private sealed class Forward(IObserver<IReadOnlyList<ListOp<Row>>> observer) : IObserver<IReadOnlyList<ListOp<Row>>>
        {
            public void OnNext(IReadOnlyList<ListOp<Row>> value) => ForwardEachInsertTwice(observer, value);

            public void OnCompleted() => observer.OnCompleted();

            public void OnError(Exception error) => observer.OnError(error);
        }
    }
}

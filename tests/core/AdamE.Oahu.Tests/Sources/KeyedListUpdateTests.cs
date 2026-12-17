using System.Collections.ObjectModel;
using AdamE.Oahu.Tests.Loop;
using Xunit;
using Batch = System.Collections.Generic.IReadOnlyList<AdamE.Oahu.ListOp<AdamE.Oahu.Tests.Sources.KeyedListUpdateTests.Row>>;
using Op = AdamE.Oahu.ListOp<AdamE.Oahu.Tests.Sources.KeyedListUpdateTests.Row>;

namespace AdamE.Oahu.Tests.Sources;

public sealed class KeyedListUpdateTests
{
    private const string RowsChanged =
        "The rows of a keyed-list source changed while KeyedListSource<T>.Update ran: the change function or a row's own code changed the source, or, before the source was bound to a loop, another thread did.";

    private static readonly Row A = new("key-a", "A");
    private static readonly Row B = new("key-b", "B");
    private static readonly Row C = new("key-c", "C");

    [Fact]
    public void Update_changes_Items_at_once_and_observers_receive_one_replace_in_a_later_turn()
    {
        using var host = new LoopHarness();
        var source = Filled(A, B, C);
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        var before = source.Items;
        var given = new List<Row>();

        var found = source.Update(B.Key, row =>
        {
            given.Add(row);
            return row with { Text = "B2" };
        });

        Assert.True(found);
        Assert.Equal([B], given);
        Assert.Equal([A, B with { Text = "B2" }, C], source.Items);
        Assert.Equal([A, B, C], before);
        Assert.Single(observer.Values);
        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal([new Op.Replace(1, B with { Text = "B2" })], observer.Values[1]);
        Assert.Equal(2, observer.Values.Count);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Two_updates_before_a_turn_arrive_as_one_batch_and_the_second_sees_the_first()
    {
        using var host = new LoopHarness();
        var source = Filled(A, B);
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);

        source.Update(A.Key, row => row with { Text = row.Text + "1" });
        source.Update(A.Key, row => row with { Text = row.Text + "2" });
        source.Update(B.Key, row => row with { Text = "B2" });

        Assert.Equal(1, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal(
            [new Op.Replace(0, A with { Text = "A1" }), new Op.Replace(0, A with { Text = "A12" }), new Op.Replace(1, B with { Text = "B2" })],
            Assert.Single(observer.Values.Skip(1)));
        Assert.Equal([A with { Text = "A12" }, B with { Text = "B2" }], source.Items);
    }

    [Fact]
    public void An_unknown_key_returns_false_calls_nothing_and_changes_queues_and_binds_nothing()
    {
        // Filled before this thread has a loop, so the source is unbound.
        var source = Filled(A);
        using var host = new LoopHarness();
        var calls = 0;

        var found = source.Update("key-z", row =>
        {
            calls++;
            return row;
        });

        Assert.False(found);
        Assert.Equal(0, calls);
        Assert.Equal([A], source.Items);
        Assert.Equal(0, host.Dispatcher.PostedCount);

        // Still unbound, so a batch on a thread with no loop is applied.
        Assert.Null(OtherThread.Catch(() => source.Apply([new Op.Insert(1, B)])));
        Assert.Equal([A, B], source.Items);
    }

    [Fact]
    public void A_row_equal_to_the_row_returns_true_and_changes_queues_and_binds_nothing()
    {
        // Filled before this thread has a loop, so the source is unbound.
        var source = Filled(A);
        using var host = new LoopHarness();
        var observer = new RecordingObserver<Batch>();
        var before = source.Items;

        // An equal row that is another instance, as a normalized edit gives.
        Assert.True(source.Update(A.Key, row => row with { Text = "A" }));

        Assert.Same(before, source.Items);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Null(OtherThread.Catch(() => source.Apply([new Op.Insert(1, B)])));

        using var subscription = source.Subscribe(observer);
        Assert.True(source.Update(A.Key, row => row));
        host.Dispatcher.RunPosted();
        Assert.Single(observer.Values);
    }

    [Fact]
    public void An_update_on_a_thread_with_a_loop_binds_the_source()
    {
        // Filled before this thread has a loop, so the source is unbound until the update.
        var source = Filled(A);
        using var host = new LoopHarness();
        Assert.Null(source.Loop);

        source.Update(A.Key, row => row with { Text = "A2" });
        var thrown = OtherThread.Catch(() => source.Apply([new Op.Insert(1, B)]));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.Equal([A with { Text = "A2" }], source.Items);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("another key")]
    [InlineData("a null key")]
    public void A_change_that_returns_a_row_that_is_not_valid_throws_and_nothing_changes(string what)
    {
        using var host = new LoopHarness();
        var source = Filled(A, B);
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        var before = source.Items;

        var thrown = Assert.Throws<ArgumentException>(() => source.Update(B.Key, row => what switch
        {
            "null" => null!,
            "another key" => row with { Key = "key-other" },
            _ => row with { Key = null! },
        }));

        Assert.Equal("change", thrown.ParamName);
        Assert.Equal(
            what == "null"
                ? "The change function given to KeyedListSource<T>.Update returned null. It must return the row, changed or not. The update was not applied. (Parameter 'change')"
                : "The change function given to KeyedListSource<T>.Update returned a row with another key. It must keep the row's key: to give a row another key, remove the row and insert a new one. The update was not applied. (Parameter 'change')",
            thrown.Message);
        Assert.Same(before, source.Items);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Single(observer.Values);
    }

    [Fact]
    public void What_change_throws_reaches_the_caller_and_nothing_changes()
    {
        // Filled before this thread has a loop, so the source is unbound.
        var source = Filled(A);
        using var host = new LoopHarness();
        var broken = new FormatException("Broken.");

        var thrown = Assert.Throws<FormatException>(() => source.Update(A.Key, _ => throw broken));

        Assert.Same(broken, thrown);
        Assert.Equal([A], source.Items);
        Assert.Equal(0, host.Dispatcher.PostedCount);

        // Nothing was bound, and the source is not left busy.
        Assert.Null(OtherThread.Catch(() => source.Apply([new Op.Insert(1, B)])));
        Assert.True(source.Update(B.Key, row => row with { Text = "B2" }));
    }

    [Fact]
    public void A_null_key_or_change_throws()
    {
        var source = Filled(A);

        Assert.Equal("key", Assert.Throws<ArgumentNullException>(() => source.Update(null!, row => row)).ParamName);
        Assert.Equal("change", Assert.Throws<ArgumentNullException>(() => source.Update(A.Key, null!)).ParamName);
    }

    // Update starts on a thread with no loop while the source is unbound, and the loop's thread binds it by subscribing
    // while change runs: the fault comes after change, whatever it returned, and the update applies nothing.
    [Theory]
    [InlineData("changed")]
    [InlineData("equal")]
    [InlineData("null")]
    [InlineData("another key")]
    public void A_source_bound_to_another_threads_loop_while_change_runs_is_a_fault_after_it(string returned)
    {
        // Filled before this thread has a loop, so the source is unbound.
        var source = Filled(A);
        using var host = new LoopHarness();
        var observer = new RecordingObserver<Batch>();
        using var inChange = new ManualResetEventSlim();
        using var bound = new ManualResetEventSlim();
        var calls = 0;
        Exception? thrown = null;
        var worker = new Thread(() => thrown = Record.Exception(() => source.Update(A.Key, row =>
        {
            calls++;
            inChange.Set();
            bound.Wait(TestContext.Current.CancellationToken);
            return returned switch
            {
                "changed" => row with { Text = "A2" },
                "equal" => row,
                "null" => null!,
                _ => row with { Key = "key-other" },
            };
        })));

        worker.Start();
        inChange.Wait(TestContext.Current.CancellationToken);
        using var subscription = source.Subscribe(observer);
        bound.Set();
        worker.Join();

        Assert.IsType<OahuFaultException>(thrown);
        Assert.StartsWith("A batch was applied to a keyed-list source off its loop's thread.", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(1, calls);
        Assert.Single(host.Sink.Faults);
        Assert.Equal([A], source.Items);
        host.Dispatcher.RunPosted();
        Assert.Single(observer.Values);
    }

    // Rows changed while change ran and a row change returned that is not valid: the rows are checked first.
    [Fact]
    public void Rows_changed_while_change_ran_are_reported_before_a_row_that_is_not_valid()
    {
        var source = Filled(A, B);

        var thrown = Assert.Throws<InvalidOperationException>(() => source.Update(B.Key, _ =>
        {
            source.Apply([new Op.Remove(0)]);
            return null!;
        }));

        Assert.StartsWith(RowsChanged, thrown.Message, StringComparison.Ordinal);
        Assert.Equal([B], source.Items);
    }

    [Fact]
    public void An_unknown_key_reads_no_rows_Key()
    {
        var reads = 0;
        var source = new KeyedListSource<CodeRow>();
        source.Apply([new ListOp<CodeRow>.Insert(0, new CodeRow("key-a", "A", onKey: () => reads++))]);
        reads = 0;

        Assert.False(source.Update("key-z", row => row));

        Assert.Equal(0, reads);
    }

    // A row's own code that Update runs, its Key as Update finds the row and its Key and Equals as Update checks the row
    // change returned, cannot update the source: each try is refused, the outer update is the only change, and the
    // source is not left busy.
    [Theory]
    [InlineData("Key", false)]
    [InlineData("Key", true)]
    [InlineData("Equals", false)]
    [InlineData("Equals", true)]
    public void A_rows_own_code_that_calls_Update_while_Update_runs_it_is_refused(string code, bool bound)
    {
        var armed = false;
        var depth = 0;
        var refusals = new List<Exception?>();
        KeyedListSource<CodeRow>? source = null;
        void Meddle()
        {
            if (!armed)
                return;

            // Stops a recursion, should the source let the row's code in.
            if (++depth > 3)
                throw new InsufficientExecutionStackException("Update ran the row's code again.");
            try
            {
                refusals.Add(Record.Exception(() => source!.Update("key-a", row => row.With("Inner"))));
            }
            finally
            {
                depth--;
            }
        }

        source = new KeyedListSource<CodeRow>();
        var kept = new CodeRow("key-a", "A", onKey: code == "Key" ? Meddle : null, onEquals: code == "Equals" ? Meddle : null);
        source.Apply([new ListOp<CodeRow>.Insert(0, kept)]);
        using var host = new LoopHarness();
        var observer = new RecordingObserver<IReadOnlyList<ListOp<CodeRow>>>();
        using var subscription = bound ? source.Subscribe(observer) : null;

        armed = true;
        var found = source.Update("key-a", row => row.With("Outer"));
        armed = false;

        Assert.True(found);
        Assert.NotEmpty(refusals);
        Assert.All(refusals, refusal => Assert.StartsWith(
            "A keyed-list source was changed or subscribed to by a row's own code",
            Assert.IsType<InvalidOperationException>(refusal).Message,
            StringComparison.Ordinal));
        Assert.Equal("Outer", Assert.Single(source.Items).Text);
        if (bound)
        {
            host.Dispatcher.RunPosted();
            Assert.Equal(2, observer.Values.Count);
        }

        // Not left busy.
        Assert.True(source.Update("key-a", row => row.With("After")));
        Assert.Equal("After", Assert.Single(source.Items).Text);
    }

    [Fact]
    public void An_update_off_the_loops_thread_is_a_fault_before_change_is_called_whatever_the_key()
    {
        using var host = new LoopHarness();
        var source = Filled(A);
        using var subscription = source.Subscribe(new RecordingObserver<Batch>());
        var calls = 0;
        Row Count(Row row)
        {
            calls++;
            return row with { Text = "Elsewhere" };
        }

        var known = OtherThread.Catch(() => source.Update(A.Key, Count));
        var unknown = OtherThread.Catch(() => source.Update("key-z", Count));

        Assert.IsType<OahuFaultException>(known);
        Assert.IsType<OahuFaultException>(unknown);
        Assert.StartsWith("A batch was applied to a keyed-list source off its loop's thread.", known.Message, StringComparison.Ordinal);
        Assert.Equal(0, calls);
        Assert.Equal(2, host.Sink.Faults.Count);
        Assert.Equal([A], source.Items);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_source_over_another_systems_rows_refuses_an_update_before_change_is_called(bool collection, bool subscribed)
    {
        using var host = new LoopHarness();
        var source = collection
            ? OahuKeyedList.FromCollection(new ObservableCollection<Row> { A }, row => row)
            : KeyedListSource<Row>.FromConnection(() => [A], _ => new CancellationTokenSource());
        using var subscription = subscribed ? source.Subscribe(new RecordingObserver<Batch>()) : null;
        var calls = 0;

        var thrown = Assert.Throws<InvalidOperationException>(() => source.Update(A.Key, row =>
        {
            calls++;
            return row with { Text = "A2" };
        }));

        Assert.StartsWith(
            "A keyed-list source made with KeyedListSource<T>.FromConnection was changed through Apply, Reconcile or Update of the source itself",
            thrown.Message,
            StringComparison.Ordinal);
        Assert.Equal(0, calls);
        Assert.Equal([A], source.Items);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("apply", true)]
    [InlineData("apply", false)]
    [InlineData("update", true)]
    [InlineData("update", false)]
    [InlineData("equal", true)]
    [InlineData("equal", false)]
    public void A_change_that_changes_the_source_is_refused_and_its_own_change_stands(string inner, bool bound)
    {
        // Unbound: this thread has no loop, and nothing subscribes.
        var host = bound ? new LoopHarness() : null;
        try
        {
            var source = Filled(A, B);
            var observer = new RecordingObserver<Batch>();
            using var subscription = bound ? source.Subscribe(observer) : null;

            var thrown = Assert.Throws<InvalidOperationException>(() => source.Update(B.Key, row =>
            {
                switch (inner)
                {
                    case "apply":
                        source.Apply([new Op.Insert(0, C)]);
                        break;
                    default:
                        source.Update(A.Key, other => other with { Text = "A2" });
                        break;
                }

                return inner == "equal" ? row : row with { Text = "B2" };
            }));

            Assert.StartsWith(RowsChanged, thrown.Message, StringComparison.Ordinal);
            Row[] inside = inner == "apply" ? [C, A, B] : [A with { Text = "A2" }, B];
            Assert.Equal(inside, source.Items);
            if (bound)
            {
                host!.Dispatcher.RunPosted();
                Assert.Equal(
                    inner == "apply" ? [new Op.Insert(0, C)] : [new Op.Replace(0, A with { Text = "A2" })],
                    observer.Values[1]);
                Assert.Equal(2, observer.Values.Count);
            }

            // The source still works.
            Assert.True(source.Update(B.Key, row => row with { Text = "B3" }));
            Assert.Equal(B with { Text = "B3" }, source.Items[^1]);
        }
        finally
        {
            host?.Dispose();
        }
    }

    // An unbound source may be changed on any thread. Another thread's change made while change runs is not lost, and
    // the update does not replace the row by its old index: it is refused.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_unbound_source_changed_on_another_thread_while_change_runs_refuses_the_update(bool equal)
    {
        var source = Filled(A, B);

        var thrown = Assert.Throws<InvalidOperationException>(() => source.Update(B.Key, row =>
        {
            OtherThread.Run(() => source.Apply([new Op.Remove(0)]));
            return equal ? row : row with { Text = "B2" };
        }));

        Assert.StartsWith(RowsChanged, thrown.Message, StringComparison.Ordinal);
        Assert.Equal([B], source.Items);

        // Called again, it updates the row as it is now.
        Assert.True(source.Update(B.Key, row => row with { Text = "B2" }));
        Assert.Equal([B with { Text = "B2" }], source.Items);
    }

    [Fact]
    public void The_refusal_names_no_key_and_no_row()
    {
        var source = Filled(A, B);

        var thrown = Assert.Throws<InvalidOperationException>(() => source.Update(B.Key, row =>
        {
            source.Apply([new Op.Remove(0)]);
            return row with { Text = "B2" };
        }));

        Assert.DoesNotContain("key-", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("B2", thrown.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_update_from_a_rows_Key_while_the_source_checks_a_batch_is_refused(bool bound)
    {
        var source = new KeyedListSource<HookRow>();
        var armed = false;
        var refusals = new List<Exception?>();
        var kept = new HookRow("key-a", "A", () =>
        {
            if (armed)
                refusals.Add(Record.Exception(() => source.Update("key-a", row => row with { Text = "Inner" })));
        });

        // Filled before this thread has a loop, so the source is unbound unless an observer subscribes.
        source.Apply([new ListOp<HookRow>.Insert(0, kept)]);
        using var host = new LoopHarness();
        using var subscription = bound ? source.Subscribe(new RecordingObserver<IReadOnlyList<ListOp<HookRow>>>()) : null;
        var replacement = new HookRow("key-a", "Outer", null);

        armed = true;
        source.Apply([new ListOp<HookRow>.Replace(0, replacement)]);
        armed = false;

        Assert.NotEmpty(refusals);
        Assert.All(refusals, refusal => Assert.StartsWith(
            "A keyed-list source was changed or subscribed to by a row's own code",
            Assert.IsType<InvalidOperationException>(refusal).Message,
            StringComparison.Ordinal));
        Assert.Equal([replacement], source.Items);
    }

    [Fact]
    public void After_the_loop_stops_an_update_changes_Items_and_nothing_is_delivered_or_thrown()
    {
        using var host = new LoopHarness();
        var source = Filled(A);
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        host.Dispatcher.Mode = PostMode.Refuses;
        source.Apply([new Op.Insert(1, B)]);
        Assert.True(host.Loop.IsStopped);
        host.Dispatcher.Mode = PostMode.Queues;

        Assert.True(source.Update(A.Key, row => row with { Text = "A2" }));

        Assert.Equal([A with { Text = "A2" }, B], source.Items);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(0, source.PendingCount);
        host.Loop.Drain();
        Assert.Single(observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_update_past_the_turns_operation_limit_changes_Items_and_stops_delivery()
    {
        using var host = new LoopHarness();
        var source = Filled(A);
        var observer = new RecordingObserver<Batch>();
        using var subscription = source.Subscribe(observer);
        var other = new KeyedListSource<Row>();
        using var otherSubscription = other.Subscribe(new RecordingObserver<Batch>());
        var clears = Enumerable.Repeat<Op>(new Op.Clear(), 1_000_000).ToArray();
        var trigger = new StateSource<int>(0);
        using var triggerSubscription = trigger.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value == 1)
            {
                other.Apply(clears);
                source.Update(A.Key, row => row with { Text = "A2" });
            }
        }));

        trigger.Set(1);
        host.Dispatcher.RunPosted();

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("1,000,000 keyed-list operations", fault.Message);
        Assert.Equal([A with { Text = "A2" }], source.Items);
        Assert.Single(observer.Values);
        Assert.Equal(0, source.PendingCount);
        Assert.Same(fault, host.Sink.TakeEnd());
    }

    private static KeyedListSource<Row> Filled(params Row[] rows)
    {
        var source = new KeyedListSource<Row>();
        source.Apply([.. rows.Select((row, index) => (Op)new Op.Insert(index, row))]);
        return source;
    }

    public sealed record Row(string Key, string Text) : IOahuKeyed;

    // A row that runs an action when its key is read and when it is compared. Its actions take no part in equality.
    private sealed class CodeRow(string name, string text, Action? onKey = null, Action? onEquals = null)
        : IOahuKeyed, IEquatable<CodeRow>
    {
        public string Text { get; } = text;

        public string Key
        {
            get
            {
                onKey?.Invoke();
                return name;
            }
        }

        public CodeRow With(string newText) => new(name, newText, onKey, onEquals);

        public bool Equals(CodeRow? other)
        {
            onEquals?.Invoke();
            return other is not null && other.Name == name && other.Text == Text;
        }

        public override bool Equals(object? obj) => Equals(obj as CodeRow);

        public override int GetHashCode() => HashCode.Combine(name, Text);

        private string Name => name;
    }

    // A row that runs an action when its key is read.
    private sealed record HookRow(string Name, string Text, Action? WhenKeyRead) : IOahuKeyed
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
}

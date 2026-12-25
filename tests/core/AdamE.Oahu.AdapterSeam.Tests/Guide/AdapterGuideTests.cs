using System.Reflection;
using AdamE.Oahu.Generated.Tests;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.AdapterSeam.Tests.Guide;

public sealed class AdapterGuideTests
{
    [Fact]
    public void Each_code_block_of_the_guide_is_compiled_here_as_it_is_written()
    {
        var root = typeof(AdapterGuideTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "RepositoryRoot").Value!;
        var page = Normalized(File.ReadAllText(Path.Combine(root, "docs", "adapters.md")));
        var guide = Path.Combine(root, "tests", "core", "AdamE.Oahu.AdapterSeam.Tests", "Guide");
        var compiled = Normalized(File.ReadAllText(Path.Combine(guide, "AdapterGuide.cs"))) +
            Normalized(File.ReadAllText(Path.Combine(guide, "AdapterGuideTests.cs")));
        var project = Normalized(File.ReadAllText(
            Path.Combine(root, "tests", "core", "AdamE.Oahu.AdapterSeam.Tests", "AdamE.Oahu.AdapterSeam.Tests.csproj")));

        // A block from inside a class, as the test below, is on the page without the class's indentation; so is a
        // project's item group.
        AssertAllIn(PageBlocks.Of(page, "csharp"), compiled);
        AssertAllIn(PageBlocks.Of(page, "xml"), project);
    }

    // The edit-settlement check the page sets for this project is on, and an edit of the draft from a screen passes it.
    [Fact]
    public void An_edit_of_the_draft_from_a_screen_settles_before_the_call_returns()
    {
        Assert.True(AppContext.TryGetSwitch("AdamE.Oahu.VerifyEditSettlement", out var verifies) && verifies);
        using var test = new OahuTestLoop();
        var model = new TodoListViewModel();
        var exporter = OahuExporter.Create<ITodoListViewModel>(new TodoListAdapter(model));
        var sink = new Sink();

        // The draft is the contract's second stream, and its edit is the exporter's first member.
        test.RunAsNativeCall(() =>
        {
            exporter.Connect(sink);
            exporter.Subscribe(1);
        });
        test.RunAsNativeCall(() =>
            exporter.Run(0, new OahuWriter().WriteMessage("Milk", static (writer, value) => writer.WriteString(value))));

        Assert.Equal("Milk", model.Draft);
        Assert.Equal(2, sink.Received);
        test.RunAsNativeCall(exporter.Dispose);
        test.RunPosted();
        test.Finish();
    }

    // <test>
    [Fact]
    public void Adding_an_item_delivers_a_valid_batch_and_clears_the_draft()
    {
        using var test = new OahuTestLoop();
        var screen = new TodoListAdapter(new TodoListViewModel());
        using var check = OahuKeyedListCheck<TodoRow>.Attach(screen.Items);

        test.Run(() =>
        {
            screen.Draft.Edit("Milk");
            screen.Add();
        });

        check.VerifyMatchesItems();
        Assert.Equal([new TodoRow("t0", "Milk", false)], check.Rows);
        Assert.Equal("", screen.Draft.Current);
        Assert.False(screen.CanAdd.Current);
        test.Finish();
    }
    // </test>

    [Fact]
    public void An_item_marked_done_and_archived_moves_to_the_archived_rows()
    {
        using var test = new OahuTestLoop();
        var model = new TodoListViewModel();
        var screen = new TodoListAdapter(model);
        using var items = OahuKeyedListCheck<TodoRow>.Attach(screen.Items);
        using var archived = OahuKeyedListCheck<TodoRow>.Attach(screen.Archived);
        using var headingSubscription = screen.Heading.Subscribe(new Recording<string>());

        test.Run(() =>
        {
            screen.Draft.Edit("Milk");
            Assert.True(screen.CanAdd.Current);
            screen.Add();
            screen.Draft.Edit("Bread");
            screen.Add();
        });
        test.Run(() => model.Items[0].Done = true);
        Assert.Equal([new TodoRow("t0", "Milk", true), new TodoRow("t1", "Bread", false)], items.Rows);

        test.Run(screen.ArchiveDone);
        test.Run(() => model.Heading = "Tomorrow");

        items.VerifyMatchesItems();
        archived.VerifyMatchesItems();
        Assert.Equal([new TodoRow("t1", "Bread", false)], items.Rows);
        Assert.Equal([new TodoRow("t0", "Milk", true)], archived.Rows);
        Assert.Equal("Tomorrow", screen.Heading.Current);
        test.Finish();
    }

    [Fact]
    public void The_adapter_has_the_exporter_the_generator_wrote_for_its_contract()
    {
        using var test = new OahuTestLoop();

        var mount = test.Mount<ITodoListViewModel>(new TodoListAdapter(new TodoListViewModel()));

        Assert.True(mount.Id > 0);
        test.RunAsNativeCall(mount.Dispose);
        test.RunPosted();
        test.Finish();
    }

    [Fact]
    public void A_store_of_ones_own_is_followed_through_its_connection_while_it_is_observed()
    {
        using var test = new OahuTestLoop();
        var store = new NoteStore();
        store.Add(new Note("n0", "First"));
        var rows = NoteRows.From(store);

        using (var check = OahuKeyedListCheck<NoteRow>.Attach(rows))
        {
            test.Run(() =>
            {
                store.Add(new Note("n1", "Second"));
                store.RemoveAt(0);
            });

            check.VerifyMatchesItems();
            Assert.Equal([new NoteRow("n1", "Second")], check.Rows);
        }

        // Disconnected, it reads the store afresh.
        store.Add(new Note("n2", "Third"));
        Assert.Equal([new NoteRow("n1", "Second"), new NoteRow("n2", "Third")], rows.Items);
        test.Finish();
    }

    // raf:a1da81768b: a listener the store calls first removes a note from inside a removal's notice.
    [Fact]
    public void A_store_changed_again_from_inside_a_notice_is_followed()
    {
        using var test = new OahuTestLoop();
        var store = new NoteStore();
        store.Add(new Note("a", "A"));
        store.Add(new Note("b", "B"));
        store.Add(new Note("c", "C"));
        var nested = false;
        store.Changed += change =>
        {
            if (change is NoteChange.Removed && !nested)
            {
                nested = true;
                store.RemoveAt(1);
            }
        };
        var rows = NoteRows.From(store);
        using var check = OahuKeyedListCheck<NoteRow>.Attach(rows);

        test.Run(() => store.RemoveAt(0));

        check.VerifyMatchesItems();
        Assert.Equal([new NoteRow("b", "B")], check.Rows);
        test.Finish();
    }

    [Fact]
    public void A_refused_reconcile_leaves_the_rows_and_the_next_notice_reconciles_them_to_the_store()
    {
        using var test = new OahuTestLoop();
        var store = new NoteStore();
        store.Add(new Note("n0", "First"));
        var rows = NoteRows.From(store);
        using var check = OahuKeyedListCheck<NoteRow>.Attach(rows);

        // A reconcile over two notes with the same Id is refused, and the rows stay as they were.
        test.Run(() => Assert.Throws<ArgumentException>(() => store.Add(new Note("n0", "Again"))));
        Assert.Equal([new NoteRow("n0", "First")], check.Rows);

        // Each later notice reconciles the rows to the store's notes as they are then.
        test.Run(() =>
        {
            store.RemoveAt(0);
            store.Add(new Note("n1", "Second"));
        });
        check.VerifyMatchesItems();
        Assert.Equal([new NoteRow("n0", "Again"), new NoteRow("n1", "Second")], check.Rows);
        test.Finish();
    }

    [Fact]
    public void A_rename_on_a_tasks_own_screen_replaces_its_row_on_the_board()
    {
        using var test = new OahuTestLoop();
        var board = new BoardViewModel();
        var milk = board.Add("Milk");
        var bread = board.Add("Bread");
        var batches = new Recording<IReadOnlyList<ListOp<TaskRow>>>();
        using var subscription = board.Tasks.Subscribe(batches);
        using var check = OahuKeyedListCheck<TaskRow>.Attach(board.Tasks);

        test.Run(() =>
        {
            bread.Rename(" Rye bread ");
            milk.Starred.Set(true);

            // The board's rows have the change at once, before the turn delivers it.
            Assert.Equal([new TaskRow("t0", "Milk", true), new TaskRow("t1", "Rye bread", false)], board.Tasks.Items);
        });

        check.VerifyMatchesItems();
        Assert.Equal(
            [
                new ListOp<TaskRow>.Replace(0, new TaskRow("t0", "Milk", true)),
                new ListOp<TaskRow>.Replace(1, new TaskRow("t1", "Rye bread", false)),
            ],
            batches.Values[^1]);
        Assert.Equal(2, batches.Values.Count);
        test.Finish();
    }

    [Fact]
    public void A_removed_task_is_no_longer_followed_and_a_moved_one_is_still_followed()
    {
        using var test = new OahuTestLoop();
        var board = new BoardViewModel();
        var milk = board.Add("Milk");
        board.Add("Bread");
        var eggs = board.Add("Eggs");
        var batches = new Recording<IReadOnlyList<ListOp<TaskRow>>>();
        using var subscription = board.Tasks.Subscribe(batches);
        using var check = OahuKeyedListCheck<TaskRow>.Attach(board.Tasks);

        test.Run(() =>
        {
            board.Remove(milk);
            board.MoveToTop(eggs);
        });
        var delivered = batches.Values.Count;

        // A change of the removed task reaches no row and delivers nothing; the moved one still replaces its row.
        test.Run(() => milk.Rename("Oat milk"));
        Assert.Equal(delivered, batches.Values.Count);
        test.Run(() => eggs.Starred.Set(true));

        check.VerifyMatchesItems();
        Assert.Equal([new ListOp<TaskRow>.Replace(0, new TaskRow("t2", "Eggs", true))], batches.Values[^1]);
        Assert.Equal([new TaskRow("t2", "Eggs", true), new TaskRow("t1", "Bread", false)], check.Rows);
        test.Finish();
    }

    [Fact]
    public void Moving_a_removed_task_or_the_first_one_to_the_top_changes_and_delivers_nothing()
    {
        using var test = new OahuTestLoop();
        var board = new BoardViewModel();
        var milk = board.Add("Milk");
        var bread = board.Add("Bread");
        var batches = new Recording<IReadOnlyList<ListOp<TaskRow>>>();
        using var subscription = board.Tasks.Subscribe(batches);
        using var check = OahuKeyedListCheck<TaskRow>.Attach(board.Tasks);
        test.Run(() => board.Remove(milk));
        var delivered = batches.Values.Count;

        test.Run(() =>
        {
            board.MoveToTop(milk);
            board.MoveToTop(bread);
        });

        Assert.Equal(delivered, batches.Values.Count);
        check.VerifyMatchesItems();
        Assert.Equal([new TaskRow("t1", "Bread", false)], board.Tasks.Items);
        test.Finish();
    }

    [Fact]
    public void An_error_of_the_stream_behind_the_latest_value_is_a_fault()
    {
        using var test = new OahuTestLoop();
        var numbers = new Rx.BehaviorSubject<int>(1);
        var latest = new LatestValue<int>(0);
        using var connection = numbers.Subscribe(latest);
        var observer = new Recording<int>();
        using var subscription = latest.State.Subscribe(observer);
        test.Run(() => numbers.OnNext(2));
        var error = new FormatException("The stream failed.");

        var fault = Assert.Throws<OahuFaultException>(() => test.Run(() => numbers.OnError(error)));

        Assert.Same(error, fault.InnerException);
        Assert.Equal([1, 2], observer.Values);
        test.Finish();
    }

    private static void AssertAllIn(List<string> blocks, string text)
    {
        Assert.NotEmpty(blocks);
        Assert.All(blocks, block => Assert.True(
            text.Contains(block, StringComparison.Ordinal) || text.Contains(Indented(block), StringComparison.Ordinal),
            "The page's block is not in the samples as it is written:\n" + block));
    }

    private static string Indented(string block) =>
        string.Join("\n", block.Split('\n').Select(line => line.Length == 0 ? line : "    " + line));

    private static string Normalized(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private sealed class Sink : IOahuSink
    {
        public int Received { get; private set; }

        public void Receive(int stream, ReadOnlySpan<byte> message) => Received++;

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
    }
}

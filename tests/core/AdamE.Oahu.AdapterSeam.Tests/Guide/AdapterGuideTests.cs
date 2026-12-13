using System.Reflection;
using System.Text.RegularExpressions;
using AdamE.Oahu.Testing;
using Xunit;

namespace AdamE.Oahu.AdapterSeam.Tests.Guide;

public sealed partial class AdapterGuideTests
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

        var blocks = CodeBlock().Matches(page).Select(match => match.Groups[1].Value).ToList();

        // A block from inside a class, as the test below, is on the page without the class's indentation.
        Assert.NotEmpty(blocks);
        Assert.All(blocks, block => Assert.True(
            compiled.Contains(block, StringComparison.Ordinal) ||
            compiled.Contains(Indented(block), StringComparison.Ordinal),
            "The page's block is not in the samples as it is written:\n" + block));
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

    private static string Indented(string block) =>
        string.Join("\n", block.Split('\n').Select(line => line.Length == 0 ? line : "    " + line));

    private static string Normalized(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    [GeneratedRegex("```csharp\\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex CodeBlock();
}

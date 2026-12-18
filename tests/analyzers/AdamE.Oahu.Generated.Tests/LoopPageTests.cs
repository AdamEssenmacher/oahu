using System.Reflection;
using System.Text.RegularExpressions;
using AdamE.Oahu.Testing;
using Xunit;

namespace AdamE.Oahu.Generated.Tests.LoopPage;

/// <summary>The examples of docs/loop.md that have a test, whose first test here fails when the two differ.</summary>
public sealed partial class LoopPageTests
{
    [Fact]
    public void Each_example_of_the_page_that_has_a_test_is_compiled_here_as_it_is_written()
    {
        var root = typeof(LoopPageTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "RepositoryRoot").Value!;
        var page = Normalized(File.ReadAllText(Path.Combine(root, "docs", "loop.md")));
        var tests = Path.Combine(root, "tests", "analyzers", "AdamE.Oahu.Generated.Tests");

        // The shelf's book and its contract are those of docs/child-screens.md, which ChildStackTests.cs has: one
        // assembly cannot hold two contracts named IBookViewModel, so the two pages show the same two types.
        string[] files = ["LoopPageTests.cs", "ChildStackTests.cs"];

        // What the tests declare: each file's declarations, and the members of each, which are the tests of a class.
        // The page and the files are split in the same way, at a blank line before a line at the margin, or for a
        // member at a class's indentation.
        var declared = files.Select(file => Normalized(File.ReadAllText(Path.Combine(tests, file))).TrimEnd('\n'))
            .SelectMany(text => Declaration().Split(text)).ToHashSet(StringComparer.Ordinal);
        var members = declared.SelectMany(declaration => Member().Split(declaration)).ToHashSet(StringComparer.Ordinal);

        // What each example of the page declares, in the page's order. The page's other C# blocks are a line or a few
        // of a class, which do not compile alone. The names are here so that an example cannot leave the check by
        // losing its test, nor a declaration by leaving the page: what is left would still be in the tests.
        string[][] expected =
        [
            ["IEditorViewModel", "Editor", "Saving_sets_the_title"],
            ["Saving_shows_the_saved_title"],
            ["IBookViewModel", "Book", "IShelfViewModel", "Shelf", "Opening_a_book_closes_the_one_before"],
            ["TaskRow", "Tasks", "Adding_a_task_delivers_a_valid_batch"],
        ];
        var examples = CodeBlock().Matches(page).Select(match => match.Groups[1].Value)
            .Where(block => block.Contains("[Fact]", StringComparison.Ordinal))
            .Select(block => Declaration().Split(block.TrimEnd('\n'))).ToList();
        Assert.Equal(expected, examples.Select(example => example.Select(Name).ToArray()));

        // An example is its types and then its test. Here the types are at the top level and the tests in this class,
        // so each declaration is looked for alone: a type as it is written, a test with this class's indentation. It
        // is the whole of one of the tests' declarations, from its first attribute to its last line: a declaration
        // that had lost its attribute on the page, or its last lines, would still be a part of one.
        Assert.All(examples.SelectMany(example => example), declaration => Assert.True(
            declared.Contains(declaration) || members.Contains(Indented(declaration)),
            "The page's declaration is not one of the tests' as it is written:\n" + declaration));
    }

    [Fact]
    public void Saving_sets_the_title()
    {
        using var test = new OahuTestLoop();
        var editor = new Editor();

        test.Run(editor.SaveAsync);

        Assert.Equal("Saved", editor.Title.Current);
        test.Finish();
    }

    [Fact]
    public void Saving_shows_the_saved_title()
    {
        using var test = new OahuTestLoop();
        using var screen = test.Open<IEditorViewModel>(new Editor());

        test.Run(screen.Model.SaveAsync);

        Assert.Equal(["", "Saved"], screen.Received(model => model.Title));
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void Opening_a_book_closes_the_one_before()
    {
        using var test = new OahuTestLoop();
        Shelf? shelf = null;
        var shelfMount = test.Mount<IShelfViewModel>(scope =>
            shelf = new Shelf(scope, book => test.Mount<IBookViewModel>(book)));

        test.RunAsNativeCall(() => shelf!.Open(new Book("Emma")));
        var first = shelf!.OpenBook.Current;
        test.RunAsNativeCall(() => shelf.Open(new Book("Persuasion")));

        Assert.NotEqual(first, shelf.OpenBook.Current);
        shelfMount.Dispose();
        test.Finish();
    }

    [Fact]
    public void Adding_a_task_delivers_a_valid_batch()
    {
        using var test = new OahuTestLoop();
        var tasks = new Tasks();
        using var check = OahuKeyedListCheck<TaskRow>.Attach(tasks.Rows);

        test.Run(() => tasks.Add("t0", "Milk"));

        check.VerifyMatchesItems();
        test.Finish();
    }

    private static string Indented(string declaration) =>
        string.Join("\n", declaration.Split('\n').Select(line => line.Length == 0 ? line : "    " + line));

    // The name of the type or the method a declaration starts with, or nothing for a block's other text.
    private static string Name(string declaration) => Declared().Match(declaration).Groups[1].Value;

    private static string Normalized(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    [GeneratedRegex("```csharp\\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex CodeBlock();

    // A blank line and then a line that starts at the margin: where one declaration of a block ends and the next starts.
    [GeneratedRegex("\\n\\n(?=\\S)")]
    private static partial Regex Declaration();

    // The same for a member of a class at the margin, such as a test of this class.
    [GeneratedRegex("\\n\\n(?=    \\S)")]
    private static partial Regex Member();

    [GeneratedRegex("\\b(?:interface|class|record|void) (\\w+)")]
    private static partial Regex Declared();
}

[OahuContract]
public interface IEditorViewModel
{
    IOahuState<string> Title { get; }
    Task SaveAsync();
}

public sealed class Editor : IEditorViewModel
{
    public StateSource<string> Title { get; } = new("");

    IOahuState<string> IEditorViewModel.Title => Title;

    public async Task SaveAsync()
    {
        await Task.Yield();
        Title.Set("Saved");
    }
}

[OahuContract]
public interface IShelfViewModel
{
    IOahuState<long> OpenBook { get; }
}

public sealed class Shelf(OahuScope scope, Func<Book, OahuMount> mountBook) : IShelfViewModel
{
    private readonly StateSource<long> _openBook = new(0);
    private OahuMount? _book;

    public IOahuState<long> OpenBook => _openBook;

    public void Open(Book book)
    {
        _book?.Dispose();
        _book = scope.Add(mountBook(book));
        _openBook.Set(_book.Id);
    }
}

public sealed record TaskRow(string Key, string Text) : IOahuKeyed;

public sealed class Tasks
{
    private readonly KeyedListSource<TaskRow> _rows = new();

    public IOahuKeyedList<TaskRow> Rows => _rows;

    public void Add(string key, string text) =>
        _rows.Apply([new ListOp<TaskRow>.Insert(_rows.Items.Count, new TaskRow(key, text))]);
}

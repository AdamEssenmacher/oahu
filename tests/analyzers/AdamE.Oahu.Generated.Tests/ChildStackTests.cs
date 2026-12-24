using System.Reflection;
using AdamE.Oahu.Testing;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>The example of docs/child-screens.md, whose first test fails when the two differ.</summary>
public sealed class ChildStackTests
{
    [Fact]
    public void Each_code_block_of_the_page_but_the_hosts_call_is_compiled_here_as_it_is_written()
    {
        var root = typeof(ChildStackTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "RepositoryRoot").Value!;
        var page = Normalized(File.ReadAllText(Path.Combine(root, "docs", "child-screens.md")));
        var compiled = Normalized(File.ReadAllText(
            Path.Combine(root, "tests", "analyzers", "AdamE.Oahu.Generated.Tests", "ChildStackTests.cs")));
        var blocks = PageBlocks.Of(page, "csharp");

        // The host's call is not compiled here: OahuScreens belongs to the iOS and Android hosts, which this project
        // does not build. It is the one block left out, so a second block that names OahuScreens fails the count.
        var here = blocks.Where(block => !block.Contains("OahuScreens.", StringComparison.Ordinal)).ToList();

        Assert.Equal(blocks.Count - 1, here.Count);

        // The example is the whole of this file after this class, and the page's block is compared with all of it: a
        // block that had lost its first attribute, or its last type, would still be a part of the file.
        var example = compiled[(compiled.IndexOf("\n}\n\n", StringComparison.Ordinal) + 4)..];
        Assert.Equal(example, Assert.Single(here));

        // The Blazor host's tests and its conformance app compile a copy, which they cannot take from this project.
        var blazor = Normalized(File.ReadAllText(
            Path.Combine(root, "tests", "blazor", "AdamE.Oahu.Blazor.Tests", "Library.cs")));
        Assert.EndsWith("this file too.\n\n" + example, blazor, StringComparison.Ordinal);
    }

    // The conformance app compiles these files. Only the last block is a part of a component.
    [Fact]
    public void Each_Razor_block_of_the_page_is_a_component_of_the_Blazor_conformance_app()
    {
        var root = typeof(ChildStackTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "RepositoryRoot").Value!;
        var blocks = PageBlocks.Of(Normalized(File.ReadAllText(Path.Combine(root, "docs", "child-screens.md"))), "razor");

        Assert.Collection(
            blocks,
            block => Assert.Equal(Component("LibraryRoot"), block),
            block => Assert.Equal(Component("LibraryView"), block),
            block => Assert.StartsWith(block, Component("MixedPath"), StringComparison.Ordinal));

        string Component(string name) => Normalized(File.ReadAllText(Path.Combine(
            root, "tests", "blazor", "AdamE.Oahu.Blazor.Conformance", "ChildScreens", name + ".razor")));
    }

    [Fact]
    public void A_pop_of_several_screens_closes_them_top_first_and_keeps_the_rest()
    {
        using var test = new OahuTestLoop();
        var shown = new Shown(test);
        shown.Open("Emma", "Persuasion", "Sanditon");
        var path = shown.Library.Path.Current;

        test.RunAsNativeCall(() => shown.Library.PopTo(1));

        Assert.Equal([path[0]], shown.Library.Path.Current);
        Assert.Equal(["Sanditon", "Persuasion"], shown.Closed);
        Assert.Equal([OahuMountState.Open, OahuMountState.Closed, OahuMountState.Closed], shown.Books.Select(book => book.State));
        shown.Mount.Dispose();
        test.Finish();
    }

    [Fact]
    public void A_pop_the_view_model_starts_outside_a_native_call_closes_the_screen()
    {
        using var test = new OahuTestLoop();
        var shown = new Shown(test);
        shown.Open("Emma", "Persuasion");

        test.Run(() => shown.Library.PopTo(1));

        Assert.Equal([shown.Books[0].Id], shown.Library.Path.Current);
        Assert.Equal(["Persuasion"], shown.Closed);
        shown.Mount.Dispose();
        test.Finish();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_count_that_is_not_shorter_than_the_path_changes_nothing(int count)
    {
        using var test = new OahuTestLoop();
        var shown = new Shown(test);
        shown.Open("Emma", "Persuasion");
        var path = shown.Library.Path.Current;

        test.RunAsNativeCall(() => shown.Library.PopTo(count));

        Assert.Equal(path, shown.Library.Path.Current);
        Assert.Empty(shown.Closed);
        shown.Mount.Dispose();
        test.Finish();
    }

    [Fact]
    public void Closing_the_library_closes_the_books_still_open_and_none_twice()
    {
        using var test = new OahuTestLoop();
        var shown = new Shown(test);
        shown.Open("Emma", "Persuasion", "Sanditon");
        test.RunAsNativeCall(() => shown.Library.PopTo(2));

        shown.Mount.Dispose();

        Assert.Equal(["Sanditon", "Persuasion", "Emma"], shown.Closed);
        test.Finish();
    }

    // A library on a test loop, the mount of each book it opened, and the titles of those that closed, in order.
    private sealed class Shown
    {
        private readonly OahuTestLoop _test;
        private Library? _library;

        public Shown(OahuTestLoop test)
        {
            _test = test;
            Mount = test.Mount<ILibraryViewModel>(scope => _library = new Library(scope, title =>
            {
                var book = test.Mount<IBookViewModel>(new Book(title), new OnDispose(() => Closed.Add(title)));
                Books.Add(book);
                return book;
            }));
        }

        public OahuMount Mount { get; }

        public Library Library => _library!;

        public List<OahuMount> Books { get; } = [];

        public List<string> Closed { get; } = [];

        public void Open(params string[] titles)
        {
            foreach (var title in titles)
                _test.RunAsNativeCall(() => Library.Open(title));
        }
    }

    private sealed class OnDispose(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private static string Normalized(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}

[OahuContract]
public interface IBookViewModel
{
    IOahuState<string> Title { get; }
}

public sealed class Book(string title) : IBookViewModel
{
    public IOahuState<string> Title { get; } = new StateSource<string>(title);
}

[OahuContract]
public interface ILibraryViewModel
{
    IOahuState<OahuList<long>> Path { get; }

    void Open(string title);
    void PopTo(int count);
}

public sealed class Library(OahuScope scope, Func<string, OahuMount> mountBook) : ILibraryViewModel
{
    private readonly StateSource<OahuList<long>> _path = new([]);
    private readonly List<OahuMount> _books = [];

    public IOahuState<OahuList<long>> Path => _path;

    public void Open(string title)
    {
        _books.Add(scope.Add(mountBook(title)));
        Publish();
    }

    public void PopTo(int count)
    {
        if (count < 0 || count >= _books.Count)
            return;

        var popped = _books[count..];
        _books.RemoveRange(count, popped.Count);
        Publish();
        for (var index = popped.Count - 1; index >= 0; index--)
            popped[index].Dispose();
    }

    private void Publish() => _path.Set(_books.Select(book => book.Id).ToOahuList());
}

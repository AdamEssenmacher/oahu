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
            Path.Combine(root, "tests", "analyzers", "AdamE.Oahu.Generated.Tests", "Library.cs")));
        var blocks = PageBlocks.Of(page, "csharp");

        // This project does not reference a platform host. Only the hosts' calls are left out: the one for iOS and
        // the one the GTK and Qt hosts share. A third block that names OahuScreens fails the count.
        var here = blocks.Where(block => !block.Contains("OahuScreens.", StringComparison.Ordinal)).ToList();

        Assert.Equal(blocks.Count - 2, here.Count);

        // Compare every declaration after the namespace, including the first contract attribute.
        var example = compiled[(compiled.IndexOf("\n\n", StringComparison.Ordinal) + 2)..];
        Assert.Equal(example, Assert.Single(here));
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

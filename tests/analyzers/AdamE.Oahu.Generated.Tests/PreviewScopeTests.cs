using System.Text.Json;
using AdamE.Oahu.Generated.Tests.LoopPage;
using AdamE.Oahu.Testing;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// The fixture docs/previews.md shows for a view model that composes child screens: the shelf of docs/loop.md, with
/// its generated exporter, captured as an app's build captures it.
/// </summary>
public sealed class PreviewScopeTests
{
    // This assembly's one fixture. The shelf's open book is a child's mount in the scope the fixture was given, and
    // the capture's screen closes the scope, so the mount is closed when the capture returns.
    [Fact]
    public void A_fixture_of_a_view_model_that_composes_a_child_screen_is_captured_and_its_child_closed()
    {
        using var output = new MemoryStream();

        OahuPreviews.Capture(typeof(ShelfPreviews).Assembly, output);

        using var json = JsonDocument.Parse(output.ToArray());
        var preview = Assert.Single(json.RootElement.GetProperty("previews").EnumerateArray());
        Assert.Equal("ShelfViewModel.A_book_open", preview.GetProperty("id").GetString());
        Assert.Single(preview.GetProperty("streams").EnumerateArray());
        Assert.Equal(OahuMountState.Closed, ShelfPreviews.Book!.State);
    }
}

internal static class ShelfPreviews
{
    // The mount of the book the fixture opened.
    public static OahuMount? Book { get; private set; }

    [OahuPreview]
    public static IShelfViewModel A_book_open(OahuTestLoop loop, OahuScope scope)
    {
        var shelf = new Shelf(scope, book => Book = loop.Mount<IBookViewModel>(book));
        loop.RunAsNativeCall(() => shelf.Open(new Book("Emma")));
        return shelf;
    }
}

using Xunit;
using Xunit.Sdk;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// What the tests of a page rely on in <see cref="PageBlocks"/>: every code block of the page has a tag the pages
/// use, and a block is the one the page shows, in each case where reading the fences line by line would differ.
/// </summary>
public sealed class PageBlocksTests
{
    [Fact]
    public void The_blocks_with_a_tag_are_read_in_the_pages_order_without_the_others()
    {
        const string page = "Text.\n\n```csharp\nvar a = 1;\n```\n\n```xml\n<A />\n```\n\n```csharp\nvar b = 2;\n\nvar c = 3;\n```\n";

        Assert.Equal(["var a = 1;\n", "var b = 2;\n\nvar c = 3;\n"], PageBlocks.Of(page, "csharp"));
        Assert.Equal(["<A />\n"], PageBlocks.Of(page, "xml"));
        Assert.Empty(PageBlocks.Of(page, "swift"));
    }

    // Each of these is a C# block that a pattern for "```csharp" and a line end does not find.
    [Theory]
    [InlineData("```cs")]
    [InlineData("```c#")]
    [InlineData("```CSharp")]
    [InlineData("```csharp title=\"Shelf.cs\"")]
    [InlineData("``` csharp title")]
    [InlineData("```")]
    [InlineData("~~~cs")]
    [InlineData("> ```cs")]
    [InlineData("- ```cs")]
    [InlineData("1. ```cs")]
    public void A_block_with_a_tag_the_pages_do_not_use_fails_whichever_tag_is_asked_for(string fence)
    {
        var page = $"```csharp\nvar a = 1;\n```\n\n{fence}\nvar b = 2;\n";

        var failure = Assert.ThrowsAny<XunitException>(() => PageBlocks.Of(page, "xml"));

        Assert.Contains("Line 5 of the page starts a code block with the tag", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_code_block_written_by_indentation_fails()
    {
        var failure = Assert.ThrowsAny<XunitException>(() => PageBlocks.Of("Text.\n\n    var a = 1;\n", "csharp"));

        Assert.Contains("Line 3 of the page starts a code block written by indentation", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("```csharp \nvar a = 1;\n```\n")]
    [InlineData("``` csharp\nvar a = 1;\n```\n")]
    [InlineData("````csharp\nvar a = 1;\n````\n")]
    [InlineData("~~~csharp\nvar a = 1;\n~~~\n")]
    [InlineData("> ```csharp\n> var a = 1;\n> ```\n")]
    [InlineData("- ```csharp\n  var a = 1;\n  ```\n")]
    [InlineData("1. A step:\n\n    ```csharp\n    var a = 1;\n    ```\n\n2. Another.\n")]
    [InlineData("Text.\n\n```csharp\nvar a = 1;\n")]
    public void A_block_is_read_however_its_fences_are_written_and_wherever_it_is(string page)
    {
        Assert.Equal(["var a = 1;\n"], PageBlocks.Of(page, "csharp"));
    }

    [Fact]
    public void A_block_in_a_list_is_read_without_its_fences_indentation()
    {
        const string page = "1. A step:\n\n    ```csharp\n    if (a)\n        b();\n\n    ```\n\n2. Another.\n";

        Assert.Equal(["if (a)\n    b();\n\n"], PageBlocks.Of(page, "csharp"));
    }

    // Markdown ends a block at a fence followed by spaces or tabs. Read as the block's text, that line would hide
    // every block up to the next fence: here, the C# one.
    [Theory]
    [InlineData("```\t")]
    [InlineData("``` \t ")]
    [InlineData("````")]
    [InlineData("   ```")]
    public void A_block_ends_at_a_fence_followed_by_spaces_or_tabs(string close)
    {
        var page = $"```text\nabc\n{close}\n\n```csharp\nbroken();\n```\n";

        Assert.Equal(["broken();\n"], PageBlocks.Of(page, "csharp"));
        Assert.Equal(["abc\n"], PageBlocks.Of(page, "text"));
    }

    // Markdown does not end a block at a fence indented four spaces or more, and shows what follows as the block's
    // text, up to the next fence at the margin. The block read is that whole one, not the part before the line.
    [Fact]
    public void A_fence_indented_four_spaces_does_not_end_its_block()
    {
        const string page = "```csharp\nvar a = 1;\n    ```\n\nProse the page shows as code.\n\n```\n";

        Assert.Equal(["var a = 1;\n    ```\n\nProse the page shows as code.\n\n"], PageBlocks.Of(page, "csharp"));
    }

    // The list item ends at the line at the margin, and Markdown ends its block there with no fence. Read on to the
    // next fence, the block would hide the C# one after it.
    [Fact]
    public void A_block_in_a_list_item_ends_where_the_item_ends()
    {
        const string page = "1. A step:\n\n    ```text\n    abc\nNot in the list.\n\n```csharp\nbroken();\n```\n";

        Assert.Equal(["broken();\n"], PageBlocks.Of(page, "csharp"));
        Assert.Equal(["abc\n"], PageBlocks.Of(page, "text"));
    }

    [Fact]
    public void A_shorter_fence_inside_a_block_is_the_blocks_text()
    {
        const string page = "````text\n```cs\nvar a = 1;\n```\n````\n";

        Assert.Equal(["```cs\nvar a = 1;\n```\n"], PageBlocks.Of(page, "text"));
        Assert.Empty(PageBlocks.Of(page, "csharp"));
    }

    [Fact]
    public void A_line_of_text_that_starts_with_a_code_span_starts_no_block()
    {
        Assert.Empty(PageBlocks.Of("```cs``` is not a tag the pages use.\n", "csharp"));
    }
}

using Xunit;
using Xunit.Sdk;

namespace AdamE.Oahu.Generated.Tests;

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
    public void A_block_with_a_tag_the_pages_do_not_use_fails_whichever_tag_is_asked_for(string fence)
    {
        var page = $"```csharp\nvar a = 1;\n```\n\n{fence}\nvar b = 2;\n{fence[..3]}\n";

        var failure = Assert.ThrowsAny<XunitException>(() => PageBlocks.Of(page, "xml"));

        Assert.Contains("Line 5 of the page", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("```csharp ")]
    [InlineData("``` csharp")]
    [InlineData("````csharp")]
    [InlineData("~~~csharp")]
    public void A_block_whose_fence_is_written_another_way_is_read(string fence)
    {
        var close = fence.TrimEnd(' ', 'c', 's', 'h', 'a', 'r', 'p');

        Assert.Equal(["var a = 1;\n"], PageBlocks.Of($"{fence}\nvar a = 1;\n{close}\n", "csharp"));
    }

    [Fact]
    public void A_block_in_a_list_is_read_without_its_fences_indentation()
    {
        const string page = "1. A step:\n\n    ```csharp\n    if (a)\n        b();\n\n    ```\n\n2. Another.\n";

        Assert.Equal(["if (a)\n    b();\n\n"], PageBlocks.Of(page, "csharp"));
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

    [Fact]
    public void A_block_that_does_not_end_fails()
    {
        var failure = Assert.ThrowsAny<XunitException>(() => PageBlocks.Of("Text.\n\n```csharp\nvar a = 1;\n", "csharp"));

        Assert.Contains("line 3", failure.Message, StringComparison.Ordinal);
    }
}

using System.Text;
using Markdig;
using Markdig.Syntax;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// The code blocks of a page of docs, for a test that compares the page's examples with the code it compiles. The
/// adapter guide's test, in another project, compiles this file too.
/// </summary>
/// <remarks>
/// Markdig reads the page as CommonMark, so a block here is what the page shows as one, with the text it shows,
/// wherever the block is and however its fences are written: in a list or a quote, indented, or ended by the end of
/// what holds it. Every code block of the page must have a fence with one of the tags the pages use, or the test
/// that reads the page fails, so that no block of a page is left unread.
/// </remarks>
internal static class PageBlocks
{
    // Every tag the pages give a block. A block with another tag, or with none, fails the test that reads its page: a
    // C# block under "cs" or "c#", or with a title after its tag, would otherwise be one that no test compares.
    private static readonly string[] Tags = ["csharp", "json", "kotlin", "mermaid", "razor", "sh", "swift", "text", "xml"];

    /// <summary>
    /// The text of each block of the page that has the tag, in the page's order: the block's lines as the page shows
    /// them, each with its line end.
    /// </summary>
    public static List<string> Of(string page, string tag)
    {
        var blocks = new List<string>();
        foreach (var block in Markdown.Parse(page).Descendants<CodeBlock>())
        {
            // A block written by indentation alone has no fence, and so no tag.
            var line = block.Line + 1;
            var fenced = block as FencedCodeBlock;
            Assert.True(
                fenced is not null,
                $"Line {line} of the page starts a code block written by indentation, which has no tag. A code " +
                "block is written between fences, with its language as the first fence's tag.");

            // The tag is all that follows the fence: a title after the language makes another tag.
            var found = $"{fenced.Info} {fenced.Arguments}".Trim();
            Assert.True(
                Tags.Contains(found),
                $"Line {line} of the page starts a code block with the tag \"{found}\", which is not one the pages " +
                $"use ({string.Join(", ", Tags)}). C# is written under csharp, so that its test reads it; a new " +
                "language is added to PageBlocks.");

            if (found != tag)
                continue;
            var text = new StringBuilder();
            for (var index = 0; index < fenced.Lines.Count; index++)
                text.Append(fenced.Lines.Lines[index].Slice.AsSpan()).Append('\n');
            blocks.Add(text.ToString());
        }

        return blocks;
    }
}

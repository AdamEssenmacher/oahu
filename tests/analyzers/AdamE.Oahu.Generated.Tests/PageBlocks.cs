using System.Text;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// The fenced code blocks of a page of docs, for a test that compares the page's examples with the code it compiles.
/// The adapter guide's test, in another project, compiles this file too.
/// </summary>
internal static class PageBlocks
{
    // Every tag the pages give a block. A block with another tag, or with none, fails the test that reads its page: a
    // C# block under "cs" or "c#", or with a title after its tag, would otherwise be one that no test compares.
    private static readonly string[] Tags = ["csharp", "json", "kotlin", "mermaid", "sh", "swift", "text", "xml"];

    /// <summary>
    /// The text of each block of the page that has the tag, in the page's order: the block's lines without its
    /// fence's indentation, each with its line end. The page's line ends are "\n".
    /// </summary>
    public static List<string> Of(string page, string tag)
    {
        var blocks = new List<string>();
        var lines = page.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            // A block starts at a line of three or more backticks or tildes, after spaces only, and then its tag. A
            // line with a backtick after its first ones is text that starts with a code span.
            var start = lines[i].TrimStart(' ');
            if (!start.StartsWith("```", StringComparison.Ordinal) && !start.StartsWith("~~~", StringComparison.Ordinal))
                continue;
            var fence = start.Length - start.TrimStart(start[0]).Length;
            var found = start[fence..].Trim();
            if (start[0] == '`' && found.Contains('`'))
                continue;

            var first = i + 1;
            Assert.True(
                Tags.Contains(found),
                $"Line {first} of the page starts a code block with the tag \"{found}\", which is not one the pages " +
                $"use ({string.Join(", ", Tags)}). C# is written under csharp, so that its test reads it; a new " +
                "language is added to PageBlocks.");

            // The block ends at a line of at least as many of the same character and nothing else but spaces. A
            // block in a list is indented with its fence, and its text is what follows that indentation.
            var indent = lines[i].Length - start.Length;
            var text = new StringBuilder();
            for (i++; ; i++)
            {
                Assert.True(i < lines.Length, $"The code block that starts on line {first} of the page does not end.");
                var line = lines[i].Trim(' ');
                if (line.Length >= fence && line.All(c => c == start[0]))
                    break;
                var spaces = lines[i].Length - lines[i].TrimStart(' ').Length;
                text.Append(lines[i].AsSpan(Math.Min(indent, spaces))).Append('\n');
            }

            if (found == tag)
                blocks.Add(text.ToString());
        }

        return blocks;
    }
}

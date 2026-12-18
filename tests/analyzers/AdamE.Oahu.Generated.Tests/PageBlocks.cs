using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// The fenced code blocks of a page of docs, for a test that compares the page's examples with the code it compiles.
/// The adapter guide's test, in another project, compiles this file too.
/// </summary>
/// <remarks>
/// <para>
/// It reads one way of writing a block, and fails for anything else that Markdown could take for one, so that no
/// block of a page is left unread. A block it reads starts at a line of spaces, three or more backticks or tildes,
/// and one of the tags the pages use. Each of its lines that is not blank is indented at least as its fence is. It
/// ends at a line of that indentation or more, at least as many of the same character, and then spaces or tabs.
/// </para>
/// <para>
/// It fails for a fence after a quote's mark, a list item's marker or a tab; for a tag the pages do not use, or none;
/// for a line of a block that is indented less than the block's fence, where a list item may end and the block with
/// it; and for a block that does not end. It may take for a block what Markdown does not, such as a fence in an HTML
/// comment, and reads it or fails for it too.
/// </para>
/// </remarks>
internal static partial class PageBlocks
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
            // A line with a backtick after its first ones is text that starts with a code span, and starts no block.
            var opening = Opening().Match(lines[i]);
            if (!opening.Success)
                continue;
            var fence = opening.Groups["fence"].Value;
            var found = opening.Groups["tag"].Value.Trim(' ', '\t');
            if (fence[0] == '`' && found.Contains('`'))
                continue;

            var first = i + 1;
            var before = opening.Groups["before"].Value;
            Assert.True(
                before.All(c => c == ' '),
                $"Line {first} of the page starts a code block after a quote's \">\", a list item's marker or a tab, " +
                "where PageBlocks does not read one. A block starts on a line of its own, after spaces only.");
            Assert.True(
                Tags.Contains(found),
                $"Line {first} of the page starts a code block with the tag \"{found}\", which is not one the pages " +
                $"use ({string.Join(", ", Tags)}). C# is written under csharp, so that its test reads it; a new " +
                "language is added to PageBlocks.");

            var text = new StringBuilder();
            for (i++; ; i++)
            {
                Assert.True(i < lines.Length, $"The code block that starts on line {first} of the page does not end.");
                var line = lines[i].Trim(' ', '\t');
                var spaces = lines[i].Length - lines[i].TrimStart(' ').Length;
                Assert.True(
                    spaces >= before.Length || line.Length == 0,
                    $"Line {i + 1} of the page is in the code block that starts on line {first}, and is indented " +
                    "less than the block's fence. A list item may end there, and the block with it, so each line " +
                    "of a block, its last included, is indented at least as its fence is.");
                if (line.Length >= fence.Length && line.All(c => c == fence[0]))
                    break;
                text.Append(lines[i].AsSpan(Math.Min(before.Length, spaces))).Append('\n');
            }

            if (found == tag)
                blocks.Add(text.ToString());
        }

        return blocks;
    }

    // A fence and what is before it on its line: spaces, tabs, a quote's marks and list items' markers, in any order.
    // After the fence is its tag.
    [GeneratedRegex(@"^(?<before>(?:[ \t>]|[-*+](?=[ \t])|[0-9]{1,9}[.)](?=[ \t]))*)(?<fence>`{3,}|~{3,})(?<tag>.*)$")]
    private static partial Regex Opening();
}

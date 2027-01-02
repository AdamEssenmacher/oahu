using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace AdamE.Oahu.Cli;

/// <summary>Adds items to an MSBuild file's text without touching the rest of it.</summary>
internal static class ProjectFile
{
    /// <summary>
    /// Returns the text with one new item group, holding the items, in front of the closing <c>Project</c> tag. Every
    /// other character stays as it is: a byte order mark, the line endings, the comments and the layout. The new lines
    /// take the line ending in front of the closing tag and the indentation of the file's first indented element.
    /// </summary>
    /// <param name="path">The file's path, for a message.</param>
    /// <param name="text">The file's text.</param>
    /// <param name="items">The items to add, each written on one line.</param>
    /// <param name="condition">The item group's condition, or null for none.</param>
    /// <exception cref="InvalidDataException">
    /// The text is not an MSBuild file's, or has no single closing <c>Project</c> tag to write in front of.
    /// </exception>
    public static string Add(string path, string text, IEnumerable<XElement> items, string? condition)
    {
        XElement root;
        try
        {
            root = XElement.Parse(text.TrimStart('\uFEFF'));
        }
        catch (XmlException e)
        {
            throw new InvalidDataException($"{path} is not well-formed XML: {e.Message}");
        }

        // A comment or a string that holds the tag's text would make the place to write ambiguous, and a project
        // written as one empty element has no closing tag at all. The tag is matched as XML allows it to be written,
        // with white space before its end, so that the one found is the only text that can be the root's.
        var closes = Regex.Matches(text, @"</Project\s*>");
        var end = closes.Count == 1 ? closes[0].Index : -1;
        if (root.Name.LocalName != "Project" || end < 0)
            throw new InvalidDataException(NoPlace(path));

        // The line ending is the one in front of the closing tag, where the group goes: a file can hold a stray line
        // of the other kind.
        var line = text.LastIndexOf('\n', end) + 1;
        var newline = line > 1 && text[line - 2] == '\r' ? "\r\n" : "\n";
        var indented = Regex.Match(text, @"\n([ \t]+)<");
        var indent = indented.Success ? indented.Groups[1].Value : "  ";

        // The closing tag keeps its own line when it has one, with whatever indentation it has.
        var ownLine = string.IsNullOrWhiteSpace(text[line..end]);
        var block = new StringBuilder(ownLine ? "" : newline);
        block.Append(indent).Append(condition is null ? "<ItemGroup>" : $"<ItemGroup Condition=\"{condition}\">").Append(newline);
        foreach (var item in items)
            block.Append(indent).Append(indent).Append(item.ToString(SaveOptions.DisableFormatting)).Append(newline);
        block.Append(indent).Append("</ItemGroup>").Append(newline);
        var edited = text.Insert(ownLine ? line : end, block.ToString());

        // The text was edited, not the document, so the result is read back: the group has to be the root's last
        // element, with the items in it. Text that only looks like the closing tag, as in a comment after a root
        // written as one empty element, fails this whatever its layout.
        var added = XElement.Parse(edited.TrimStart('\uFEFF')).Elements().LastOrDefault();
        if (added?.Name.LocalName != "ItemGroup" || added.Elements().Count() != items.Count() || XElement.Parse(edited.TrimStart('\uFEFF')).Elements().Count() != root.Elements().Count() + 1)
            throw new InvalidDataException(NoPlace(path));
        return edited;
    }

    private static string NoPlace(string path) =>
        $"{path} has no single closing </Project> tag for init to write in front of. Add the settings by hand, as docs/cli.md lists them.";
}

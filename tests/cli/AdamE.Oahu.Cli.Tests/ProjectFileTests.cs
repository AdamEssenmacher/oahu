using System.Xml.Linq;
using Xunit;

namespace AdamE.Oahu.Cli.Tests;

/// <summary>
/// The edit of a project file's text: one item group in front of the closing tag, in the file's own line ending and
/// indentation, with every other character kept.
/// </summary>
public sealed class ProjectFileTests
{
    private static readonly XElement[] Items =
    [
        new("PackageReference", new XAttribute("Include", "A"), new XAttribute("Version", "1.0.0")),
        new("ProjectReference", new XAttribute("Include", "../B & C/B.csproj")),
    ];

    private static string Add(string text, string? condition = null) => ProjectFile.Add("App.csproj", text, Items, condition);

    [Fact]
    public void The_group_takes_the_files_indentation_and_line_ending()
    {
        var text = "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n\t<PropertyGroup />\r\n</Project>\r\n";

        Assert.Equal(
            "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n\t<PropertyGroup />\r\n" +
            "\t<ItemGroup>\r\n\t\t<PackageReference Include=\"A\" Version=\"1.0.0\" />\r\n\t\t<ProjectReference Include=\"../B &amp; C/B.csproj\" />\r\n\t</ItemGroup>\r\n" +
            "</Project>\r\n",
            Add(text));
    }

    [Theory]
    [InlineData("<Project>\n  <!-- </Project> -->\n</Project >\n")]
    [InlineData("<Project>\n  <!-- </Project > -->\n</Project>\n")]
    [InlineData("<Project>\n  <!-- </Project\n> -->\n</Project>\n")]
    public void A_closing_tag_in_a_comment_beside_the_real_one_however_written_is_refused(string text) =>
        Assert.Throws<InvalidDataException>(() => Add(text));

    [Theory]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" /> <!-- </Project> -->")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />\n<!--\n</Project>\n-->\n")]
    [InlineData("<Project><PropertyGroup><A><![CDATA[ </Project> ]]></A></PropertyGroup></Project >")]
    public void Text_that_only_looks_like_the_closing_tag_is_not_written_in_front_of(string text) =>
        Assert.Throws<InvalidDataException>(() => Add(text));

    [Fact]
    public void A_closing_tag_written_with_white_space_is_written_in_front_of()
    {
        var edited = Add("<Project>\n  <PropertyGroup />\n</Project\n>\n");

        Assert.EndsWith("  </ItemGroup>\n</Project\n>\n", edited);
        Assert.Equal(2, XElement.Parse(edited).Elements().Count());
    }

    [Fact]
    public void The_line_ending_is_the_one_in_front_of_the_closing_tag()
    {
        var pasted = "<Project>\n  <!-- pasted from another machine -->\r\n  <PropertyGroup />\n</Project>\n";
        var windows = "<Project>\r\n  <PropertyGroup />\r\n</Project>";

        Assert.DoesNotContain("\r", Add(pasted).Replace("-->\r\n", ""));
        Assert.EndsWith("  </ItemGroup>\r\n</Project>", Add(windows));
        Assert.DoesNotContain("\n", Add(windows).Replace("\r\n", ""));
    }

    [Fact]
    public void A_byte_order_mark_a_comment_and_a_missing_last_line_ending_are_kept()
    {
        var text = "\uFEFF<Project>\n  <!-- the app's own -->\n  <PropertyGroup />\n</Project>";

        var edited = Add(text);

        Assert.StartsWith("\uFEFF<Project>\n  <!-- the app's own -->\n  <PropertyGroup />\n  <ItemGroup>\n    <PackageReference", edited);
        Assert.EndsWith("  </ItemGroup>\n</Project>", edited);
    }

    [Fact]
    public void A_closing_tag_that_shares_its_line_gets_the_group_on_lines_of_its_own()
    {
        Assert.Equal(
            "<Project><PropertyGroup />\n  <ItemGroup>\n    <PackageReference Include=\"A\" Version=\"1.0.0\" />\n    <ProjectReference Include=\"../B &amp; C/B.csproj\" />\n  </ItemGroup>\n</Project>",
            Add("<Project><PropertyGroup /></Project>"));
    }

    [Fact]
    public void An_indented_closing_tag_keeps_its_indentation()
    {
        Assert.EndsWith("    </ItemGroup>\n  </Project>\n", Add("<Project>\n    <PropertyGroup />\n  </Project>\n"));
    }

    [Fact]
    public void A_condition_is_written_on_the_group()
    {
        var condition = "$([MSBuild]::GetTargetPlatformIdentifier('$(TargetFramework)')) == 'ios'";

        var edited = Add("<Project>\n</Project>\n", condition);

        Assert.Contains($"  <ItemGroup Condition=\"{condition}\">\n", edited);
        Assert.Equal(condition, XElement.Parse(edited).Element("ItemGroup")!.Attribute("Condition")!.Value);
    }

    [Theory]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />")]
    [InlineData("<Project>\n  <!-- </Project> -->\n</Project>")]
    [InlineData("<Solution>\n</Solution>")]
    [InlineData("<Project>\n  <PropertyGroup>\n</Project>")]
    public void A_file_with_no_single_closing_tag_to_write_in_front_of_is_refused(string text)
    {
        var e = Assert.Throws<InvalidDataException>(() => Add(text));

        Assert.StartsWith("App.csproj ", e.Message);
    }
}

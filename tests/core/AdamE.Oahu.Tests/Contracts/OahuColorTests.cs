using System.Globalization;
using System.Runtime.CompilerServices;
using Xunit;

namespace AdamE.Oahu.Tests.Contracts;

public sealed class OahuColorTests
{
    public sealed record Category(string Name, OahuColor Color);

    [Fact]
    public void The_components_are_the_ones_given()
    {
        var color = new OahuColor(1, 2, 3, 4);

        Assert.Equal(1, color.Red);
        Assert.Equal(2, color.Green);
        Assert.Equal(3, color.Blue);
        Assert.Equal(4, color.Alpha);
    }

    [Fact]
    public void The_three_component_constructor_builds_an_opaque_color()
    {
        var color = new OahuColor(1, 2, 3);

        Assert.Equal(1, color.Red);
        Assert.Equal(2, color.Green);
        Assert.Equal(3, color.Blue);
        Assert.Equal(255, color.Alpha);
        Assert.Equal(new OahuColor(1, 2, 3, 255), color);
        Assert.Equal(255, new OahuColor(0, 0, 0).Alpha);
    }

    [Fact]
    public void It_has_two_constructors_and_read_only_components()
    {
        // The parameterless constructor of every struct is not declared, so it is not listed here.
        var constructors = typeof(OahuColor).GetConstructors()
            .Select(c => string.Join(", ", c.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name)))
            .Order(StringComparer.Ordinal);
        Assert.Equal(["Byte red, Byte green, Byte blue", "Byte red, Byte green, Byte blue, Byte alpha"], constructors);

        Assert.All(typeof(OahuColor).GetProperties(), property => Assert.Null(property.SetMethod));
        Assert.Equal(
            ["Alpha", "Blue", "Green", "Red"],
            typeof(OahuColor).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Null(typeof(OahuColor).GetMethod("Deconstruct"));
    }

    [Fact]
    public void The_default_is_transparent_black()
    {
        Assert.Equal(new OahuColor(0, 0, 0, 0), default);
        Assert.Equal(new OahuColor(0, 0, 0, 0), new OahuColor());
        Assert.NotEqual(new OahuColor(0, 0, 0), default);
    }

    [Fact]
    public void Colors_with_the_same_components_are_equal()
    {
        var left = new OahuColor(0x12, 0x34, 0x56, 0x80);
        var right = new OahuColor(0x12, 0x34, 0x56, 0x80);

        Assert.True(left == right);
        Assert.False(left != right);
        Assert.True(left.Equals(right));
        Assert.True(left.Equals((object)right));
        Assert.True(EqualityComparer<OahuColor>.Default.Equals(left, right));
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    [Theory]
    [InlineData(0x13, 0x34, 0x56, 0x80)]
    [InlineData(0x12, 0x35, 0x56, 0x80)]
    [InlineData(0x12, 0x34, 0x57, 0x80)]
    [InlineData(0x12, 0x34, 0x56, 0x81)]
    public void Colors_that_differ_in_one_component_are_not_equal(byte red, byte green, byte blue, byte alpha)
    {
        var color = new OahuColor(0x12, 0x34, 0x56, 0x80);
        var other = new OahuColor(red, green, blue, alpha);

        Assert.False(color == other);
        Assert.True(color != other);
        Assert.False(color.Equals(other));
    }

    [Fact]
    public void A_transparent_color_keeps_its_components()
    {
        // The alpha is straight, not premultiplied, so two invisible colors are still two colors.
        var transparentWhite = new OahuColor(255, 255, 255, 0);

        Assert.Equal(255, transparentWhite.Red);
        Assert.NotEqual(default, transparentWhite);
    }

    [Fact]
    public void It_is_not_equal_to_another_type()
    {
        var color = new OahuColor(1, 2, 3, 4);

        Assert.False(color.Equals(null));
        Assert.False(color.Equals((object)0x01020304));
    }

    [Fact]
    public void Hash_codes_spread_across_the_components()
    {
        var hashes = new HashSet<int>();
        for (var i = 0; i < 256; i++)
        {
            hashes.Add(new OahuColor((byte)i, 0, 0, 0).GetHashCode());
            hashes.Add(new OahuColor(0, (byte)i, 0, 0).GetHashCode());
            hashes.Add(new OahuColor(0, 0, (byte)i, 0).GetHashCode());
            hashes.Add(new OahuColor(0, 0, 0, (byte)i).GetHashCode());
        }

        // Four components of 256 values each, with the all-zero color counted once.
        Assert.Equal(4 * 255 + 1, hashes.Count);
    }

    [Theory]
    [InlineData(0, 0, 0, 0, "#00000000")]
    [InlineData(255, 255, 255, 255, "#ffffffff")]
    [InlineData(0xab, 0x0c, 0x01, 0x80, "#ab0c0180")]
    [InlineData(0x1e, 0x88, 0xe5, 0xff, "#1e88e5ff")]
    public void Its_text_is_rrggbbaa_in_lowercase_hex(byte red, byte green, byte blue, byte alpha, string text)
    {
        Assert.Equal(text, new OahuColor(red, green, blue, alpha).ToString());
    }

    [Fact]
    public void Its_text_does_not_depend_on_the_culture()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
            Assert.Equal("#0a0b0c0d", new OahuColor(10, 11, 12, 13).ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void A_record_with_a_color_field_compares_by_the_color()
    {
        var work = new Category("Work", new OahuColor(0x1e, 0x88, 0xe5));

        Assert.Equal(work, new Category("Work", new OahuColor(0x1e, 0x88, 0xe5, 255)));
        Assert.NotEqual(work, work with { Color = new OahuColor(0x1e, 0x88, 0xe5, 128) });
        Assert.Equal("Category { Name = Work, Color = #1e88e5ff }", work.ToString());
    }

    [Fact]
    public void It_is_a_four_byte_struct()
    {
        Assert.True(typeof(OahuColor).IsValueType);
        Assert.Equal(4, Unsafe.SizeOf<OahuColor>());
    }
}

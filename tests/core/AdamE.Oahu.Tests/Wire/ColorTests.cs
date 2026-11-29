using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Wire;

public sealed class ColorTests
{
    [Theory]
    [InlineData(0x00, 0x00, 0x00, 0x00, "00000000")]
    [InlineData(0x00, 0x00, 0x00, 0xff, "000000ff")]
    [InlineData(0xff, 0xff, 0xff, 0xff, "ffffffff")]
    [InlineData(0xff, 0x00, 0x00, 0xff, "ff0000ff")]
    [InlineData(0x00, 0xff, 0x00, 0xff, "00ff00ff")]
    [InlineData(0x00, 0x00, 0xff, 0xff, "0000ffff")]
    [InlineData(0xff, 0x00, 0x00, 0x80, "ff000080")]
    [InlineData(0xff, 0xff, 0xff, 0x00, "ffffff00")]
    [InlineData(0x12, 0x34, 0x56, 0x80, "12345680")]
    [InlineData(0x01, 0x7f, 0x80, 0xfe, "017f80fe")]
    public void A_color_is_written_as_red_green_blue_alpha_and_read_back_exactly(
        byte red, byte green, byte blue, byte alpha, string hex)
    {
        var value = new OahuColor(red, green, blue, alpha);

        var writer = new OahuWriter();
        writer.WriteColor(value);

        Assert.Equal(hex, Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(Hex.Bytes(hex));
        Assert.Equal(value, reader.ReadColor());
        reader.EnsureEnd();
    }

    [Fact]
    public void Every_value_of_each_component_round_trips_in_its_own_byte()
    {
        var writer = new OahuWriter();
        for (var i = 0; i < 256; i++)
            writer.WriteColor(new OahuColor((byte)i, (byte)(255 - i), (byte)(i ^ 0x5a), (byte)(i * 7)));

        Assert.Equal(256 * 4, writer.WrittenCount);

        var bytes = writer.WrittenSpan;
        var reader = new OahuReader(bytes);
        for (var i = 0; i < 256; i++)
        {
            Assert.Equal((byte)i, bytes[i * 4]);
            Assert.Equal((byte)(255 - i), bytes[i * 4 + 1]);
            Assert.Equal((byte)(i ^ 0x5a), bytes[i * 4 + 2]);
            Assert.Equal((byte)(i * 7), bytes[i * 4 + 3]);
            Assert.Equal(new OahuColor((byte)i, (byte)(255 - i), (byte)(i ^ 0x5a), (byte)(i * 7)), reader.ReadColor());
        }

        reader.EnsureEnd();
    }

    [Theory]
    [InlineData("")]
    [InlineData("ff")]
    [InlineData("ff00")]
    [InlineData("123456")]
    public void Input_that_ends_inside_the_color_is_rejected(string hex)
    {
        var exception = Assert.Throws<OahuFormatException>(() =>
        {
            var reader = new OahuReader(Hex.Bytes(hex));
            reader.ReadColor();
        });

        Assert.Equal(0, exception.Offset);
        Assert.Equal("The input ends inside a color that starts at byte offset 0.", exception.Message);
    }

    [Fact]
    public void A_truncated_color_after_the_start_names_its_offset_and_does_not_move_the_reader()
    {
        var input = Hex.Bytes("ff0000ff123456");
        var reader = new OahuReader(input);
        Assert.Equal(new OahuColor(255, 0, 0), reader.ReadColor());

        OahuFormatException? exception = null;
        try
        {
            reader.ReadColor();
        }
        catch (OahuFormatException caught)
        {
            exception = caught;
        }

        Assert.NotNull(exception);
        Assert.Equal(4, exception.Offset);
        Assert.Equal("The input ends inside a color that starts at byte offset 4.", exception.Message);
        Assert.Equal(3, reader.Remaining);
    }

    [Fact]
    public void Writing_and_reading_a_color_allocate_nothing()
    {
        var value = new OahuColor(0x12, 0x34, 0x56, 0x80);
        var writer = new OahuWriter();

        Assert.Equal(0, Allocations.Smallest(() => WriteAndRead(writer, value)));

        static void WriteAndRead(OahuWriter writer, OahuColor value)
        {
            writer.Reset();
            writer.WriteColor(value);
            var reader = new OahuReader(writer.WrittenSpan);
            Assert.True(reader.ReadColor() == value);
        }
    }

    [Fact]
    public void Colors_mixed_with_other_values_are_read_in_the_order_written()
    {
        var writer = new OahuWriter(1);
        writer.WriteColor(new OahuColor(0x80, 0x80, 0x80, 0x80));
        writer.WriteInt(-65);
        writer.WriteColor(default);
        writer.WriteDouble(1.5);
        writer.WritePresence(true);
        writer.WriteColor(new OahuColor(0xff, 0x00, 0x00));
        writer.WriteString("€");

        Assert.Equal(
            "80808080" + "8101" + "00000000" + "000000000000f83f" + "01" + "ff0000ff" + "03e282ac",
            Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal(new OahuColor(0x80, 0x80, 0x80, 0x80), reader.ReadColor());
        Assert.Equal(-65, reader.ReadInt());
        Assert.Equal(default, reader.ReadColor());
        Assert.Equal(1.5, reader.ReadDouble());
        Assert.True(reader.ReadPresence());
        Assert.Equal(new OahuColor(0xff, 0x00, 0x00), reader.ReadColor());
        Assert.Equal("€", reader.ReadString());
        reader.EnsureEnd();
    }

    [Fact]
    public void A_list_of_colors_is_its_count_then_four_bytes_for_each()
    {
        OahuList<OahuColor> colors = [new(0xff, 0x00, 0x00), default, new(0x12, 0x34, 0x56, 0x80)];

        var writer = new OahuWriter();
        writer.WriteList(colors, static (w, color) => w.WriteColor(color));

        Assert.Equal("03" + "ff0000ff" + "00000000" + "12345680", Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal(colors, reader.ReadList(static (ref OahuReader r) => r.ReadColor()));
        reader.EnsureEnd();
    }
}

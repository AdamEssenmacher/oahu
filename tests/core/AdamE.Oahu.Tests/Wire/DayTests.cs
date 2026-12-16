using System.Globalization;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Wire;

public sealed class DayTests
{
    private const int MinDays = -719_162;
    private const int MaxDays = 2_932_896;

    [Theory]
    [InlineData("1970-01-01", 0, "00")]
    [InlineData("1970-01-02", 1, "02")]
    [InlineData("1969-12-31", -1, "01")]
    [InlineData("2024-02-29", 19_782, "8cb502")]
    [InlineData("1582-10-10", -141_432, "efa111")]
    [InlineData("0001-01-01", MinDays, "f3e457")]
    [InlineData("0001-01-02", MinDays + 1, "f1e457")]
    [InlineData("9999-12-30", MaxDays - 1, "be82e602")]
    [InlineData("9999-12-31", MaxDays, "c082e602")]
    public void A_day_is_written_as_days_since_1970_01_01_and_read_back_exactly(string text, int days, string hex)
    {
        var value = Parse(text);

        var writer = new OahuWriter();
        writer.WriteDay(value);

        Assert.Equal(hex, Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(Hex.Bytes(hex));
        Assert.Equal(value, reader.ReadDay());
        reader.EnsureEnd();

        var intWriter = new OahuWriter();
        intWriter.WriteInt(days);
        Assert.Equal(hex, Hex.Of(intWriter.WrittenSpan));
    }

    [Fact]
    public void The_smallest_and_largest_DateOnly_are_written_as_the_earliest_and_latest_days()
    {
        var writer = new OahuWriter();
        writer.WriteDay(DateOnly.MinValue);
        writer.WriteDay(DateOnly.MaxValue);

        Assert.Equal("f3e457" + "c082e602", Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal(DateOnly.MinValue, reader.ReadDay());
        Assert.Equal(DateOnly.MaxValue, reader.ReadDay());
        reader.EnsureEnd();
    }

    [Fact]
    public void A_longer_than_shortest_encoding_is_accepted()
    {
        var reader = new OahuReader(Hex.Bytes("8000"));
        Assert.Equal(Parse("1970-01-01"), reader.ReadDay());
        reader.EnsureEnd();
    }

    [Theory]
    [InlineData("f5e457", MinDays - 1)]
    [InlineData("c282e602", MaxDays + 1)]
    [InlineData("c282e68200", MaxDays + 1)]
    [InlineData("ffffffff0f", int.MinValue)]
    [InlineData("feffffff0f", int.MaxValue)]
    public void A_day_outside_the_range_of_DateOnly_is_rejected(string hex, int days)
    {
        var input = Hex.Bytes(hex);
        var reader = new OahuReader(input);

        OahuFormatException? exception = null;
        var previous = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        try
        {
            CultureInfo.CurrentCulture = culture;
            reader.ReadDay();
        }
        catch (OahuFormatException caught)
        {
            exception = caught;
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }

        Assert.NotNull(exception);
        Assert.Equal(0, exception.Offset);
        Assert.Equal(OutOfRangeMessage(0, days), exception.Message);
        Assert.Equal(input.Length, reader.Remaining);
    }

    [Theory]
    [InlineData("00f5e457", MinDays - 1)]
    [InlineData("00c282e602", MaxDays + 1)]
    public void A_rejected_day_after_the_start_names_its_offset_and_does_not_move_the_reader(string hex, int days)
    {
        var input = Hex.Bytes(hex);
        var reader = new OahuReader(input);
        Assert.Equal(Parse("1970-01-01"), reader.ReadDay());

        OahuFormatException? exception = null;
        try
        {
            reader.ReadDay();
        }
        catch (OahuFormatException caught)
        {
            exception = caught;
        }

        Assert.NotNull(exception);
        Assert.Equal(1, exception.Offset);
        Assert.Equal(OutOfRangeMessage(1, days), exception.Message);
        Assert.Equal(input.Length - 1, reader.Remaining);
    }

    [Theory]
    [InlineData("", "The input ends inside a variable-length integer that starts at byte offset 0.")]
    [InlineData("8cb5", "The input ends inside a variable-length integer that starts at byte offset 0.")]
    [InlineData(
        "8080808010",
        "The int at byte offset 0 does not fit in 32 bits: its zigzag-encoded value 4294967296 is larger than 4294967295.")]
    [InlineData("ffffffffffffffffff8101", "The variable-length integer at byte offset 0 is longer than 10 bytes.")]
    public void A_malformed_integer_is_rejected_as_for_an_int(string hex, string message)
    {
        var exception = Assert.Throws<OahuFormatException>(() =>
        {
            var reader = new OahuReader(Hex.Bytes(hex));
            reader.ReadDay();
        });

        Assert.Equal(0, exception.Offset);
        Assert.Equal(message, exception.Message);
    }

    [Fact]
    public void Days_across_the_whole_range_round_trip_exactly()
    {
        var random = new Random(20_261_214);
        var values = new List<DateOnly> { DateOnly.MinValue, DateOnly.MaxValue, Parse("2024-02-29") };
        for (var i = 0; i < 1_000; i++)
            values.Add(DateOnly.FromDayNumber(random.Next(DateOnly.MinValue.DayNumber, DateOnly.MaxValue.DayNumber + 1)));

        var writer = new OahuWriter();
        foreach (var value in values)
            writer.WriteDay(value);

        var reader = new OahuReader(writer.WrittenSpan);
        foreach (var value in values)
            Assert.Equal(value, reader.ReadDay());

        reader.EnsureEnd();
    }

    [Fact]
    public void Writing_and_reading_a_day_allocate_nothing()
    {
        var value = Parse("2024-02-29");
        var writer = new OahuWriter();

        Assert.Equal(0, Allocations.Smallest(() => WriteAndRead(writer, value)));

        static void WriteAndRead(OahuWriter writer, DateOnly value)
        {
            writer.Reset();
            writer.WriteDay(value);
            var reader = new OahuReader(writer.WrittenSpan);
            Assert.True(reader.ReadDay() == value);
        }
    }

    private static DateOnly Parse(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string OutOfRangeMessage(int start, int days) =>
        $"The day at byte offset {start} is {days.ToString(CultureInfo.InvariantCulture)} days from 1970-01-01, " +
        "outside the range from -719162 (0001-01-01) to 2932896 (9999-12-31).";
}

using System.Globalization;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Wire;

public sealed class TimeOfDayTests
{
    private const long MaxTicks = 863_999_999_999;

    [Theory]
    [InlineData(0L, "00")]
    [InlineData(1L, "02")]
    [InlineData(333_000_000_000L, "8088c685b113")]
    [InlineData(432_000_000_000L, "8080a7d39219")]
    [InlineData(MaxTicks - 1, "fcffcda6a532")]
    [InlineData(MaxTicks, "feffcda6a532")]
    public void A_time_of_day_is_written_as_ticks_since_midnight_and_read_back_exactly(long ticks, string hex)
    {
        var value = new TimeOnly(ticks);

        var writer = new OahuWriter();
        writer.WriteTime(value);

        Assert.Equal(hex, Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(Hex.Bytes(hex));
        Assert.Equal(ticks, reader.ReadTime().Ticks);
        reader.EnsureEnd();

        var longWriter = new OahuWriter();
        longWriter.WriteLong(ticks);
        Assert.Equal(hex, Hex.Of(longWriter.WrittenSpan));
    }

    [Fact]
    public void The_smallest_and_largest_TimeOnly_are_written_as_midnight_and_the_latest_time_of_day()
    {
        var writer = new OahuWriter();
        writer.WriteTime(TimeOnly.MinValue);
        writer.WriteTime(TimeOnly.MaxValue);
        writer.WriteTime(new TimeOnly(9, 15));

        Assert.Equal("00" + "feffcda6a532" + "8088c685b113", Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal(TimeOnly.MinValue, reader.ReadTime());
        Assert.Equal(TimeOnly.MaxValue, reader.ReadTime());
        Assert.Equal(new TimeOnly(9, 15), reader.ReadTime());
        reader.EnsureEnd();
    }

    [Fact]
    public void A_longer_than_shortest_encoding_is_accepted()
    {
        var reader = new OahuReader(Hex.Bytes("8200"));
        Assert.Equal(1L, reader.ReadTime().Ticks);
        reader.EnsureEnd();
    }

    [Theory]
    [InlineData("01", -1L)]
    [InlineData("8080cea6a532", MaxTicks + 1)]
    [InlineData("8080cea6a5b200", MaxTicks + 1)]
    [InlineData("ffffffffffffffffff01", long.MinValue)]
    [InlineData("feffffffffffffffff01", long.MaxValue)]
    public void A_time_of_day_outside_the_range_of_TimeOnly_is_rejected(string hex, long ticks)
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
            reader.ReadTime();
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
        Assert.Equal(OutOfRangeMessage(0, ticks), exception.Message);
        Assert.Equal(input.Length, reader.Remaining);
    }

    [Theory]
    [InlineData("0001", -1L)]
    [InlineData("008080cea6a532", MaxTicks + 1)]
    public void A_rejected_time_of_day_after_the_start_names_its_offset_and_does_not_move_the_reader(
        string hex, long ticks)
    {
        var input = Hex.Bytes(hex);
        var reader = new OahuReader(input);
        Assert.Equal(TimeOnly.MinValue, reader.ReadTime());

        OahuFormatException? exception = null;
        try
        {
            reader.ReadTime();
        }
        catch (OahuFormatException caught)
        {
            exception = caught;
        }

        Assert.NotNull(exception);
        Assert.Equal(1, exception.Offset);
        Assert.Equal(OutOfRangeMessage(1, ticks), exception.Message);
        Assert.Equal(input.Length - 1, reader.Remaining);
    }

    [Theory]
    [InlineData("", "The input ends inside a variable-length integer that starts at byte offset 0.")]
    [InlineData("8088c6", "The input ends inside a variable-length integer that starts at byte offset 0.")]
    [InlineData("ffffffffffffffffff02", "The variable-length integer at byte offset 0 does not fit in 64 bits.")]
    [InlineData("ffffffffffffffffff8101", "The variable-length integer at byte offset 0 is longer than 10 bytes.")]
    public void A_malformed_integer_is_rejected_as_for_a_long(string hex, string message)
    {
        var exception = Assert.Throws<OahuFormatException>(() =>
        {
            var reader = new OahuReader(Hex.Bytes(hex));
            reader.ReadTime();
        });

        Assert.Equal(0, exception.Offset);
        Assert.Equal(message, exception.Message);
    }

    [Fact]
    public void Times_of_day_across_the_whole_range_round_trip_exactly()
    {
        var random = new Random(20_261_214);
        var values = new List<TimeOnly> { TimeOnly.MinValue, TimeOnly.MaxValue };
        for (var i = 0; i < 1_000; i++)
            values.Add(new TimeOnly(random.NextInt64(0, MaxTicks + 1)));

        var writer = new OahuWriter();
        foreach (var value in values)
            writer.WriteTime(value);

        var reader = new OahuReader(writer.WrittenSpan);
        foreach (var value in values)
            Assert.Equal(value, reader.ReadTime());

        reader.EnsureEnd();
    }

    [Fact]
    public void Writing_and_reading_a_time_of_day_allocate_nothing()
    {
        var value = new TimeOnly(9, 15);
        var writer = new OahuWriter();

        Assert.Equal(0, Allocations.Smallest(() => WriteAndRead(writer, value)));

        static void WriteAndRead(OahuWriter writer, TimeOnly value)
        {
            writer.Reset();
            writer.WriteTime(value);
            var reader = new OahuReader(writer.WrittenSpan);
            Assert.True(reader.ReadTime() == value);
        }
    }

    private static string OutOfRangeMessage(int start, long ticks) =>
        $"The time of day at byte offset {start} is {ticks.ToString(CultureInfo.InvariantCulture)} ticks from " +
        "midnight, outside the range from 0 (00:00) to 863999999999 (23:59:59.9999999).";
}

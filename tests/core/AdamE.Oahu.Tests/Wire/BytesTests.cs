using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Wire;

public sealed class BytesTests
{
    // Keep each value made in the allocation tests reachable, so that the runtime cannot drop the work.
    private static OahuBytes _bytes;
    private static object? _sink;

    [Theory]
    [InlineData("", "00")]
    [InlineData("00", "0100")]
    [InlineData("deadbeef", "04deadbeef")]
    [InlineData("c328", "02c328")]
    [InlineData("8001", "028001")]
    public void A_bytes_value_is_written_as_its_length_and_bytes_and_read_back(string value, string hex)
    {
        var writer = new OahuWriter();
        writer.WriteBytes(OahuBytes.Create(Hex.Bytes(value)));

        Assert.Equal(hex, Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(Hex.Bytes(hex));
        Assert.Equal(value, Hex.Of(reader.ReadBytes().AsSpan()));
        reader.EnsureEnd();
    }

    [Theory]
    [InlineData(0, "00")]
    [InlineData(1, "01")]
    [InlineData(127, "7f")]
    [InlineData(128, "8001")]
    [InlineData(16_383, "ff7f")]
    [InlineData(16_384, "808001")]
    [InlineData(1_048_576, "808040")]
    [InlineData(1_000_003, "c3843d")]
    public void Values_of_every_length_round_trip_with_their_length_as_a_count(int length, string lengthHex)
    {
        var content = new byte[length];
        new Random(length).NextBytes(content);

        var writer = new OahuWriter();
        writer.WriteBool(true);
        writer.WriteBytes(OahuBytes.Create(content));
        writer.WriteBool(false);

        var written = writer.GetCompletedSpan();
        Assert.Equal(1 + (lengthHex.Length / 2) + length + 1, written.Length);
        Assert.Equal(lengthHex, Hex.Of(written.Slice(1, lengthHex.Length / 2)));
        Assert.True(written.Slice(1 + (lengthHex.Length / 2), length).SequenceEqual(content));

        var reader = new OahuReader(written);
        Assert.True(reader.ReadBool());
        var read = reader.ReadBytes();
        Assert.False(reader.ReadBool());
        reader.EnsureEnd();

        Assert.Equal(length, read.Length);
        Assert.True(read.AsSpan().SequenceEqual(content));
        Assert.True(read == OahuBytes.Create(content));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void The_bytes_do_not_depend_on_the_buffer_capacity(int initialCapacity)
    {
        var writer = new OahuWriter(initialCapacity);
        writer.WriteBytes(OahuBytes.Create([1, 2, 3, 4, 5]));
        writer.WriteBytes(default);

        Assert.Equal("050102030405" + "00", Hex.Of(writer.GetCompletedSpan()));
    }

    [Fact]
    public void A_value_read_does_not_change_when_the_input_changes()
    {
        var input = Hex.Bytes("03aabbcc");
        var reader = new OahuReader(input);
        var read = reader.ReadBytes();

        input.AsSpan().Fill(0);

        Assert.Equal("aabbcc", Hex.Of(read.AsSpan()));
        Assert.Equal("aabbcc", Hex.Of(read.AsMemory().Span));
    }

    [Fact]
    public void A_value_written_does_not_change_the_message_when_its_source_changes()
    {
        byte[] source = [1, 2];
        var writer = new OahuWriter();
        writer.WriteBytes(OahuBytes.Create(source));

        source[0] = 9;

        Assert.Equal("020102", Hex.Of(writer.WrittenSpan));
    }

    [Theory]
    [InlineData("01", 1, 0)]
    [InlineData("05ab", 5, 1)]
    [InlineData("8001" + "ab", 128, 1)]
    [InlineData("ffffffff07" + "abcd", int.MaxValue, 2)]
    public void A_length_larger_than_the_bytes_left_is_rejected_and_does_not_move_the_reader(
        string hex, int length, int available)
    {
        var input = Hex.Bytes(hex);
        var reader = new OahuReader(input);

        var exception = Catch(ref reader);

        Assert.NotNull(exception);
        Assert.Equal(0, exception.Offset);
        Assert.Equal(ExceedsMessage(0, length, available), exception.Message);
        Assert.Equal(input.Length, reader.Remaining);
    }

    [Fact]
    public void A_length_one_above_the_bytes_left_is_rejected_and_one_equal_to_them_is_read()
    {
        var exact = new OahuReader(Hex.Bytes("03abcdef"));
        Assert.Equal("abcdef", Hex.Of(exact.ReadBytes().AsSpan()));
        exact.EnsureEnd();

        var input = Hex.Bytes("04abcdef");
        var reader = new OahuReader(input);
        var exception = Catch(ref reader);

        Assert.NotNull(exception);
        Assert.Equal(ExceedsMessage(0, 4, 3), exception.Message);
        Assert.Equal(input.Length, reader.Remaining);
    }

    [Fact]
    public void A_rejected_value_after_the_start_names_the_offset_of_its_length_and_does_not_move_the_reader()
    {
        var input = Hex.Bytes("02abcd" + "8001" + "ff");
        var reader = new OahuReader(input);
        Assert.Equal("abcd", Hex.Of(reader.ReadBytes().AsSpan()));

        var exception = Catch(ref reader);

        Assert.NotNull(exception);
        Assert.Equal(3, exception.Offset);
        Assert.Equal(ExceedsMessage(3, 128, 1), exception.Message);
        Assert.Equal(input.Length - 3, reader.Remaining);
    }

    [Fact]
    public void A_huge_length_is_rejected_without_allocating_it()
    {
        var input = Hex.Bytes("00" + "ffffffff07" + "616263");
        var reader = new OahuReader(input);
        Assert.True(reader.ReadBytes().IsEmpty);

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var exception = Catch(ref reader);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.NotNull(exception);
        Assert.Equal(1, exception.Offset);
        Assert.Equal(ExceedsMessage(1, int.MaxValue, 3), exception.Message);
        Assert.Equal(8, reader.Remaining);
        Assert.True(allocated < 1_000_000, $"The failed read allocated {allocated} bytes.");
    }

    [Theory]
    [InlineData("", "The input ends inside a variable-length integer that starts at byte offset 0.")]
    [InlineData("80", "The input ends inside a variable-length integer that starts at byte offset 0.")]
    [InlineData("8080808080808080808000", "The variable-length integer at byte offset 0 is longer than 10 bytes.")]
    [InlineData("8080808008", "The count 2147483648 at byte offset 0 is larger than the largest count, 2147483647.")]
    [InlineData(
        "ffffffffffffffffff01" + "ab",
        "The count 18446744073709551615 at byte offset 0 is larger than the largest count, 2147483647.")]
    public void A_malformed_length_is_rejected_as_a_count_and_does_not_move_the_reader(string hex, string message)
    {
        var input = Hex.Bytes(hex);
        var reader = new OahuReader(input);

        var exception = Catch(ref reader);

        Assert.NotNull(exception);
        Assert.Equal(0, exception.Offset);
        Assert.Equal(message, exception.Message);
        Assert.Equal(input.Length, reader.Remaining);
    }

    [Fact]
    public void An_empty_value_is_one_byte_and_a_list_can_hold_it()
    {
        OahuList<OahuBytes> list = [default, OahuBytes.Create([0xab]), OahuBytes.Create([1, 2])];
        var writer = new OahuWriter();
        writer.WriteList(list, static (w, item) => w.WriteBytes(item));

        Assert.Equal("030001ab020102", Hex.Of(writer.GetCompletedSpan()));

        var reader = new OahuReader(writer.WrittenSpan);
        var read = reader.ReadList(static (ref OahuReader r) => r.ReadBytes());
        reader.EnsureEnd();

        Assert.True(read == list);
        Assert.True(read[0].IsEmpty);
    }

    [Fact]
    public void A_list_whose_item_is_cut_short_is_rejected_at_the_item_s_length()
    {
        var exception = Assert.Throws<OahuFormatException>(() =>
        {
            var reader = new OahuReader(Hex.Bytes("0201ab03cd"));
            reader.ReadList(static (ref OahuReader r) => r.ReadBytes());
        });

        Assert.Equal(3, exception.Offset);
        Assert.Equal(ExceedsMessage(3, 3, 1), exception.Message);
    }

    [Fact]
    public void An_absent_value_differs_from_a_present_empty_one()
    {
        var writer = new OahuWriter();
        foreach (var value in new OahuBytes?[] { null, default(OahuBytes), OahuBytes.Create([0xab, 0xcd]) })
        {
            writer.WritePresence(value.HasValue);
            if (value is { } present)
                writer.WriteBytes(present);
        }

        Assert.Equal("00" + "0100" + "0102abcd", Hex.Of(writer.GetCompletedSpan()));

        var reader = new OahuReader(writer.WrittenSpan);
        OahuBytes? absent = reader.ReadPresence() ? reader.ReadBytes() : null;
        OahuBytes? empty = reader.ReadPresence() ? reader.ReadBytes() : null;
        OahuBytes? present2 = reader.ReadPresence() ? reader.ReadBytes() : null;
        reader.EnsureEnd();

        Assert.Null(absent);
        Assert.True(empty is { IsEmpty: true });
        Assert.True(present2 == OahuBytes.Create([0xab, 0xcd]));
        Assert.False(absent == empty);
    }

    [Fact]
    public void Bytes_values_mixed_with_other_values_are_read_in_the_order_written()
    {
        var writer = new OahuWriter();
        writer.WriteString("a");
        writer.WriteBytes(OahuBytes.Create([0x61]));
        writer.WriteInt(-1);
        writer.WriteBytes(default);
        writer.WriteString("");

        var reader = new OahuReader(writer.GetCompletedSpan());
        Assert.Equal("a", reader.ReadString());
        Assert.Equal("61", Hex.Of(reader.ReadBytes().AsSpan()));
        Assert.Equal(-1, reader.ReadInt());
        Assert.True(reader.ReadBytes().IsEmpty);
        Assert.Equal("", reader.ReadString());
        reader.EnsureEnd();
    }

    [Fact]
    public void Writing_a_value_allocates_nothing()
    {
        var value = OahuBytes.Create(new byte[300]);
        var writer = new OahuWriter(1_024);

        Assert.Equal(0, Allocations.Smallest(() =>
        {
            writer.Reset();
            writer.WriteBytes(value);
            writer.WriteBytes(default);
        }));
    }

    [Fact]
    public void Reading_the_empty_value_allocates_nothing()
    {
        var input = Hex.Bytes("00");

        Assert.Equal(0, Allocations.Smallest(() =>
        {
            var reader = new OahuReader(input);
            _bytes = reader.ReadBytes();
        }));
        Assert.True(_bytes.IsEmpty);
    }

    [Fact]
    public void Reading_a_value_allocates_only_its_array()
    {
        var writer = new OahuWriter();
        writer.WriteBytes(OahuBytes.Create(new byte[40]));
        var input = writer.WrittenSpan.ToArray();

        var arrayOnly = Allocations.Smallest(() => _sink = new byte[40]);
        var read = Allocations.Smallest(() =>
        {
            var reader = new OahuReader(input);
            _bytes = reader.ReadBytes();
        });

        Assert.True(arrayOnly > 0);
        Assert.Equal(arrayOnly, read);
        Assert.Equal(40, _bytes.Length);
    }

    private static OahuFormatException? Catch(ref OahuReader reader)
    {
        try
        {
            reader.ReadBytes();
            return null;
        }
        catch (OahuFormatException caught)
        {
            return caught;
        }
    }

    private static string ExceedsMessage(int start, int length, int available) =>
        $"The bytes value at byte offset {start} is {length} byte(s) long, but only {available} byte(s) remain after " +
        "its length.";
}

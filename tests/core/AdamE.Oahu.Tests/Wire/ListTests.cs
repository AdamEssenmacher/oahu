using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Wire;

public sealed class ListTests
{
    // Keep each array and list made in the allocation tests reachable, so that the runtime cannot drop or
    // stack-allocate it. A list is kept in a field of its own type, because storing it as an object would box it.
    private static object? _sink;
    private static OahuList<int> _ints;
    private static OahuList<string> _strings;

    public static TheoryData<int[], string> IntCases => new()
    {
        { [], "00" },
        { [5], "01" + "0a" },
        { [0, -1, 1, 64, int.MaxValue], "05" + "00" + "01" + "02" + "8001" + "feffffff0f" },
    };

    [Theory]
    [MemberData(nameof(IntCases))]
    public void A_list_of_ints_is_its_count_then_each_int(int[] items, string hex)
    {
        var writer = new OahuWriter();
        writer.WriteList(items.ToOahuList(), WriteIntItem);

        Assert.Equal(hex, Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal<int>(items, reader.ReadList(ReadIntItem));
        reader.EnsureEnd();
    }

    public static TheoryData<string[], string> StringCases => new()
    {
        { [], "00" },
        { ["Milk"], "01" + "044d696c6b" },
        { ["a", "bc"], "02" + "0161" + "026263" },
        { ["", "€", ""], "03" + "00" + "03e282ac" + "00" },
    };

    [Theory]
    [MemberData(nameof(StringCases))]
    public void A_list_of_strings_is_its_count_then_each_string(string[] items, string hex)
    {
        var writer = new OahuWriter();
        writer.WriteList(items.ToOahuList(), WriteStringItem);

        Assert.Equal(hex, Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal<string>(items, reader.ReadList(ReadStringItem));
        reader.EnsureEnd();
    }

    public static TheoryData<bool[], string> BoolCases => new()
    {
        { [], "00" },
        { [true], "01" + "01" },
        { [false, true, false], "03" + "00" + "01" + "00" },
    };

    [Theory]
    [MemberData(nameof(BoolCases))]
    public void A_list_of_bools_is_its_count_then_each_bool(bool[] items, string hex)
    {
        var writer = new OahuWriter();
        writer.WriteList(items.ToOahuList(), WriteBoolItem);

        Assert.Equal(hex, Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal<bool>(items, reader.ReadList(ReadBoolItem));
        reader.EnsureEnd();
    }

    public static TheoryData<double[], string> DoubleCases => new()
    {
        { [], "00" },
        { [1.5], "01" + "000000000000f83f" },
        { [-0.0, 1.5, double.PositiveInfinity], "03" + "0000000000000080" + "000000000000f83f" + "000000000000f07f" },
    };

    [Theory]
    [MemberData(nameof(DoubleCases))]
    public void A_list_of_doubles_is_its_count_then_each_double(double[] items, string hex)
    {
        var writer = new OahuWriter();
        writer.WriteList(items.ToOahuList(), WriteDoubleItem);

        Assert.Equal(hex, Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        var read = reader.ReadList(ReadDoubleItem);
        Assert.Equal(items.Length, read.Count);
        for (var i = 0; i < items.Length; i++)
            Assert.Equal(BitConverter.DoubleToInt64Bits(items[i]), BitConverter.DoubleToInt64Bits(read[i]));
        reader.EnsureEnd();
    }

    [Fact]
    public void A_list_of_lists_is_its_count_then_each_inner_list()
    {
        OahuList<OahuList<int>> items = [[], [1], [2, 3]];

        var writer = new OahuWriter();
        writer.WriteList(items, static (w, list) => w.WriteList(list, WriteIntItem));

        Assert.Equal("03" + "00" + "0102" + "020406", Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        var read = reader.ReadList(static (ref OahuReader r) => r.ReadList(ReadIntItem));
        Assert.Equal(items, read);
        reader.EnsureEnd();
    }

    [Fact]
    public void A_list_of_nullable_strings_has_a_presence_byte_for_each_item()
    {
        OahuList<string?> items = [null, "x", "", null];

        var writer = new OahuWriter();
        writer.WriteList(items, WriteNullableStringItem);

        Assert.Equal("04" + "00" + "010178" + "0100" + "00", Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal<string?>(items, reader.ReadList(ReadNullableStringItem));
        reader.EnsureEnd();
    }

    [Fact]
    public void Nullable_struct_items_keep_their_values_when_the_next_item_uses_the_same_scratch_slot()
    {
        var reader = new OahuReader(Hex.Bytes("04" + "0102" + "00" + "0104" + "0106"));
        var items = reader.ReadNullableListInto<int>(static (ref OahuReader r, out int value) => value = r.ReadInt());

        Assert.Equal<int?>([1, null, 2, 3], items);
        reader.EnsureEnd();
    }

    [Fact]
    public void A_list_of_records_is_its_count_then_the_fields_of_each_record_in_order()
    {
        OahuList<Item> items = [new("Milk", 2), new("Eggs", 12)];

        var writer = new OahuWriter();
        writer.WriteList(items, Item.Write);

        Assert.Equal("02" + "044d696c6b" + "04" + "0445676773" + "18", Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal<Item>(items, reader.ReadList(Item.Read));
        reader.EnsureEnd();
    }

    [Theory]
    [InlineData(127, "7f")]
    [InlineData(128, "8001")]
    public void The_count_crosses_the_one_byte_prefix_boundary(int count, string prefix)
    {
        var items = new bool[count];
        for (var i = 0; i < count; i++)
            items[i] = i % 3 == 0;

        var writer = new OahuWriter();
        writer.WriteList(items.ToOahuList(), WriteBoolItem);

        var expected = prefix + string.Concat(items.Select(item => item ? "01" : "00"));
        Assert.Equal(expected, Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal<bool>(items, reader.ReadList(ReadBoolItem));
        reader.EnsureEnd();
    }

    [Theory]
    [InlineData("01", 1, 0)]
    [InlineData("0201", 2, 1)]
    [InlineData("0300", 3, 1)]
    [InlineData("8001" + "01", 128, 1)]
    public void A_count_larger_than_the_bytes_left_is_rejected(string hex, int count, int available)
    {
        var input = Hex.Bytes(hex);
        var reader = new OahuReader(input);

        OahuFormatException? exception = null;
        try
        {
            reader.ReadList(ReadBoolItem);
        }
        catch (OahuFormatException caught)
        {
            exception = caught;
        }

        Assert.NotNull(exception);
        Assert.Equal(0, exception.Offset);
        Assert.Equal(CountTooLargeMessage(0, count, available), exception.Message);
        Assert.Equal(input.Length, reader.Remaining);
    }

    [Fact]
    public void A_count_one_larger_than_the_bytes_left_after_the_start_is_rejected()
    {
        // A bool, then a list of three strings with only the bytes of two empty strings after its count.
        var reader = new OahuReader(Hex.Bytes("01" + "03" + "0000"));
        Assert.True(reader.ReadBool());

        OahuFormatException? exception = null;
        try
        {
            reader.ReadList(ReadStringItem);
        }
        catch (OahuFormatException caught)
        {
            exception = caught;
        }

        Assert.NotNull(exception);
        Assert.Equal(1, exception.Offset);
        Assert.Equal(CountTooLargeMessage(1, 3, 2), exception.Message);
        Assert.Equal(3, reader.Remaining);
    }

    [Fact]
    public void A_huge_count_is_rejected_without_allocating_the_list()
    {
        var input = Hex.Bytes("01" + "ffffffff07" + "0102");
        var reader = new OahuReader(input);
        Assert.True(reader.ReadBool());

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        OahuFormatException? exception = null;
        try
        {
            reader.ReadList(ReadBoolItem);
        }
        catch (OahuFormatException caught)
        {
            exception = caught;
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.NotNull(exception);
        Assert.Equal(1, exception.Offset);
        Assert.Equal(CountTooLargeMessage(1, int.MaxValue, 2), exception.Message);
        Assert.Equal(7, reader.Remaining);
        Assert.True(allocated < 1_000_000, $"The failed read allocated {allocated} bytes.");
    }

    [Fact]
    public void A_truncated_last_item_is_rejected_by_the_item_read()
    {
        // Two strings: "a", then a string of two bytes with only one byte left.
        var exception = Assert.Throws<OahuFormatException>(() =>
        {
            var reader = new OahuReader(Hex.Bytes("02" + "0161" + "0262"));
            reader.ReadList(ReadStringItem);
        });

        Assert.Equal(3, exception.Offset);
        Assert.Equal(
            "The string at byte offset 3 is 2 byte(s) long, but only 1 byte(s) remain after its length.",
            exception.Message);
    }

    [Fact]
    public void A_malformed_item_is_rejected_by_the_item_read()
    {
        var exception = Assert.Throws<OahuFormatException>(() =>
        {
            var reader = new OahuReader(Hex.Bytes("02" + "00" + "02"));
            reader.ReadList(ReadNullableStringItem);
        });

        Assert.Equal(2, exception.Offset);
        Assert.Equal(
            "The presence byte at byte offset 2 is 0x02, which is neither 0x00 nor 0x01.", exception.Message);
    }

    [Theory]
    [InlineData("", "The input ends inside a variable-length integer that starts at byte offset 0.")]
    [InlineData("80", "The input ends inside a variable-length integer that starts at byte offset 0.")]
    [InlineData("8080808008", "The count 2147483648 at byte offset 0 is larger than the largest count, 2147483647.")]
    public void A_malformed_count_is_rejected_as_a_count(string hex, string message)
    {
        var input = Hex.Bytes(hex);
        var reader = new OahuReader(input);

        OahuFormatException? exception = null;
        try
        {
            reader.ReadList(ReadIntItem);
        }
        catch (OahuFormatException caught)
        {
            exception = caught;
        }

        Assert.NotNull(exception);
        Assert.Equal(0, exception.Offset);
        Assert.Equal(message, exception.Message);
        Assert.Equal(input.Length, reader.Remaining);
    }

    [Theory]
    [InlineData("01" + "80", "The input ends inside a variable-length integer that starts at byte offset 1.", 1)]
    [InlineData(
        "01" + "8080808008" + "00",
        "The count 2147483648 at byte offset 1 is larger than the largest count, 2147483647.",
        6)]
    public void A_malformed_count_after_the_start_names_its_offset_and_does_not_move_the_reader(
        string hex, string message, int remaining)
    {
        var reader = new OahuReader(Hex.Bytes(hex));
        Assert.True(reader.ReadBool());

        OahuFormatException? exception = null;
        try
        {
            reader.ReadList(ReadIntItem);
        }
        catch (OahuFormatException caught)
        {
            exception = caught;
        }

        Assert.NotNull(exception);
        Assert.Equal(1, exception.Offset);
        Assert.Equal(message, exception.Message);
        Assert.Equal(remaining, reader.Remaining);
    }

    [Fact]
    public void The_end_check_passes_after_a_list_that_ends_the_input()
    {
        var reader = new OahuReader(Hex.Bytes("02" + "0102"));
        Assert.Equal<int>([-1, 1], reader.ReadList(ReadIntItem));

        reader.EnsureEnd();
    }

    [Fact]
    public void The_end_check_rejects_bytes_left_over_after_a_list()
    {
        var exception = Assert.Throws<OahuFormatException>(() =>
        {
            var reader = new OahuReader(Hex.Bytes("01" + "02" + "ff"));
            reader.ReadList(ReadIntItem);
            reader.EnsureEnd();
        });

        Assert.Equal(2, exception.Offset);
        Assert.Equal("1 unread byte(s) remain at the end of the input, from byte offset 2.", exception.Message);
    }

    [Fact]
    public void Writing_with_a_null_callback_is_an_argument_error_and_writes_nothing()
    {
        var writer = new OahuWriter();
        writer.WriteInt(5);

        Assert.Throws<ArgumentNullException>(() => writer.WriteList([1, 2], null!));
        Assert.Equal("0a", Hex.Of(writer.WrittenSpan));
    }

    [Fact]
    public void Reading_with_a_null_callback_is_an_argument_error_and_does_not_move_the_reader()
    {
        var reader = new OahuReader(Hex.Bytes("01" + "02"));

        ArgumentNullException? exception = null;
        try
        {
            reader.ReadList<int>(null!);
        }
        catch (ArgumentNullException caught)
        {
            exception = caught;
        }

        Assert.NotNull(exception);
        Assert.Equal(2, reader.Remaining);
    }

    [Fact]
    public void An_exception_from_the_item_writer_propagates_and_a_reset_writer_writes_again()
    {
        var writer = new OahuWriter();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteList([1, 2, 3], static (w, item) =>
            {
                if (item == 2)
                    throw new InvalidOperationException("Item 2 cannot be written.");
                w.WriteInt(item);
            }));

        Assert.Equal("Item 2 cannot be written.", exception.Message);

        writer.Reset();
        writer.WriteList([1, 2, 3], WriteIntItem);
        Assert.Equal("03" + "02" + "04" + "06", Hex.Of(writer.WrittenSpan));
    }

    [Fact]
    public void Reading_a_list_item_through_a_copy_of_the_reader_is_refused_at_the_item()
    {
        static int ReadCopy(OahuReader copy) => copy.ReadInt();

        var failure = Assert.Throws<InvalidOperationException>(() =>
        {
            var reader = new OahuReader(Hex.Bytes("01" + "0e" + "01"));
            reader.ReadList(static (ref OahuReader r) => ReadCopy(r));
        });

        Assert.Contains("byte offset 1", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_exception_from_the_item_reader_propagates()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
        {
            var reader = new OahuReader(Hex.Bytes("02" + "02" + "04"));
            reader.ReadList(static (ref OahuReader r) =>
            {
                var item = r.ReadInt();
                return item == 2 ? throw new InvalidOperationException("Item 2 cannot be read.") : item;
            });
        });

        Assert.Equal("Item 2 cannot be read.", exception.Message);
    }

    [Fact]
    public void An_empty_list_is_the_empty_list_and_allocates_nothing()
    {
        var input = Hex.Bytes("00");

        var reader = new OahuReader(input);
        var read = reader.ReadList(ReadStringItem);
        reader.EnsureEnd();

        Assert.True(read.IsEmpty);
        Assert.Equal(OahuList<string>.Empty, read);
        Assert.Equal(0, Allocations.Smallest(() =>
        {
            var r = new OahuReader(input);
            _strings = r.ReadList(ReadStringItem);
        }));
    }

    [Fact]
    public void Reading_a_list_with_a_cached_delegate_allocates_only_the_array_of_its_items()
    {
        var input = Hex.Bytes("03" + "02" + "04" + "06");

        // The same work, less the list: a new array of three ints, kept reachable the same way.
        var arrayOnly = Allocations.Smallest(() => _sink = new int[3]);
        var read = Allocations.Smallest(() =>
        {
            var reader = new OahuReader(input);
            _ints = reader.ReadList(ReadIntItem);
        });

        Assert.True(arrayOnly > 0);
        Assert.Equal(arrayOnly, read);
    }

    [Fact]
    public void Writing_a_list_with_a_cached_delegate_allocates_nothing()
    {
        OahuList<int> items = [1, -1, 300, int.MinValue];
        var writer = new OahuWriter();

        Assert.Equal(0, Allocations.Smallest(() =>
        {
            writer.Reset();
            writer.WriteList(items, WriteIntItem);
        }));
    }

    [Fact]
    public void Lists_of_many_lengths_round_trip()
    {
        var random = new Random(20_261_125);
        var intLists = new List<OahuList<int>>();
        var stringLists = new List<OahuList<string>>();
        for (var i = 0; i < 300; i++)
        {
            var ints = new int[random.Next(0, i % 10 == 0 ? 400 : 20)];
            for (var j = 0; j < ints.Length; j++)
                ints[j] = random.Next(int.MinValue, int.MaxValue);
            intLists.Add(ints.ToOahuList());

            var strings = new string[random.Next(0, 20)];
            for (var j = 0; j < strings.Length; j++)
                strings[j] = new string((char)random.Next('a', 'z' + 1), random.Next(0, 200));
            stringLists.Add(strings.ToOahuList());
        }

        var writer = new OahuWriter(1);
        for (var i = 0; i < intLists.Count; i++)
        {
            writer.WriteList(intLists[i], WriteIntItem);
            writer.WriteList(stringLists[i], WriteStringItem);
        }

        writer.WriteList(intLists.ToOahuList(), static (w, list) => w.WriteList(list, WriteIntItem));

        var reader = new OahuReader(writer.WrittenSpan);
        for (var i = 0; i < intLists.Count; i++)
        {
            Assert.Equal<int>(intLists[i], reader.ReadList(ReadIntItem));
            Assert.Equal<string>(stringLists[i], reader.ReadList(ReadStringItem));
        }

        var nested = reader.ReadList(static (ref OahuReader r) => r.ReadList(ReadIntItem));
        Assert.Equal(intLists.ToOahuList(), nested);
        reader.EnsureEnd();
    }

    [Fact]
    public void Lists_mixed_with_other_values_are_read_in_the_order_written()
    {
        var writer = new OahuWriter(1);
        writer.WriteString("Milk");
        writer.WriteList([1, 2], WriteIntItem);
        writer.WriteBool(true);
        writer.WriteList(OahuList<string>.Empty, WriteStringItem);
        writer.WritePresence(true);
        writer.WriteList(["a", "bc"], WriteStringItem);
        writer.WritePresence(false);
        writer.WriteDouble(1.5);
        writer.WriteList([new Item("Eggs", 12)], Item.Write);
        writer.WriteCount(3);

        Assert.Equal(
            "044d696c6b" + "02" + "0204" + "01" + "00" + "01" + "02" + "0161" + "026263" + "00" +
            "000000000000f83f" + "01" + "0445676773" + "18" + "03",
            Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal("Milk", reader.ReadString());
        Assert.Equal<int>([1, 2], reader.ReadList(ReadIntItem));
        Assert.True(reader.ReadBool());
        Assert.Empty(reader.ReadList(ReadStringItem));
        Assert.True(reader.ReadPresence());
        Assert.Equal<string>(["a", "bc"], reader.ReadList(ReadStringItem));
        Assert.False(reader.ReadPresence());
        Assert.Equal(1.5, reader.ReadDouble());
        Assert.Equal<Item>([new Item("Eggs", 12)], reader.ReadList(Item.Read));
        Assert.Equal(3, reader.ReadCount());
        reader.EnsureEnd();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Items_that_write_nothing_are_rejected_by_the_writer_at_the_first_item(int count)
    {
        var writer = new OahuWriter();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteList(OahuList.Create(new int[count]), static (_, _) => { }));

        Assert.Equal(NoItemBytesMessage(0), exception.Message);
        AssertFaulted(writer);
    }

    [Fact]
    public void Items_that_write_fewer_bytes_than_there_are_items_are_rejected_at_the_first_empty_item()
    {
        var writer = new OahuWriter();

        // Three items: one writes two bytes, the others nothing.
        var exception = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteList([0, 2, 0], WriteThatManyBools));

        Assert.Equal(NoItemBytesMessage(0), exception.Message);
        AssertFaulted(writer);
    }

    [Theory]
    [InlineData(new[] { 2, 0 }, 1)]
    [InlineData(new[] { 0, 2 }, 0)]
    [InlineData(new[] { 3, 0, 0 }, 1)]
    [InlineData(new[] { 1, 1, 0, 5 }, 2)]
    public void An_item_that_writes_nothing_is_rejected_when_the_other_items_make_up_the_bytes(int[] items, int position)
    {
        var writer = new OahuWriter();

        // The items write at least as many bytes as there are items in all, but one of them writes nothing.
        var exception = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteList(OahuList.Create(items), WriteThatManyBools));

        Assert.Equal(NoItemBytesMessage(position), exception.Message);
        AssertFaulted(writer);
    }

    [Fact]
    public void An_item_that_writes_nothing_is_refused_by_WriteMessage_and_faults_the_writer()
    {
        var writer = new OahuWriter();
        OahuList<int> items = [2, 0];

        var exception = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteMessage(items, static (w, list) => w.WriteList(list, WriteThatManyBools)));

        Assert.Equal(NoItemBytesMessage(1), exception.Message);
        AssertFaulted(writer);
    }

    [Fact]
    public void Items_that_each_write_one_byte_are_written()
    {
        var writer = new OahuWriter();
        writer.WriteList([1, 1, 1], WriteThatManyBools);

        Assert.Equal("03" + "010101", Hex.Of(writer.GetCompletedSpan()));
    }

    [Fact]
    public void An_inner_list_whose_item_writes_nothing_is_refused_by_the_inner_list()
    {
        var writer = new OahuWriter();
        OahuList<OahuList<int>> lists = [[2, 0], [1]];

        // The first outer item writes the inner list's count and data before the inner list refuses its second item.
        // The inner item is at position 1, while its list is at position 0 in the outer list.
        var exception = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteList(lists, static (w, list) => w.WriteList(list, WriteThatManyBools)));

        Assert.Equal(NoItemBytesMessage(1), exception.Message);
        AssertFaulted(writer);
    }

    [Fact]
    public void An_item_that_writes_nothing_in_a_list_within_a_batch_row_is_refused()
    {
        var writer = new OahuWriter();
        ListOp<TaggedRow>[] batch = [new ListOp<TaggedRow>.Insert(0, new TaggedRow("a", [1, 0]))];

        var exception = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteBatch(batch, TaggedRow.Write));

        Assert.Equal(NoItemBytesMessage(1), exception.Message);
        AssertFaulted(writer);
    }

    [Fact]
    public void An_empty_list_with_an_item_writer_that_writes_nothing_is_written()
    {
        var writer = new OahuWriter();
        writer.WriteList(OahuList<int>.Empty, static (_, _) => { });

        Assert.Equal("00", Hex.Of(writer.WrittenSpan));
    }

    [Fact]
    public void A_list_built_from_a_List_of_T_writes_what_the_list_held_when_it_was_built()
    {
        List<int> source = [1, -1, 300];
        var items = source.ToOahuList();
        source.Add(4);
        source[0] = 5;

        var writer = new OahuWriter();
        writer.WriteList(items, WriteIntItem);

        Assert.Equal("03" + "02" + "01" + "d804", Hex.Of(writer.WrittenSpan));
    }

    [Fact]
    public void An_item_writer_that_resets_the_writer_and_writes_nothing_is_rejected()
    {
        var writer = new OahuWriter();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteList([1], static (w, _) => w.Reset()));

        Assert.Equal(ResetMessage, exception.Message);
    }

    [Fact]
    public void An_item_writer_that_resets_the_writer_then_writes_fewer_bytes_than_there_are_items_is_rejected()
    {
        var writer = new OahuWriter();

        // The first item resets the writer; the other two write one byte each after it.
        var exception = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteList([1, 2, 3], static (w, item) =>
            {
                if (item == 1)
                    w.Reset();
                else
                    w.WriteInt(item);
            }));

        Assert.Equal(ResetMessage, exception.Message);
    }

    [Fact]
    public void An_item_writer_that_resets_the_writer_then_writes_many_bytes_is_rejected()
    {
        var writer = new OahuWriter();
        writer.WriteString("Milk");

        // The items start at byte offset 6. After the reset, the first item writes 20 bytes and the second 1, so the
        // byte check alone would pass, though the string and the count are gone.
        var exception = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteList([20, 1], static (w, item) =>
            {
                if (item == 20)
                    w.Reset();
                WriteThatManyBools(w, item);
            }));

        Assert.Equal(ResetMessage, exception.Message);
    }

    [Fact]
    public void An_item_writer_of_an_inner_list_that_resets_the_writer_is_rejected()
    {
        var writer = new OahuWriter();
        OahuList<OahuList<int>> lists = [[1, 2], [3, 4, 5, 6, 7, 8, 9, 10]];

        var exception = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteList(lists, static (w, list) => w.WriteList(list, static (inner, item) =>
            {
                if (item == 3)
                    inner.Reset();
                inner.WriteInt(item);
            })));

        Assert.Equal(ResetMessage, exception.Message);
    }

    [Fact]
    public void A_reset_between_two_lists_is_allowed()
    {
        var writer = new OahuWriter();
        writer.WriteList([1, 2], WriteIntItem);
        writer.Reset();
        writer.WriteList([3], WriteIntItem);

        Assert.Equal("01" + "06", Hex.Of(writer.WrittenSpan));
    }

    private const string ResetMessage = "An item writer reset the writer while its list was being written.";

    private static string NoItemBytesMessage(int position) =>
        $"The item at position {position} of the list wrote no bytes. Every item must write at least one byte.";

    private static void AssertFaulted(OahuWriter writer)
    {
        Assert.Throws<InvalidOperationException>(() => { _ = writer.GetCompletedSpan(); });
        writer.Reset();
        Assert.True(writer.GetCompletedSpan().IsEmpty);
    }

    // A keyed row with a list whose items are written by WriteThatManyBools, so that an item can write nothing.
    private sealed record TaggedRow(string Key, OahuList<int> Counts) : IOahuKeyed
    {
        public static void Write(OahuWriter writer, TaggedRow row)
        {
            writer.EnterNested();
            writer.WriteString(row.Key);
            writer.WriteList(row.Counts, WriteThatManyBools);
            writer.ExitNested();
        }
    }

    private static void WriteThatManyBools(OahuWriter writer, int value)
    {
        for (var i = 0; i < value; i++)
            writer.WriteBool(true);
    }

    private static string CountTooLargeMessage(int start, int count, int available) =>
        $"The list at byte offset {start} has {count} item(s), but only {available} byte(s) remain after its count, " +
        "and every item takes at least one byte.";

    private static void WriteIntItem(OahuWriter writer, int value) => writer.WriteInt(value);

    private static int ReadIntItem(ref OahuReader reader) => reader.ReadInt();

    private static void WriteStringItem(OahuWriter writer, string value) => writer.WriteString(value);

    private static string ReadStringItem(ref OahuReader reader) => reader.ReadString();

    private static void WriteBoolItem(OahuWriter writer, bool value) => writer.WriteBool(value);

    private static bool ReadBoolItem(ref OahuReader reader) => reader.ReadBool();

    private static void WriteDoubleItem(OahuWriter writer, double value) => writer.WriteDouble(value);

    private static double ReadDoubleItem(ref OahuReader reader) => reader.ReadDouble();

    private static void WriteNullableStringItem(OahuWriter writer, string? value)
    {
        writer.WritePresence(value is not null);
        if (value is not null)
            writer.WriteString(value);
    }

    private static string? ReadNullableStringItem(ref OahuReader reader) =>
        reader.ReadPresence() ? reader.ReadString() : null;

    // A record of two fields, with the codec a generator would write for it: its fields in order.
    private sealed record Item(string Name, int Quantity)
    {
        public static void Write(OahuWriter writer, Item item)
        {
            writer.WriteString(item.Name);
            writer.WriteInt(item.Quantity);
        }

        public static Item Read(ref OahuReader reader)
        {
            var name = reader.ReadString();
            var quantity = reader.ReadInt();
            return new Item(name, quantity);
        }
    }
}

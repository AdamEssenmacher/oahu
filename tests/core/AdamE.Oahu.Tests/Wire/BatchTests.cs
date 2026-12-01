using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Wire;

public sealed class BatchTests
{
    // Keeps each batch read in the allocation tests reachable, so that the runtime cannot drop or stack-allocate it.
    private static object? _sink;

    private static readonly TaskRow Milk = new("a", "Milk", false);
    private static readonly TaskRow Eggs = new("b", "Eggs", true);

    // TaskRow("a", "Milk", false) and TaskRow("b", "Eggs", true).
    private const string MilkHex = "0161" + "044d696c6b" + "00";
    private const string EggsHex = "0162" + "0445676773" + "01";

    public static TheoryData<ListOp<TaskRow>, string> OperationCases => new()
    {
        { new ListOp<TaskRow>.Insert(0, Milk), "01" + "00" + "00" + MilkHex },
        { new ListOp<TaskRow>.Remove(2), "01" + "01" + "02" },
        { new ListOp<TaskRow>.Move(0, 2), "01" + "02" + "00" + "02" },
        { new ListOp<TaskRow>.Replace(1, Eggs), "01" + "03" + "01" + EggsHex },
        { new ListOp<TaskRow>.Clear(), "01" + "04" },
    };

    [Theory]
    [MemberData(nameof(OperationCases))]
    public void A_batch_of_one_operation_is_a_count_of_one_then_the_tag_and_the_payload(
        ListOp<TaskRow> operation, string hex)
    {
        var writer = new OahuWriter();
        writer.WriteBatch([operation], TaskRow.Write);

        Assert.Equal(hex, Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal<ListOp<TaskRow>>([operation], reader.ReadBatch(TaskRow.Read));
        reader.EnsureEnd();
    }

    [Fact]
    public void A_batch_of_every_operation_writes_them_in_order_with_nothing_between()
    {
        ListOp<TaskRow>[] batch =
        [
            new ListOp<TaskRow>.Clear(),
            new ListOp<TaskRow>.Insert(0, Milk),
            new ListOp<TaskRow>.Insert(1, Eggs),
            new ListOp<TaskRow>.Move(1, 0),
            new ListOp<TaskRow>.Replace(1, Milk with { Done = true }),
            new ListOp<TaskRow>.Remove(0),
        ];

        var writer = new OahuWriter();
        writer.WriteBatch(batch, TaskRow.Write);

        Assert.Equal(
            "06" + "04" + "0000" + MilkHex + "0001" + EggsHex + "020100" + "0301" + "0161044d696c6b01" + "0100",
            Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal(batch, reader.ReadBatch(TaskRow.Read));
        reader.EnsureEnd();
    }

    [Fact]
    public void The_replay_of_two_rows_is_a_clear_then_an_insert_of_each_row()
    {
        ListOp<TaskRow>[] replay = [new ListOp<TaskRow>.Clear(), new ListOp<TaskRow>.Insert(0, Milk), new ListOp<TaskRow>.Insert(1, Eggs)];

        var writer = new OahuWriter();
        writer.WriteBatch(replay, TaskRow.Write);

        Assert.Equal("03" + "04" + "0000" + MilkHex + "0001" + EggsHex, Hex.Of(writer.WrittenSpan));
    }

    [Fact]
    public void The_replay_of_an_empty_list_is_one_clear_and_two_bytes()
    {
        var writer = new OahuWriter();
        writer.WriteBatch([new ListOp<TaskRow>.Clear()], TaskRow.Write);

        Assert.Equal("0104", Hex.Of(writer.WrittenSpan));
    }

    [Fact]
    public void Rows_that_are_a_union_are_written_by_their_codec_with_the_case_index()
    {
        ListOp<BoardRow>[] batch =
        [
            new ListOp<BoardRow>.Insert(0, new BoardRow.Header("h", "Today")),
            new ListOp<BoardRow>.Replace(0, new BoardRow.Card("l", "")),
        ];

        var writer = new OahuWriter();
        writer.WriteBatch(batch, BoardRow.Write);

        Assert.Equal("02" + "00" + "00" + "00016805546f646179" + "03" + "00" + "01016c00", Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal(batch, reader.ReadBatch(BoardRow.Read));
        reader.EnsureEnd();
    }

    [Theory]
    [InlineData(0, "00")]
    [InlineData(127, "7f")]
    [InlineData(128, "8001")]
    [InlineData(int.MaxValue, "ffffffff07")]
    public void An_index_is_written_as_a_count(int index, string indexHex)
    {
        ListOp<TaskRow>[] batch =
        [
            new ListOp<TaskRow>.Insert(index, Milk),
            new ListOp<TaskRow>.Remove(index),
            new ListOp<TaskRow>.Move(index, index),
            new ListOp<TaskRow>.Replace(index, Eggs),
        ];

        var writer = new OahuWriter();
        writer.WriteBatch(batch, TaskRow.Write);

        Assert.Equal(
            "04" + "00" + indexHex + MilkHex + "01" + indexHex + "02" + indexHex + indexHex + "03" + indexHex + EggsHex,
            Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal(batch, reader.ReadBatch(TaskRow.Read));
        reader.EnsureEnd();
    }

    [Theory]
    [InlineData(127, "7f")]
    [InlineData(128, "8001")]
    public void The_count_crosses_the_one_byte_prefix_boundary(int count, string prefix)
    {
        var batch = new ListOp<TaskRow>[count];
        for (var i = 0; i < count; i++)
            batch[i] = i % 2 == 0 ? new ListOp<TaskRow>.Clear() : new ListOp<TaskRow>.Remove(i);

        var writer = new OahuWriter();
        writer.WriteBatch(batch, TaskRow.Write);

        var expected = prefix + string.Concat(batch.Select((op, i) => op is ListOp<TaskRow>.Clear ? "04" : "01" + Hex.Of([(byte)i])));
        Assert.Equal(expected, Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal(batch, reader.ReadBatch(TaskRow.Read));
        reader.EnsureEnd();
    }

    [Theory]
    [InlineData("01" + "8000" + "00" + MilkHex, "Insert")]
    [InlineData("01" + "8400", "Clear")]
    [InlineData("01" + "82808080808080808000" + "0001", "Move")]
    [InlineData("8100" + "04", "Clear")]
    public void A_longer_form_of_a_tag_or_a_count_is_accepted(string hex, string operation)
    {
        var reader = new OahuReader(Hex.Bytes(hex));
        var batch = reader.ReadBatch(TaskRow.Read);
        reader.EnsureEnd();

        Assert.Equal(operation, Assert.Single(batch).GetType().Name);
    }

    [Fact]
    public void A_reader_does_not_check_indexes_or_keys_against_any_list()
    {
        // Out of range for any list it could apply to, and the same key inserted twice.
        var reader = new OahuReader(Hex.Bytes("04" + "0105" + "0009" + MilkHex + "0009" + MilkHex + "020303"));

        Assert.Equal<ListOp<TaskRow>>(
            [
                new ListOp<TaskRow>.Remove(5),
                new ListOp<TaskRow>.Insert(9, Milk),
                new ListOp<TaskRow>.Insert(9, Milk),
                new ListOp<TaskRow>.Move(3, 3),
            ],
            reader.ReadBatch(TaskRow.Read));
        reader.EnsureEnd();
    }

    [Theory]
    [InlineData("", "The input ends inside a variable-length integer that starts at byte offset 0.")]
    [InlineData("80", "The input ends inside a variable-length integer that starts at byte offset 0.")]
    [InlineData("8080808008", "The count 2147483648 at byte offset 0 is larger than the largest count, 2147483647.")]
    [InlineData("00", "The batch at byte offset 0 has no operations, and every batch has at least one.")]
    [InlineData("8000" + "04", "The batch at byte offset 0 has no operations, and every batch has at least one.")]
    [InlineData("01", "The batch at byte offset 0 has 1 operation(s), but only 0 byte(s) remain after its count, and every operation takes at least one byte.")]
    [InlineData("03" + "0404", "The batch at byte offset 0 has 3 operation(s), but only 2 byte(s) remain after its count, and every operation takes at least one byte.")]
    public void A_malformed_count_is_rejected_at_the_start_of_the_batch_and_does_not_move_the_reader(string hex, string message)
    {
        var input = Hex.Bytes(hex);
        var reader = new OahuReader(input);

        var exception = ReadBatchFailure(ref reader);

        Assert.Equal(0, exception.Offset);
        Assert.Equal(message, exception.Message);
        Assert.Equal(input.Length, reader.Remaining);
    }

    [Theory]
    [InlineData("01" + "00", "The batch at byte offset 1 has no operations, and every batch has at least one.", 1)]
    [InlineData("01" + "0204", "The batch at byte offset 1 has 2 operation(s), but only 1 byte(s) remain after its count, and every operation takes at least one byte.", 2)]
    [InlineData("01" + "8080808008" + "00", "The count 2147483648 at byte offset 1 is larger than the largest count, 2147483647.", 6)]
    public void A_malformed_count_after_the_start_names_its_offset_and_does_not_move_the_reader(
        string hex, string message, int remaining)
    {
        var reader = new OahuReader(Hex.Bytes(hex));
        Assert.True(reader.ReadBool());

        var exception = ReadBatchFailure(ref reader);

        Assert.Equal(1, exception.Offset);
        Assert.Equal(message, exception.Message);
        Assert.Equal(remaining, reader.Remaining);
    }

    [Fact]
    public void A_huge_count_is_rejected_without_allocating_the_batch()
    {
        var input = Hex.Bytes("01" + "ffffffff07" + "0404");
        var reader = new OahuReader(input);
        Assert.True(reader.ReadBool());

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var exception = ReadBatchFailure(ref reader);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.Equal(1, exception.Offset);
        Assert.Equal(
            "The batch at byte offset 1 has 2147483647 operation(s), but only 2 byte(s) remain after its count, and " +
            "every operation takes at least one byte.",
            exception.Message);
        Assert.Equal(7, reader.Remaining);
        Assert.True(allocated < 1_000_000, $"The failed read allocated {allocated} bytes.");
    }

    [Theory]
    [InlineData("01" + "05", 1, "5")]
    [InlineData("03" + "04" + "05" + "04", 2, "5")]
    [InlineData("03" + "04" + "04" + "05", 3, "5")]
    [InlineData("02" + "00" + "00" + MilkHex + "8001", 11, "128")]
    [InlineData("01" + "8500", 1, "5")]
    [InlineData("01" + "ffffffffffffffffff01", 1, "18446744073709551615")]
    public void An_unknown_tag_is_rejected_at_the_tag_and_leaves_the_reader_there(string hex, int offset, string tag)
    {
        var input = Hex.Bytes(hex);
        var reader = new OahuReader(input);

        var exception = ReadBatchFailure(ref reader);

        Assert.Equal(offset, exception.Offset);
        Assert.Equal(
            $"The operation tag {tag} at byte offset {offset} is not one of the tags of the five operations, 0 to 4.",
            exception.Message);
        Assert.Equal(input.Length - offset, reader.Remaining);
    }

    [Theory]
    [InlineData("02" + "04" + "80", "The input ends inside a variable-length integer that starts at byte offset 2.", 2)]
    [InlineData("01" + "8080808080808080808000", "The variable-length integer at byte offset 1 is longer than 10 bytes.", 1)]
    [InlineData("01" + "ffffffffffffffffff02", "The variable-length integer at byte offset 1 does not fit in 64 bits.", 1)]
    public void A_malformed_tag_is_rejected_as_a_variable_length_integer(string hex, string message, int offset)
    {
        var reader = new OahuReader(Hex.Bytes(hex));

        var exception = ReadBatchFailure(ref reader);

        Assert.Equal(offset, exception.Offset);
        Assert.Equal(message, exception.Message);
    }

    [Theory]
    [InlineData("01" + "00", "The input ends inside a variable-length integer that starts at byte offset 2.", 2)]
    [InlineData("02" + "0400", "The input ends inside a variable-length integer that starts at byte offset 3.", 3)]
    [InlineData("01" + "00" + "8080808008" + MilkHex, "The count 2147483648 at byte offset 2 is larger than the largest count, 2147483647.", 2)]
    [InlineData("01" + "01", "The input ends inside a variable-length integer that starts at byte offset 2.", 2)]
    [InlineData("02" + "01" + "80", "The input ends inside a variable-length integer that starts at byte offset 2.", 2)]
    [InlineData("01" + "02", "The input ends inside a variable-length integer that starts at byte offset 2.", 2)]
    [InlineData("01" + "02" + "00", "The input ends inside a variable-length integer that starts at byte offset 3.", 3)]
    [InlineData("01" + "02" + "00" + "8080808008", "The count 2147483648 at byte offset 3 is larger than the largest count, 2147483647.", 3)]
    [InlineData("01" + "03", "The input ends inside a variable-length integer that starts at byte offset 2.", 2)]
    [InlineData("02" + "0403", "The input ends inside a variable-length integer that starts at byte offset 3.", 3)]
    public void A_truncated_or_malformed_payload_is_rejected_by_the_read_of_its_part(
        string hex, string message, int offset)
    {
        var reader = new OahuReader(Hex.Bytes(hex));

        var exception = ReadBatchFailure(ref reader);

        Assert.Equal(offset, exception.Offset);
        Assert.Equal(message, exception.Message);
    }

    [Theory]
    [InlineData("01" + "00" + "00" + "0161044d696c6b02", "The bool at byte offset 10 is 0x02, which is neither 0x00 nor 0x01.", 10)]
    [InlineData("01" + "03" + "00" + "0161" + "01ff" + "00", "The string at byte offset 5 is not well-formed UTF-8: the sequence at byte offset 6 is ill-formed.", 5)]
    public void A_malformed_row_inside_an_insert_or_a_replace_is_rejected_by_the_row_read(
        string hex, string message, int offset)
    {
        var reader = new OahuReader(Hex.Bytes(hex));

        var exception = ReadBatchFailure(ref reader);

        Assert.Equal(offset, exception.Offset);
        Assert.Equal(message, exception.Message);
    }

    [Fact]
    public void A_malformed_union_row_is_rejected_by_its_case_index()
    {
        var exception = Assert.Throws<OahuFormatException>(() =>
        {
            var reader = new OahuReader(Hex.Bytes("01" + "03" + "00" + "02"));
            reader.ReadBatch(BoardRow.Read);
        });

        Assert.Equal(3, exception.Offset);
        Assert.Equal(
            "The index 2 at byte offset 3 is not below 2, the number of values or cases of its type.", exception.Message);
    }

    [Theory]
    [InlineData("00")]
    [InlineData("03")]
    public void A_row_reader_that_leaves_the_cursor_at_the_row_is_refused(string tag)
    {
        var failure = Assert.Throws<InvalidOperationException>(() =>
        {
            var reader = new OahuReader(Hex.Bytes("02" + "04" + tag + "00" + MilkHex));
            reader.ReadBatch(static (ref OahuReader r) => Milk);
        });

        Assert.Contains("byte offset 4", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_end_check_rejects_bytes_left_over_after_a_batch()
    {
        var exception = Assert.Throws<OahuFormatException>(() =>
        {
            var reader = new OahuReader(Hex.Bytes("01" + "04" + "04"));
            reader.ReadBatch(TaskRow.Read);
            reader.EnsureEnd();
        });

        Assert.Equal(2, exception.Offset);
        Assert.Equal("1 unread byte(s) remain at the end of the input, from byte offset 2.", exception.Message);
    }

    [Fact]
    public void Writing_a_null_batch_or_a_null_callback_is_an_argument_error_and_writes_nothing()
    {
        var writer = new OahuWriter();
        writer.WriteInt(5);

        Assert.Throws<ArgumentNullException>(() => writer.WriteBatch<TaskRow>(null!, TaskRow.Write));
        Assert.Throws<ArgumentNullException>(() => writer.WriteBatch([new ListOp<TaskRow>.Clear()], null!));
        Assert.Equal("0a", Hex.Of(writer.WrittenSpan));
    }

    [Fact]
    public void Writing_an_empty_batch_is_refused_and_writes_nothing()
    {
        var writer = new OahuWriter();
        writer.WriteInt(5);

        var exception = Assert.Throws<ArgumentException>(() => writer.WriteBatch<TaskRow>([], TaskRow.Write));

        Assert.Equal("batch", exception.ParamName);
        Assert.StartsWith("A batch has at least one operation. An empty list is replayed as one Clear.", exception.Message, StringComparison.Ordinal);
        Assert.Equal("0a", Hex.Of(writer.WrittenSpan));
    }

    [Fact]
    public void A_null_operation_anywhere_in_the_batch_is_an_argument_error_and_a_reset_writer_writes_again()
    {
        var writer = new OahuWriter();
        writer.WriteInt(5);

        var exception = Assert.Throws<ArgumentException>(() =>
            writer.WriteBatch([new ListOp<TaskRow>.Clear(), new ListOp<TaskRow>.Remove(0), null!], TaskRow.Write));

        Assert.Equal("batch", exception.ParamName);
        Assert.StartsWith("The operation at position 2 of the batch is null.", exception.Message, StringComparison.Ordinal);
        AssertWritesAgainAfterReset(writer);
    }

    public static TheoryData<ListOp<TaskRow>> NullRowCases => new()
    {
        new ListOp<TaskRow>.Insert(0, null!),
        new ListOp<TaskRow>.Replace(0, null!),
    };

    [Theory]
    [MemberData(nameof(NullRowCases))]
    public void A_null_row_is_an_argument_error_and_a_reset_writer_writes_again(ListOp<TaskRow> operation)
    {
        var writer = new OahuWriter();

        var exception = Assert.Throws<ArgumentException>(() =>
            writer.WriteBatch([new ListOp<TaskRow>.Clear(), operation], TaskRow.Write));

        Assert.Equal("batch", exception.ParamName);
        Assert.StartsWith("The operation at position 1 of the batch has a null row.", exception.Message, StringComparison.Ordinal);
        AssertWritesAgainAfterReset(writer);
    }

    public static TheoryData<ListOp<TaskRow>> NegativeIndexCases => new()
    {
        new ListOp<TaskRow>.Insert(-1, Milk),
        new ListOp<TaskRow>.Remove(-1),
        new ListOp<TaskRow>.Move(-1, 0),
        new ListOp<TaskRow>.Move(0, int.MinValue),
        new ListOp<TaskRow>.Replace(-1, Milk),
    };

    [Theory]
    [MemberData(nameof(NegativeIndexCases))]
    public void A_negative_index_is_refused_and_a_reset_writer_writes_again(ListOp<TaskRow> operation)
    {
        var writer = new OahuWriter();

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            writer.WriteBatch([new ListOp<TaskRow>.Insert(0, Milk), operation], TaskRow.Write));

        Assert.Equal("batch", exception.ParamName);
        Assert.StartsWith("The operation at position 1 of the batch has a negative index.", exception.Message, StringComparison.Ordinal);
        AssertWritesAgainAfterReset(writer);
    }

    [Fact]
    public void The_batch_count_cannot_expose_a_partial_manual_encode()
    {
        var writer = new OahuWriter();
        writer.WriteBool(true);
        var batch = new RecordingBatch([new ListOp<TaskRow>.Clear()], () =>
        {
            Assert.Throws<InvalidOperationException>(() => { _ = writer.GetCompletedSpan(); });
        });

        writer.WriteBatch(batch, TaskRow.Write);

        Assert.Equal("010104", Hex.Of(writer.GetCompletedSpan()));
    }

    [Fact]
    public void Reset_from_the_batch_count_refuses_the_batch_and_allows_reuse_after_reset()
    {
        var writer = new OahuWriter();
        writer.WriteBool(true);
        var batch = new RecordingBatch([new ListOp<TaskRow>.Clear()], writer.Reset);

        var failure = Assert.Throws<InvalidOperationException>(() => writer.WriteBatch(batch, TaskRow.Write));

        Assert.Contains("reset", failure.Message, StringComparison.Ordinal);
        Assert.Empty(batch.Reads);
        Assert.Throws<InvalidOperationException>(() => { _ = writer.GetCompletedSpan(); });
        AssertWritesAgainAfterReset(writer);
    }

    [Fact]
    public void A_write_in_the_count_getter_fails_before_the_batch_header()
    {
        var writer = new OahuWriter();
        var batch = new RecordingBatch([new ListOp<TaskRow>.Clear()], () => writer.WriteBool(false));

        var failure = Assert.Throws<InvalidOperationException>(() => writer.WriteBatch(batch, TaskRow.Write));

        Assert.Contains("Count getter", failure.Message, StringComparison.Ordinal);
        Assert.Empty(batch.Reads);
        Assert.Equal("00", Hex.Of(writer.WrittenSpan));
        Assert.Throws<InvalidOperationException>(() => writer.GetCompletedSpan());
        AssertWritesAgainAfterReset(writer);
    }

    [Theory]
    [InlineData(1, false, "0100")]
    [InlineData(1, true, "")]
    [InlineData(2, false, "020400")]
    public void A_mutating_indexer_fails_before_the_final_clear(int operationCount, bool reset, string expectedBytes)
    {
        var writer = new OahuWriter();
        var operations = Enumerable.Repeat<ListOp<TaskRow>>(new ListOp<TaskRow>.Clear(), operationCount).ToArray();
        var batch = new RecordingBatch(operations, onRead: index =>
        {
            if (index != operationCount - 1)
                return;

            if (reset)
                writer.Reset();
            else
                writer.WriteBool(false);
        });

        var failure = Assert.Throws<InvalidOperationException>(() => writer.WriteBatch(batch, TaskRow.Write));

        Assert.Contains("indexer", failure.Message, StringComparison.Ordinal);
        Assert.Equal(Enumerable.Range(0, operationCount), batch.Reads);
        Assert.Equal(expectedBytes, Hex.Of(writer.WrittenSpan));
        Assert.Throws<InvalidOperationException>(() => writer.GetCompletedSpan());
        AssertWritesAgainAfterReset(writer);
    }

    [Theory]
    [InlineData(false, "key", "0100")]
    [InlineData(true, "key", "")]
    [InlineData(false, null, "0100")]
    public void A_mutating_key_getter_fails_before_the_operation_and_its_row_writer(bool reset, string? key, string expectedBytes)
    {
        var writer = new OahuWriter();
        var row = new RowWithKeyGetter(() =>
        {
            if (reset)
                writer.Reset();
            else
                writer.WriteBool(false);
            return key!;
        });
        var rowWrites = 0;
        var failure = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteBatch([new ListOp<RowWithKeyGetter>.Insert(0, row)], (w, _) =>
            {
                rowWrites++;
                w.WriteString("key");
            }));

        Assert.Contains("Key getter", failure.Message, StringComparison.Ordinal);
        Assert.Equal(0, rowWrites);
        Assert.Equal(expectedBytes, Hex.Of(writer.WrittenSpan));
        Assert.Throws<InvalidOperationException>(() => writer.GetCompletedSpan());
        AssertWritesAgainAfterReset(writer);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_count_getter_that_changes_the_nesting_depth_or_faults_the_writer_fails_before_the_header(bool enter)
    {
        var writer = new OahuWriter();
        var batch = new RecordingBatch([new ListOp<TaskRow>.Clear()], () =>
        {
            if (enter)
                writer.EnterNested();
            else
                Assert.Throws<InvalidOperationException>(writer.ExitNested);
        });

        Assert.Throws<InvalidOperationException>(() => writer.WriteBatch(batch, TaskRow.Write));

        Assert.Empty(batch.Reads);
        Assert.Equal(0, writer.WrittenCount);
        Assert.Throws<InvalidOperationException>(() => writer.GetCompletedSpan());
        AssertWritesAgainAfterReset(writer);
    }

    [Fact]
    public void Each_operation_is_read_once_and_checked_just_before_it_is_written()
    {
        // The insert is read and written before the remove is read and refused.
        var writer = new OahuWriter();
        var batch = new RecordingBatch([new ListOp<TaskRow>.Insert(0, Milk), new ListOp<TaskRow>.Remove(-1)]);

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => writer.WriteBatch(batch, TaskRow.Write));

        Assert.Equal("batch", exception.ParamName);
        Assert.StartsWith("The operation at position 1 of the batch has a negative index.", exception.Message, StringComparison.Ordinal);
        Assert.Equal([0, 1], batch.Reads);
        Assert.StartsWith("02" + "00" + "00" + MilkHex, Hex.Of(writer.WrittenSpan), StringComparison.Ordinal);
        AssertWritesAgainAfterReset(writer);
    }

    // The text after the character and its index in the message of a refused key.
    private const string KeyRule =
        "A row key must not contain U+0000 or a lone surrogate: either can reach a native runtime as U+FFFD, and two " +
        "keys would then be one.";

    // A key that breaks the rules, then the message's printable key, character and index.
    private static readonly (string Key, string Printable, string Character, int Index)[] RefusedKeys =
    [
        ("a\0b", "a\\u0000b", "U+0000", 1),
        ("\0", "\\u0000", "U+0000", 0),
        ("\uD800", "\\uD800", "a lone surrogate, U+D800,", 0),
        ("ab\uDC00", "ab\\uDC00", "a lone surrogate, U+DC00,", 2),
        ("abc\uD83D", "abc\\uD83D", "a lone surrogate, U+D83D,", 3),

        // A low surrogate followed by a high one is two lone surrogates; the first is reported.
        ("\uDC00\uD800", "\\uDC00\\uD800", "a lone surrogate, U+DC00,", 0),

        // A pair is skipped as a whole, so the lone surrogate after it is reported, at its own index.
        ("\uD83D\uDE00\uD800", "\\uD83D\\uDE00\\uD800", "a lone surrogate, U+D800,", 2),

        // A high surrogate followed by the high surrogate of a pair: the first is lone.
        ("\uD800\uD83D\uDE00", "\\uD800\\uD83D\\uDE00", "a lone surrogate, U+D800,", 0),

        // A key with both: the one at the lower index is reported.
        ("\0\uD800", "\\u0000\\uD800", "U+0000", 0),
        ("x\uDC00\0", "x\\uDC00\\u0000", "a lone surrogate, U+DC00,", 1),

        // A high surrogate just before U+0000 is lone, and it comes first.
        ("x\uD800\0", "x\\uD800\\u0000", "a lone surrogate, U+D800,", 1),

        // An ellipsis in the key is escaped, so that it cannot be taken for a cut.
        ("a\u2026b\0", "a\\u2026b\\u0000", "U+0000", 3),

        // The ends of printable ASCII stay visible. Quotes, backslashes and code units outside it are escaped.
        (" ~\"\\\u001F\u007F\u0085\u00E9\0", " ~\\\"\\\\\\u001F\\u007F\\u0085\\u00E9\\u0000", "U+0000", 8),

        // An invisible char before the reported one is escaped, so the reported index can be counted in the printed key.
        ("ab\u200B\0", "ab\\u200B\\u0000", "U+0000", 3),

        // A key mixing format characters, separators, a space, a control character, a backslash and a letter.
        ("\u200D \u00A0\u2028x\u2029\u3000\\\u202E\t\u00AD\0", "\\u200D \\u00A0\\u2028x\\u2029\\u3000\\\\\\u202E\\u0009\\u00AD\\u0000", "U+0000", 11),

        // A space prints as itself. Each letter outside ASCII occupies one escaped code unit here.
        (" \u0434\u4E2D\u0639\u05E9 \0", " \\u0434\\u4E2D\\u0639\\u05E9 \\u0000", "U+0000", 6),

        // Invisible letters and marks, private-use and unassigned characters follow the same rule.
        ("\u115F\u1160\u3164\uFFA0\u034F\uFE0F\uE000\u0378\0", "\\u115F\\u1160\\u3164\\uFFA0\\u034F\\uFE0F\\uE000\\u0378\\u0000", "U+0000", 8),

        // A format character beyond U+FFFF is escaped as the two halves of its surrogate pair, as any pair is.
        ("\U000E0001\U0001D173\0", "\\uDB40\\uDC01\\uD834\\uDD73\\u0000", "U+0000", 4),
    ];

    // A char that prints as \uXXXX for being invisible or a separator, one of each kind: format characters (Cf), the
    // line and paragraph separators, and the space separators other than U+0020.
    [Theory]
    [InlineData("\u200B", "200B")]
    [InlineData("\u200C", "200C")]
    [InlineData("\u200D", "200D")]
    [InlineData("\u2060", "2060")]
    [InlineData("\uFEFF", "FEFF")]
    [InlineData("\u00AD", "00AD")]
    [InlineData("\u200E", "200E")]
    [InlineData("\u202E", "202E")]
    [InlineData("\u2066", "2066")]
    [InlineData("\u2028", "2028")]
    [InlineData("\u2029", "2029")]
    [InlineData("\u00A0", "00A0")]
    [InlineData("\u1680", "1680")]
    [InlineData("\u2000", "2000")]
    [InlineData("\u2005", "2005")]
    [InlineData("\u200A", "200A")]
    [InlineData("\u202F", "202F")]
    [InlineData("\u205F", "205F")]
    [InlineData("\u3000", "3000")]
    public void A_refused_key_shows_a_format_character_or_a_separator_other_than_U0020_as_an_escape(
        string character, string hex)
    {
        var writer = new OahuWriter();

        var exception = Assert.Throws<ArgumentException>(() =>
            writer.WriteBatch([new ListOp<TaskRow>.Insert(0, new TaskRow("k" + character + "\0", "", false))], TaskRow.Write));

        Assert.Equal(
            $"The operation at position 0 of the batch has the row key \"k\\u{hex}\\u0000\", which has U+0000 at index 2. " +
            $"{KeyRule} (Parameter 'batch')",
            exception.Message);
    }

    public static TheoryData<string, string, string, int, bool> RefusedKeyCases()
    {
        var data = new TheoryData<string, string, string, int, bool>();
        foreach (var (key, printable, character, index) in RefusedKeys)
        {
            data.Add(key, printable, character, index, true);
            data.Add(key, printable, character, index, false);
        }

        return data;
    }

    // True for an insert, false for a replace: the two operations that carry a row.
    public static TheoryData<bool> RowOperationCases => new() { true, false };

    // An insert, when insert is true, or a replace, of row at index 0.
    private static ListOp<T> RowOperation<T>(bool insert, T row)
        where T : IOahuKeyed =>
        insert ? new ListOp<T>.Insert(0, row) : new ListOp<T>.Replace(0, row);

    [Theory]
    [MemberData(nameof(RefusedKeyCases))]
    public void A_row_key_with_U0000_or_a_lone_surrogate_is_refused_with_its_first_such_character_and_index(
        string key, string printable, string character, int index, bool insert)
    {
        var writer = new OahuWriter();

        var exception = Assert.Throws<ArgumentException>(() =>
            writer.WriteBatch([RowOperation(insert, new TaskRow(key, "Milk", false))], TaskRow.Write));

        Assert.Equal("batch", exception.ParamName);
        Assert.Equal(
            $"The operation at position 0 of the batch has the row key \"{printable}\", which has {character} at index " +
            $"{index}. {KeyRule} (Parameter 'batch')",
            exception.Message);
        AssertWritesAgainAfterReset(writer);
    }

    [Theory]
    [MemberData(nameof(RowOperationCases))]
    public void A_row_with_a_null_key_is_an_argument_error_and_a_reset_writer_writes_again(bool insert)
    {
        var writer = new OahuWriter();

        var exception = Assert.Throws<ArgumentException>(() =>
            writer.WriteBatch(
                [new ListOp<TaskRow>.Clear(), RowOperation(insert, new TaskRow(null!, "Milk", false))], TaskRow.Write));

        Assert.Equal("batch", exception.ParamName);
        Assert.Equal(
            "The operation at position 1 of the batch has a row with a null key. (Parameter 'batch')", exception.Message);
        AssertWritesAgainAfterReset(writer);
    }

    [Theory]
    [MemberData(nameof(RowOperationCases))]
    public void A_union_row_whose_case_has_a_refused_key_is_refused(bool insert)
    {
        var writer = new OahuWriter();

        var exception = Assert.Throws<ArgumentException>(() =>
            writer.WriteBatch([RowOperation<BoardRow>(insert, new BoardRow.Card("c\0", "x"))], BoardRow.Write));

        Assert.Equal("batch", exception.ParamName);
        Assert.StartsWith(
            $"The operation at position 0 of the batch has the row key \"c\\u0000\", which has U+0000 at index 1. {KeyRule}",
            exception.Message,
            StringComparison.Ordinal);
        AssertWritesAgainAfterReset(writer);
    }

    [Theory]
    [MemberData(nameof(RowOperationCases))]
    public void A_refused_key_leaves_the_operations_before_it_written_none_of_its_own_bytes_and_a_faulted_writer(
        bool insert)
    {
        var writer = new OahuWriter();
        var rowsWritten = 0;
        ListOp<TaskRow>[] batch =
        [
            new ListOp<TaskRow>.Clear(),
            new ListOp<TaskRow>.Remove(0),
            new ListOp<TaskRow>.Move(0, 1),
            new ListOp<TaskRow>.Insert(0, Milk),
            RowOperation(insert, new TaskRow("\uDFFF", "Eggs", true)),
            new ListOp<TaskRow>.Clear(),
        ];

        var exception = Assert.Throws<ArgumentException>(() => writer.WriteBatch(batch, (w, row) =>
        {
            rowsWritten++;
            TaskRow.Write(w, row);
        }));

        Assert.StartsWith(
            $"The operation at position 4 of the batch has the row key \"\\uDFFF\", which has a lone surrogate, U+DFFF, " +
            $"at index 0. {KeyRule}",
            exception.Message,
            StringComparison.Ordinal);

        // The count, the four operations before the refused one, which include the three without a row, and nothing of
        // the refused one: its tag is not written and its row writer never ran.
        Assert.Equal(1, rowsWritten);
        Assert.Equal("06" + "04" + "0100" + "020001" + "0000" + MilkHex, Hex.Of(writer.WrittenSpan));
        Assert.Throws<InvalidOperationException>(() => writer.GetCompletedSpan());
        AssertWritesAgainAfterReset(writer);
    }

    // A long key, then the message's printable key and the reported index, which is the index in the whole key.
    public static TheoryData<string, string, int> LongKeyCases => new()
    {
        // 32 chars before the U+0000 and 32 after it fit, so the key is shown whole.
        { new string('a', 32) + "\0" + new string('b', 32), new string('a', 32) + "\\u0000" + new string('b', 32), 32 },

        // Cut at the start.
        { new string('a', 40) + "\0", "\u2026" + new string('a', 32) + "\\u0000", 40 },

        // Cut at the end.
        { "\0" + new string('b', 40), "\\u0000" + new string('b', 32) + "\u2026", 0 },

        // Cut at both ends.
        { new string('a', 40) + "\0" + new string('b', 40), "\u2026" + new string('a', 32) + "\\u0000" + new string('b', 32) + "\u2026", 40 },

        // The start would fall between the two halves of a pair, so the pair is left out.
        { new string('a', 7) + "\uD83D\uDE00" + new string('a', 31) + "\0", "\u2026" + new string('a', 31) + "\\u0000", 40 },

        // The end would fall between the two halves of a pair, so the pair is left out.
        { "\0" + new string('b', 31) + "\uD83D\uDE00" + "bbb", "\\u0000" + new string('b', 31) + "\u2026", 0 },

        // An ellipsis in the key is escaped, so one at the last shown char of an uncut key does not look like a cut.
        { "\0" + new string('b', 31) + "\u2026", "\\u0000" + new string('b', 31) + "\\u2026", 0 },

        // An ellipsis in the key at the end of the window of a cut key: escaped, then the cut's own ellipsis.
        { "\0" + new string('b', 31) + "\u2026" + "bbb", "\\u0000" + new string('b', 31) + "\\u2026" + "\u2026", 0 },

        // An ellipsis in the key at the start of the window of a cut key: the cut's own ellipsis, then the escaped one.
        { new string('a', 8) + "\u2026" + new string('a', 31) + "\0", "\u2026" + "\\u2026" + new string('a', 31) + "\\u0000", 40 },

        // An escaped char as the first shown char of a key cut at the start: the cut's ellipsis, then the escape.
        { new string('a', 8) + "\u200B" + new string('a', 31) + "\0", "\u2026" + "\\u200B" + new string('a', 31) + "\\u0000", 40 },

        // An escaped char just before the window is left out like any other.
        { new string('a', 7) + "\u200B" + new string('a', 32) + "\0", "\u2026" + new string('a', 32) + "\\u0000", 40 },

        // An escaped char as the last shown char of a key cut at the end: the escape, then the cut's ellipsis.
        { "\0" + new string('b', 31) + "\u00A0" + "bbb", "\\u0000" + new string('b', 31) + "\\u00A0" + "\u2026", 0 },

        // An escaped char just after the window is left out like any other.
        { "\0" + new string('b', 32) + "\u3000", "\\u0000" + new string('b', 32) + "\u2026", 0 },

        // The window counts chars of the key, not of the printed text: 32 escaped chars before the U+0000 fit.
        { string.Concat(Enumerable.Repeat("\u200B", 32)) + "\0", string.Concat(Enumerable.Repeat("\\u200B", 32)) + "\\u0000", 32 },
        { string.Concat(Enumerable.Repeat("\u2028", 33)) + "\0", "\u2026" + string.Concat(Enumerable.Repeat("\\u2028", 32)) + "\\u0000", 33 },

        // A format character beyond U+FFFF at the start of the window is shown as both halves of its pair, and one
        // whose pair the start would split is left out.
        { new string('a', 8) + "\U000E0001" + new string('a', 30) + "\0", "\u2026" + "\\uDB40\\uDC01" + new string('a', 30) + "\\u0000", 40 },
        { new string('a', 7) + "\U000E0001" + new string('a', 31) + "\0", "\u2026" + new string('a', 31) + "\\u0000", 40 },

        // A lone surrogate far into a long key is reported at its index in the whole key.
        { new string('a', 100) + "\uDC00" + new string('b', 100), "\u2026" + new string('a', 32) + "\\uDC00" + new string('b', 32) + "\u2026", 100 },
    };

    [Theory]
    [MemberData(nameof(LongKeyCases))]
    public void A_refused_long_key_is_shown_around_the_reported_character_with_an_ellipsis_where_it_is_cut(
        string key, string printable, int index)
    {
        var writer = new OahuWriter();

        var exception = Assert.Throws<ArgumentException>(() =>
            writer.WriteBatch([new ListOp<TaskRow>.Insert(0, new TaskRow(key, "", false))], TaskRow.Write));

        var character = key[index] == '\0' ? "U+0000" : $"a lone surrogate, U+{(int)key[index]:X4},";
        Assert.Equal(
            $"The operation at position 0 of the batch has the row key \"{printable}\", which has {character} at index " +
            $"{index}. {KeyRule} (Parameter 'batch')",
            exception.Message);
    }

    [Fact]
    public void A_short_key_that_ends_in_an_ellipsis_prints_differently_from_a_long_key_cut_at_that_point()
    {
        // Without escaping, both would print as the U+0000, 31 b's and an ellipsis.
        var uncut = KeyMessage("\0" + new string('b', 31) + "\u2026");
        var cut = KeyMessage("\0" + new string('b', 31) + "\uD83D\uDE00" + "bbb");

        Assert.Contains("\"\\u0000" + new string('b', 31) + "\\u2026\"", uncut, StringComparison.Ordinal);
        Assert.Contains("\"\\u0000" + new string('b', 31) + "\u2026\"", cut, StringComparison.Ordinal);
        Assert.NotEqual(uncut, cut);

        static string KeyMessage(string key)
        {
            var writer = new OahuWriter();
            return Assert.Throws<ArgumentException>(() =>
                writer.WriteBatch([new ListOp<TaskRow>.Insert(0, new TaskRow(key, "", false))], TaskRow.Write)).Message;
        }
    }

    [Fact]
    public void A_refused_key_of_a_million_chars_gives_a_short_message()
    {
        // Control chars, so that each shown char is escaped to six: the longest message a key can give.
        var key = new string('\u0001', 500_000) + "\0" + new string('\u0001', 499_999);
        var writer = new OahuWriter();

        var exception = Assert.Throws<ArgumentException>(() =>
            writer.WriteBatch([new ListOp<TaskRow>.Replace(0, new TaskRow(key, "", false))], TaskRow.Write));

        Assert.Contains("which has U+0000 at index 500000.", exception.Message, StringComparison.Ordinal);
        Assert.True(exception.Message.Length < 700, $"The message is {exception.Message.Length} chars long.");
    }

    public static TheoryData<string, string, bool> AllowedKeyCases()
    {
        // A valid key, and its bytes as a string.
        (string Key, string Hex)[] keys =
        [
            ("", "00"),
            ("a", "0161"),
            ("\uD83D\uDE00", "04f09f9880"),
            ("\uD83D\uDE00\uD83D\uDE00", "08f09f9880f09f9880"),
            ("a\uD83D\uDE00b", "0661f09f988062"),
            ("\uFFFD", "03efbfbd"),
            ("\u0001\u007f\"\\", "04" + "01" + "7f" + "22" + "5c"),
        ];
        var data = new TheoryData<string, string, bool>();
        foreach (var (key, hex) in keys)
        {
            data.Add(key, hex, true);
            data.Add(key, hex, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AllowedKeyCases))]
    public void A_key_with_a_surrogate_pair_U_FFFD_another_control_character_or_nothing_is_written(
        string key, string keyHex, bool insert)
    {
        var operation = RowOperation(insert, new TaskRow(key, "", false));
        var writer = new OahuWriter();

        writer.WriteBatch([operation], TaskRow.Write);

        Assert.Equal("01" + (insert ? "00" : "03") + "00" + keyHex + "00" + "00", Hex.Of(writer.GetCompletedSpan()));
        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal<ListOp<TaskRow>>([operation], reader.ReadBatch(TaskRow.Read));
        reader.EnsureEnd();
    }

    // After a failed write, a reset writer writes a batch as a new writer does.
    private static void AssertWritesAgainAfterReset(OahuWriter writer)
    {
        writer.Reset();
        writer.WriteBatch([new ListOp<TaskRow>.Insert(0, Milk)], TaskRow.Write);
        Assert.Equal("01" + "00" + "00" + MilkHex, Hex.Of(writer.GetCompletedSpan()));
    }

    private sealed class RowWithKeyGetter(Func<string> getKey) : IOahuKeyed
    {
        public string Key => getKey();
    }

    // A batch that records which positions are read, to show that each operation is read once.
    private sealed class RecordingBatch(ListOp<TaskRow>[] operations, Action? onCount = null, Action<int>? onRead = null)
        : IReadOnlyList<ListOp<TaskRow>>
    {
        public List<int> Reads { get; } = [];

        public int Count
        {
            get
            {
                onCount?.Invoke();
                return operations.Length;
            }
        }

        public ListOp<TaskRow> this[int index]
        {
            get
            {
                Reads.Add(index);
                onRead?.Invoke(index);
                return operations[index];
            }
        }

        public IEnumerator<ListOp<TaskRow>> GetEnumerator() => ((IEnumerable<ListOp<TaskRow>>)operations).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void Reading_with_a_null_callback_is_an_argument_error_and_does_not_move_the_reader()
    {
        var reader = new OahuReader(Hex.Bytes("01" + "04"));

        ArgumentNullException? exception = null;
        try
        {
            reader.ReadBatch<TaskRow>(null!);
        }
        catch (ArgumentNullException caught)
        {
            exception = caught;
        }

        Assert.NotNull(exception);
        Assert.Equal(2, reader.Remaining);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_row_writer_that_resets_the_writer_is_rejected(int writesAfterReset)
    {
        var writer = new OahuWriter();
        writer.WriteString("Milk");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteBatch([new ListOp<TaskRow>.Insert(0, Milk)], (w, row) =>
            {
                w.Reset();
                for (var i = 0; i < writesAfterReset; i++)
                    TaskRow.Write(w, row);
            }));

        Assert.Equal("A row writer reset the writer while its batch was being written.", exception.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_row_that_writes_no_bytes_is_refused_at_its_operation(bool insert)
    {
        var writer = new OahuWriter();
        ListOp<TaskRow>[] batch =
        [
            new ListOp<TaskRow>.Insert(0, Milk),
            insert ? new ListOp<TaskRow>.Insert(1, Eggs) : new ListOp<TaskRow>.Replace(0, Eggs),
        ];

        var failure = Assert.Throws<InvalidOperationException>(() => writer.WriteMessage(batch,
            static (w, operations) => w.WriteBatch(operations, static (rowWriter, row) =>
            {
                if (row == Milk)
                    TaskRow.Write(rowWriter, row);
            })));

        Assert.Contains("position 1", failure.Message, StringComparison.Ordinal);
        Assert.Contains("no bytes", failure.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => { _ = writer.GetCompletedSpan(); });
        AssertWritesAgainAfterReset(writer);
    }

    [Fact]
    public void A_row_writer_that_enters_without_exiting_is_rejected_after_that_row()
    {
        var writer = new OahuWriter();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteBatch(
                [new ListOp<TaskRow>.Clear(), new ListOp<TaskRow>.Replace(0, Milk), new ListOp<TaskRow>.Insert(0, Eggs)],
                static (w, row) =>
                {
                    w.EnterNested();
                    w.WriteString(row.Key);
                }));

        Assert.Equal(
            "A row of the batch left the nesting depth at 1, not 0 as before it. Every row must call ExitNested once " +
            "for each EnterNested.",
            exception.Message);
    }

    [Fact]
    public void A_row_reader_that_enters_without_exiting_is_rejected_after_that_row()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
        {
            var reader = new OahuReader(Hex.Bytes("01" + "01" + "00" + "00" + MilkHex));
            Assert.True(reader.ReadBool());
            reader.ReadBatch(static (ref OahuReader r) =>
            {
                r.EnterNested();
                return new TaskRow(r.ReadString(), r.ReadString(), r.ReadBool());
            });
        });

        Assert.Equal(
            "A row of the batch at byte offset 1 left the nesting depth at 1, not 0 as before it. Every row must call " +
            "ExitNested once for each EnterNested.",
            exception.Message);
    }

    [Fact]
    public void An_exception_from_the_row_writer_propagates_and_a_reset_writer_writes_again()
    {
        var writer = new OahuWriter();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            writer.WriteBatch([new ListOp<TaskRow>.Insert(0, Milk)], static (_, _) =>
                throw new InvalidOperationException("The row cannot be written.")));

        Assert.Equal("The row cannot be written.", exception.Message);

        writer.Reset();
        writer.WriteBatch([new ListOp<TaskRow>.Insert(0, Milk)], TaskRow.Write);
        Assert.Equal("01" + "00" + "00" + MilkHex, Hex.Of(writer.WrittenSpan));
    }

    [Fact]
    public void A_batch_adds_no_nesting_depth_so_its_rows_nest_64_deep()
    {
        var deepest = NodeRow.Chain(64);
        var writer = new OahuWriter();
        writer.WriteBatch([new ListOp<NodeRow>.Insert(0, deepest)], NodeRow.Write);

        var reader = new OahuReader(writer.WrittenSpan);
        var read = Assert.IsType<ListOp<NodeRow>.Insert>(Assert.Single(reader.ReadBatch(NodeRow.Read)));
        reader.EnsureEnd();
        Assert.Equal(64, read.Item.Depth);

        writer.Reset();
        Assert.Throws<InvalidOperationException>(() =>
            writer.WriteBatch([new ListOp<NodeRow>.Insert(0, NodeRow.Chain(65))], NodeRow.Write));
    }

    [Fact]
    public void A_row_at_depth_65_is_rejected_as_nested_too_deep()
    {
        // A batch of one insert at 0, then 65 rows, each the only child of the one before: its key, the empty string,
        // then its children's count, 01, or 00 for the last.
        var hex = "01" + "00" + "00" + string.Concat(Enumerable.Repeat("0001", 64)) + "0000";

        var exception = Assert.Throws<OahuFormatException>(() =>
        {
            var reader = new OahuReader(Hex.Bytes(hex));
            reader.ReadBatch(NodeRow.Read);
        });

        Assert.Equal(3 + (64 * 2), exception.Offset);
        Assert.Equal(
            $"The value at byte offset {3 + (64 * 2)} is at nesting depth 65, deeper than the largest nesting depth, 64.",
            exception.Message);
    }

    [Fact]
    public void Writing_a_batch_with_a_cached_delegate_allocates_nothing()
    {
        ListOp<TaskRow>[] batch =
        [
            new ListOp<TaskRow>.Clear(),
            new ListOp<TaskRow>.Insert(0, Milk),
            new ListOp<TaskRow>.Move(0, 0),
            new ListOp<TaskRow>.Replace(0, Eggs),
            new ListOp<TaskRow>.Remove(0),

            // Keys with a surrogate pair, from which the check reads the key a char at a time, U+FFFD after a pair
            // included, and a key of U+FFFD alone.
            new ListOp<TaskRow>.Insert(0, new TaskRow("\uD83D\uDE00", "", false)),
            new ListOp<TaskRow>.Replace(0, new TaskRow("x\uD83D\uDE00\uFFFDy\uD83D\uDE00", "", true)),
            new ListOp<TaskRow>.Insert(1, new TaskRow("\uFFFD", "", false)),
        ];
        var writer = new OahuWriter();

        Assert.Equal(0, Allocations.Smallest(() =>
        {
            writer.Reset();
            writer.WriteBatch(batch, TaskRow.Write);
        }));
    }

    [Fact]
    public void Reading_a_batch_allocates_only_its_array_and_its_operations()
    {
        var input = Hex.Bytes("03" + "0101" + "020001" + "04");

        // The same work, less the batch: the array of three operations and the operations, kept reachable the same way.
        var arrayAndOperations = Allocations.Smallest(() => _sink = new ListOp<TaskRow>[]
        {
            new ListOp<TaskRow>.Remove(1),
            new ListOp<TaskRow>.Move(0, 1),
            new ListOp<TaskRow>.Clear(),
        });
        var read = Allocations.Smallest(() =>
        {
            var reader = new OahuReader(input);
            _sink = reader.ReadBatch(TaskRow.Read);
        });

        Assert.True(arrayAndOperations > 0);
        Assert.Equal(arrayAndOperations, read);
    }

    [Fact]
    public void Batches_mixed_with_other_values_are_read_in_the_order_written()
    {
        var writer = new OahuWriter(1);
        writer.WriteString("Milk");
        writer.WriteBatch([new ListOp<TaskRow>.Clear()], TaskRow.Write);
        writer.WriteList([1, 2], static (w, item) => w.WriteInt(item));
        writer.WriteBatch([new ListOp<TaskRow>.Insert(1, Eggs), new ListOp<TaskRow>.Remove(0)], TaskRow.Write);
        writer.WritePresence(false);
        writer.WriteBatch([new ListOp<BoardRow>.Insert(0, new BoardRow.Card("c", "x"))], BoardRow.Write);
        writer.WriteBool(true);

        Assert.Equal(
            "044d696c6b" + "0104" + "020204" + "02" + "0001" + EggsHex + "0100" + "00" + "01" + "0000" + "0101630178" +
            "01",
            Hex.Of(writer.WrittenSpan));

        var reader = new OahuReader(writer.WrittenSpan);
        Assert.Equal("Milk", reader.ReadString());
        Assert.Equal<ListOp<TaskRow>>([new ListOp<TaskRow>.Clear()], reader.ReadBatch(TaskRow.Read));
        Assert.Equal<int>([1, 2], reader.ReadList(static (ref OahuReader r) => r.ReadInt()));
        Assert.Equal<ListOp<TaskRow>>(
            [new ListOp<TaskRow>.Insert(1, Eggs), new ListOp<TaskRow>.Remove(0)], reader.ReadBatch(TaskRow.Read));
        Assert.False(reader.ReadPresence());
        Assert.Equal<ListOp<BoardRow>>(
            [new ListOp<BoardRow>.Insert(0, new BoardRow.Card("c", "x"))], reader.ReadBatch(BoardRow.Read));
        Assert.True(reader.ReadBool());
        reader.EnsureEnd();
    }

    private static OahuFormatException ReadBatchFailure(ref OahuReader reader)
    {
        try
        {
            reader.ReadBatch(TaskRow.Read);
        }
        catch (OahuFormatException caught)
        {
            return caught;
        }

        throw new InvalidOperationException("ReadBatch did not throw.");
    }

    // A row, with the codec a generator would write for it: EnterNested, its fields in order, ExitNested.
    public sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed
    {
        public static void Write(OahuWriter writer, TaskRow row)
        {
            writer.EnterNested();
            writer.WriteString(row.Key);
            writer.WriteString(row.Text);
            writer.WriteBool(row.Done);
            writer.ExitNested();
        }

        public static TaskRow Read(ref OahuReader reader)
        {
            reader.EnterNested();
            var key = reader.ReadString();
            var text = reader.ReadString();
            var done = reader.ReadBool();
            reader.ExitNested();
            return new TaskRow(key, text, done);
        }
    }

    // A row that is a union, with the codec a generator would write for it: EnterNested once, the case index, the
    // case's fields, ExitNested.
    public abstract record BoardRow(string Key) : IOahuKeyed
    {
        public static void Write(OahuWriter writer, BoardRow row)
        {
            writer.EnterNested();
            switch (row)
            {
                case Header header:
                    writer.WriteIndex(0, 2);
                    writer.WriteString(header.Key);
                    writer.WriteString(header.Title);
                    break;
                case Card card:
                    writer.WriteIndex(1, 2);
                    writer.WriteString(card.Key);
                    writer.WriteString(card.Text);
                    break;
                default:
                    throw new InvalidOperationException("Unknown case.");
            }

            writer.ExitNested();
        }

        public static BoardRow Read(ref OahuReader reader)
        {
            reader.EnterNested();
            var index = reader.ReadIndex(2);
            var key = reader.ReadString();
            var text = reader.ReadString();
            reader.ExitNested();
            return index == 0 ? new Header(key, text) : new Card(key, text);
        }

        public sealed record Header(string Key, string Title) : BoardRow(Key);

        public sealed record Card(string Key, string Text) : BoardRow(Key);
    }

    // A row that holds rows of its own type, so that a value of it can nest as deep as the input says.
    public sealed record NodeRow(string Key, OahuList<NodeRow> Children) : IOahuKeyed
    {
        public int Depth => 1 + (Children.Count == 0 ? 0 : Children.Max(child => child.Depth));

        public static NodeRow Chain(int depth)
        {
            var row = new NodeRow("", []);
            for (var i = 1; i < depth; i++)
                row = new NodeRow("", [row]);
            return row;
        }

        public static void Write(OahuWriter writer, NodeRow row)
        {
            writer.EnterNested();
            writer.WriteString(row.Key);
            writer.WriteList(row.Children, Write);
            writer.ExitNested();
        }

        public static NodeRow Read(ref OahuReader reader)
        {
            reader.EnterNested();
            var key = reader.ReadString();
            var children = reader.ReadList(Read);
            reader.ExitNested();
            return new NodeRow(key, children);
        }
    }
}

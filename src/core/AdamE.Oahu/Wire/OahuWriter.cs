using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Unicode;

namespace AdamE.Oahu.Wire;

/// <summary>
/// Writes values in Oahu's wire format to a growable byte buffer that the writer owns.
/// </summary>
/// <remarks>
/// A writer is not thread-safe. The codec of a record or a union calls <see cref="EnterNested"/> and
/// <see cref="ExitNested"/> around the value's parts. Use <see cref="WriteMessage{T}"/> to encode a whole message
/// and obtain its bytes only when the codec succeeds.
/// </remarks>
public sealed class OahuWriter
{
    private const int DefaultCapacity = 256;

    private static readonly SearchValues<char> AsciiChars =
        SearchValues.Create(string.Create(128, 0, static (chars, _) =>
        {
            for (var i = 0; i < chars.Length; i++)
                chars[i] = (char)i;
        }));

    // The most chars of a refused key that its message shows before the reported char, and the most it shows after.
    private const int KeyContextChars = 32;

    // How many chars after a surrogate pair FindForbiddenKeyChar reads one at a time before it searches again.
    internal const int KeyScanStretch = 64;

    // The surrogates, U+D800 to U+DFFF: the chars a row key may hold only as half of a surrogate pair. U+0000, which a
    // key may never hold, is searched for on its own; see FindForbiddenKeyChar.
    private static readonly SearchValues<char> Surrogates =
        SearchValues.Create(string.Create(0x800, 0, static (chars, _) =>
        {
            for (var i = 0; i < chars.Length; i++)
                chars[i] = (char)(0xD800 + i);
        }));

    private byte[] _buffer;
    private int _count;

    // Counts calls to Reset so a message, list or batch can detect a reset by caller-supplied code.
    private int _resets;

    // The number of record and union values entered and not yet exited.
    private int _depth;

    // The number of WriteList and WriteBatch calls in progress, including while reading the caller's batch count.
    // Each call lowers it on exit. Reset preserves it.
    private int _sequences;

    // True while WriteMessage runs its codec, so that GetCompletedSpan and a nested WriteMessage refuse.
    private bool _writingMessage;

    // Set when any write, list, batch or message threw, so that GetCompletedSpan refuses the partial message. Reset
    // clears it, unless called from inside a list or batch. A reset inside a WriteMessage codec does clear it, and
    // WriteMessage then detects that reset through _resets.
    private bool _faulted;

    /// <summary>Creates a writer with a default initial capacity.</summary>
    public OahuWriter()
        : this(DefaultCapacity)
    {
    }

    /// <summary>Creates a writer whose buffer starts with room for <paramref name="initialCapacity"/> bytes.</summary>
    /// <param name="initialCapacity">The number of bytes the buffer holds before it first grows. It may be 0.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="initialCapacity"/> is negative.</exception>
    public OahuWriter(int initialCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(initialCapacity);
        _buffer = initialCapacity == 0 ? [] : new byte[initialCapacity];
    }

    /// <summary>The bytes written since the writer was created or last reset.</summary>
    /// <remarks>
    /// The span is valid until the next write or <see cref="Reset"/>. Use <see cref="GetCompletedSpan"/> to get the
    /// bytes after a successful manual encode, or use <see cref="WriteMessage{T}"/> to run the whole codec.
    /// </remarks>
    public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _count);

    /// <summary>The number of bytes written since the writer was created or last reset.</summary>
    public int WrittenCount => _count;

    /// <summary>
    /// Returns the written bytes after checking that every value entered has been exited and no message codec,
    /// list or batch is still running.
    /// </summary>
    /// <remarks>
    /// Calling it from a list item writer, a batch row writer, or a batch's count getter, indexer or row key getter
    /// throws because the message is still being written. It also throws after any write method, list, batch or message
    /// threw, until <see cref="Reset"/>, even when the caller caught the exception and the nesting is balanced.
    /// </remarks>
    /// <returns>The span of written bytes, valid until the next write or <see cref="Reset"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// A value entered with <see cref="EnterNested"/> has not been exited with <see cref="ExitNested"/>, a
    /// message codec, list or batch is still running, or a write method threw since the writer was last reset.
    /// </exception>
    public ReadOnlySpan<byte> GetCompletedSpan()
    {
        if (_writingMessage)
            throw new InvalidOperationException("The message codec is still running.");

        if (_sequences != 0 || _faulted)
        {
            throw new InvalidOperationException(
                "A list or batch is still being written, or a write failed before the writer was reset.");
        }

        if (_depth != 0)
        {
            throw new InvalidOperationException(
                $"{_depth} nested value(s) entered with EnterNested have not been exited with ExitNested.");
        }

        return WrittenSpan;
    }

    /// <summary>Starts a new message, runs its codec and returns the completed bytes.</summary>
    /// <remarks>
    /// The writer is reset before encoding. If the codec or the completion check throws, the exception propagates
    /// and <see cref="GetCompletedSpan"/> refuses the partial bytes until the writer is reset. A call that throws
    /// before encoding, for a <see langword="null"/> codec or while a codec, list or batch is active, also faults the
    /// writer, so <see cref="GetCompletedSpan"/> refuses whatever it held. A subsequent call to
    /// this method resets the writer and can encode another message. The codec must not reset the writer or start
    /// another message.
    /// </remarks>
    /// <param name="value">The value to encode.</param>
    /// <param name="write">The codec that writes the entire message.</param>
    /// <returns>The span of completed bytes, valid until the next write or <see cref="Reset"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="write"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The writer is already in a message codec, list or batch, the codec reset the writer, or the message failed
    /// the completion checks.
    /// </exception>
    public ReadOnlySpan<byte> WriteMessage<T>(T value, Action<OahuWriter, T> write)
    {
        if (write is null || _writingMessage || _sequences != 0)
        {
            _faulted = true;
            ArgumentNullException.ThrowIfNull(write);
            throw new InvalidOperationException("Cannot start a message while a message codec, list or batch is active.");
        }

        Reset();
        var resets = _resets;
        _writingMessage = true;
        try
        {
            write(this, value);
            if (_resets != resets)
                throw new InvalidOperationException("The message codec reset the writer.");

            _writingMessage = false;
            return GetCompletedSpan();
        }
        catch
        {
            _faulted = true;
            throw;
        }
        finally
        {
            _writingMessage = false;
        }
    }

    /// <summary>Empties the writer so that it can write another message.</summary>
    /// <remarks>
    /// The nesting depth returns to zero. The buffer is kept and never shrinks, so it keeps the size that the largest
    /// message written so far needed. Calling it during a message codec, list or batch invalidates the encode.
    /// <see cref="GetCompletedSpan"/> then throws until the writer is reset outside the codec, list or batch.
    /// </remarks>
    public void Reset()
    {
        // A reset during a list or batch faults the encode, even if caller-supplied code then throws or tries to
        // obtain the completed span before returning.
        _faulted = _sequences != 0;
        _count = 0;
        _depth = 0;
        _resets++;
    }

    /// <summary>
    /// Enters a record or union value: raises the nesting depth by one, and refuses the value if that takes the depth
    /// past <see cref="OahuFormat.MaxNestingDepth"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The codec of a record or a union, generated or written by hand, calls it once for each value it writes: before
    /// writing anything of the value, so before a record's first field or a union's case index. It calls
    /// <see cref="ExitNested"/> after the value's last field. A record with no fields calls both too. No other codec
    /// calls them: lists, nullable values, enums and other values do not add depth.
    /// </para>
    /// <para>
    /// Every record value counts, including a value of a record type that never contains itself. A union value and its
    /// selected case count as one level. A union's codec calls this method once, writes the case index and the case's
    /// fields, then calls <see cref="ExitNested"/> once. The same rule applies to a union in a record field.
    /// </para>
    /// <para>
    /// When the value is refused, nothing of it has been written and the depth is unchanged. The exception propagates
    /// through the codecs of the values that enclose it, which do not call <see cref="ExitNested"/>, so the writer's
    /// contents and depth are then unspecified: call <see cref="Reset"/> before writing another message. The call
    /// allocates nothing.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The value would be nested deeper than <see cref="OahuFormat.MaxNestingDepth"/>.
    /// </exception>
    public void EnterNested()
    {
        if (_depth >= OahuFormat.MaxNestingDepth)
        {
            _faulted = true;
            throw new InvalidOperationException(
                $"The value at byte offset {_count} is at nesting depth {_depth + 1}, deeper than the largest " +
                $"nesting depth, {OahuFormat.MaxNestingDepth}.");
        }

        _depth++;
    }

    /// <summary>
    /// Exits the record or union value entered last with <see cref="EnterNested"/>: lowers the nesting depth by one.
    /// </summary>
    /// <remarks>Call it after the value's last field. The call allocates nothing.</remarks>
    /// <exception cref="InvalidOperationException">No value is entered: the depth is already zero.</exception>
    public void ExitNested()
    {
        if (_depth == 0)
        {
            _faulted = true;
            throw new InvalidOperationException("ExitNested was called with no nested value entered.");
        }

        _depth--;
    }

    /// <summary>
    /// Returns a value whose type has no <c>?</c>, and refuses it when it is null.
    /// </summary>
    /// <remarks>
    /// <para>
    /// C# does not keep a reference whose type has no <c>?</c> from being null when the program runs, and the wire
    /// format has no byte for such a null: only a nullable value has a presence byte. A codec, generated or written by
    /// hand, calls this where it reads a string, a record or a union out of the value it writes, and writes what the
    /// call returns: <c>writer.WriteString(OahuWriter.NotNull(row.Name, "PartRow.Name"))</c>. A list, a record struct
    /// and an enum are never null, and need no call.
    /// </para>
    /// <para>
    /// The refusal's message is "<paramref name="position"/> is null. A value whose type has no ? is never null." It
    /// holds nothing of the app's but the position, which the codec wrote. Because the refusal is an
    /// <see cref="OahuFaultException"/>, the end of the app prints the message, so the app's author is told which
    /// value to fix.
    /// </para>
    /// <para>
    /// Nothing has reported the refusal when it is thrown. The exporter reports it, as it reports anything a codec
    /// lets go. Thrown where no exporter called the codec, it is an exception like any other. It is a method of the
    /// type and not of a writer, so it does not itself mark a writer: <see cref="WriteMessage{T}"/>,
    /// <see cref="WriteList{T}"/> and <see cref="WriteBatch{T}"/> refuse their bytes when their codec throws, and a
    /// codec called outside them leaves what it wrote before the refusal. The call allocates nothing unless it refuses.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The value's type: a string, a record class or a union.</typeparam>
    /// <param name="value">The value as the codec read it.</param>
    /// <param name="position">
    /// Where the value is, as the start of a sentence: a record's field, as <c>PartRow.Name</c>; a field of a union's
    /// case, as <c>DownloadStatus.Failed.Reason</c>; a stream's value, as <c>Stream FileName's value</c>; or an item
    /// of a list at one of those, as <c>An item of PartRow.Tags</c>.
    /// </param>
    /// <returns><paramref name="value"/>.</returns>
    /// <exception cref="OahuFaultException"><paramref name="value"/> is null.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="position"/> is null.</exception>
    public static T NotNull<T>([NotNull] T? value, string position)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(position);
        if (value is null)
            throw new OahuFaultException($"{position} is null. A value whose type has no ? is never null.");

        return value;
    }

    /// <summary>
    /// Refuses an enum value that is none of its enum's declared values. It always throws.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An enum is written as the position of its value among the enum's declared values, so a value that was cast from
    /// a number the enum does not declare, or made of two values together, has no index. An enum's codec calls this
    /// for the value its switch has no label for, in the place of <see cref="WriteIndex"/>.
    /// </para>
    /// <para>
    /// The refusal's message is "<paramref name="enumName"/> has no member with the number N. An enum's value is one
    /// of its members.", where N is the value's number in decimal, written the same way in every culture. Making it runs
    /// none of the app's code. The refusal
    /// is thrown and reported as <see cref="NotNull{T}"/> says.
    /// </para>
    /// </remarks>
    /// <typeparam name="TEnum">The enum.</typeparam>
    /// <param name="enumName">The enum's name, as the contract has it.</param>
    /// <param name="value">The value the enum does not declare.</param>
    /// <exception cref="OahuFaultException">Always.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="enumName"/> is null.</exception>
    [DoesNotReturn]
    public static void ThrowUndeclaredEnumValue<TEnum>(string enumName, TEnum value)
        where TEnum : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(enumName);

        // The number is written the same way whatever the thread's culture is: an enum's own formatting takes its
        // minus sign from the culture.
        var number = Type.GetTypeCode(typeof(TEnum)) == TypeCode.UInt64
            ? Convert.ToUInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)
            : Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
        throw new OahuFaultException(
            $"{enumName} has no member with the number {number}. An enum's value is one of its members.");
    }

    /// <summary>
    /// Refuses a union value that is none of its union's cases. It always throws.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A union is written as the index of its case, so a value of a type the union does not declare as a case has no
    /// index. The contract rules allow no such type where the analyzer can see it, in the union's assembly or the
    /// contract's; one declared in another assembly is found only here. A union's codec calls this for the value its
    /// switch has no case for, with the value's own type.
    /// </para>
    /// <para>
    /// The refusal's message is "<paramref name="unionName"/> has no case T. A union's value is one of its cases.",
    /// where T is the full name of <paramref name="actual"/>. Making it runs none of the app's code. The refusal is
    /// thrown and reported as <see cref="NotNull{T}"/> says.
    /// </para>
    /// </remarks>
    /// <param name="unionName">The union's name, as the contract has it.</param>
    /// <param name="actual">The type of the value, from <see cref="object.GetType"/>.</param>
    /// <exception cref="OahuFaultException">Always.</exception>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="unionName"/> or <paramref name="actual"/> is null.
    /// </exception>
    [DoesNotReturn]
    public static void ThrowNotACase(string unionName, Type actual)
    {
        ArgumentNullException.ThrowIfNull(unionName);
        ArgumentNullException.ThrowIfNull(actual);
        throw new OahuFaultException(
            $"{unionName} has no case {actual.FullName ?? actual.Name}. A union's value is one of its cases.");
    }

    /// <summary>
    /// Writes <paramref name="value"/> as an unsigned variable-length integer, in the shortest form: 1 to 10 bytes.
    /// </summary>
    /// <param name="value">The value to write.</param>
    /// <exception cref="InvalidOperationException">The message would be longer than <see cref="Array.MaxLength"/> bytes.</exception>
    public void WriteVarUInt(ulong value)
    {
        var size = VarUIntSize(value);
        WriteVarUInt(Reserve(size), value);
    }

    /// <summary>Writes a count, such as a length or a number of items, as an unsigned variable-length integer.</summary>
    /// <param name="count">The count to write.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">The message would be longer than <see cref="Array.MaxLength"/> bytes.</exception>
    public void WriteCount(int count)
    {
        if (count < 0)
        {
            _faulted = true;
            ArgumentOutOfRangeException.ThrowIfNegative(count);
        }

        WriteVarUInt((ulong)count);
    }

    /// <summary>
    /// Writes the index of an enum's value or a union's case, as an unsigned variable-length integer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The codec of an enum writes its value as this index alone. The codec of a union calls
    /// <see cref="EnterNested"/>, writes the index of its case with this method, writes that case's fields, then calls
    /// <see cref="ExitNested"/>.
    /// </para>
    /// <para>
    /// The index is the position of the value among the enum's declared values, or of the case among the union's
    /// cases, in declaration order, counting from 0. It is not an enum value's numeric value, and an enum's numeric
    /// values and names are never written. <paramref name="count"/> is the number of values or cases the type has, so
    /// that the writer never writes an index that a reader of the type rejects. The call allocates nothing.
    /// </para>
    /// </remarks>
    /// <param name="index">The index to write, from 0 to <paramref name="count"/> - 1.</param>
    /// <param name="count">The number of values of the enum or cases of the union. It is at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="count"/> is less than 1, or <paramref name="index"/> is negative or not less than
    /// <paramref name="count"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">The message would be longer than <see cref="Array.MaxLength"/> bytes.</exception>
    public void WriteIndex(int index, int count)
    {
        if (count < 1 || index < 0 || index >= count)
        {
            _faulted = true;
            ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, count);
        }

        WriteVarUInt((ulong)index);
    }

    /// <summary>Writes <paramref name="value"/> as one byte: 0 for <see langword="false"/>, 1 for <see langword="true"/>.</summary>
    /// <param name="value">The value to write.</param>
    /// <exception cref="InvalidOperationException">The message would be longer than <see cref="Array.MaxLength"/> bytes.</exception>
    public void WriteBool(bool value) => Reserve(1)[0] = value ? (byte)1 : (byte)0;

    /// <summary>
    /// Writes <paramref name="value"/> zigzag-encoded, as an unsigned variable-length integer in the shortest form: 1 to
    /// 5 bytes.
    /// </summary>
    /// <param name="value">The value to write.</param>
    /// <exception cref="InvalidOperationException">The message would be longer than <see cref="Array.MaxLength"/> bytes.</exception>
    public void WriteInt(int value) => WriteVarUInt((uint)((value << 1) ^ (value >> 31)));

    /// <summary>
    /// Writes <paramref name="value"/> zigzag-encoded, as an unsigned variable-length integer in the shortest form: 1 to
    /// 10 bytes.
    /// </summary>
    /// <param name="value">The value to write.</param>
    /// <exception cref="InvalidOperationException">The message would be longer than <see cref="Array.MaxLength"/> bytes.</exception>
    public void WriteLong(long value) => WriteVarUInt((ulong)((value << 1) ^ (value >> 63)));

    /// <summary>Writes <paramref name="value"/> as eight bytes: its IEEE 754 bit pattern, little-endian.</summary>
    /// <remarks>
    /// The bits of <paramref name="value"/> are written unchanged, including negative zero and a NaN's sign and payload.
    /// The format does not promise that a NaN's payload survives to the reader's side, because a runtime may quieten a
    /// signalling NaN before it reaches a writer.
    /// </remarks>
    /// <param name="value">The value to write.</param>
    /// <exception cref="InvalidOperationException">The message would be longer than <see cref="Array.MaxLength"/> bytes.</exception>
    public void WriteDouble(double value) =>
        BinaryPrimitives.WriteInt64LittleEndian(Reserve(sizeof(double)), BitConverter.DoubleToInt64Bits(value));

    /// <summary>
    /// Writes <paramref name="value"/> as the number of milliseconds since the Unix epoch, 1970-01-01T00:00:00Z,
    /// written as for <see cref="WriteLong"/>.
    /// </summary>
    /// <remarks>
    /// A fraction of a millisecond is rounded down, towards the earlier time, also before 1970: 0.9999 ms after the epoch
    /// is written as 0, and 0.5 ms before it as -1. The offset is not written, so two values for the same instant with
    /// different offsets are written the same, and the reader gets the instant in UTC.
    /// </remarks>
    /// <param name="value">The instant to write.</param>
    /// <exception cref="InvalidOperationException">The message would be longer than <see cref="Array.MaxLength"/> bytes.</exception>
    public void WriteInstant(DateTimeOffset value) => WriteLong(value.ToUnixTimeMilliseconds());

    /// <summary>
    /// Writes <paramref name="value"/> as its count of 100-nanosecond ticks, written as for <see cref="WriteLong"/>.
    /// </summary>
    /// <remarks>Every <see cref="TimeSpan"/> is written exactly.</remarks>
    /// <param name="value">The duration to write.</param>
    /// <exception cref="InvalidOperationException">The message would be longer than <see cref="Array.MaxLength"/> bytes.</exception>
    public void WriteDuration(TimeSpan value) => WriteLong(value.Ticks);

    /// <summary>Writes <paramref name="value"/> as four bytes: its red, green, blue and alpha components, in that order.</summary>
    /// <remarks>
    /// The components are written unchanged, so a transparent color keeps its red, green and blue. A color is always four
    /// bytes, with no length. The call allocates nothing.
    /// </remarks>
    /// <param name="value">The color to write.</param>
    /// <exception cref="InvalidOperationException">The message would be longer than <see cref="Array.MaxLength"/> bytes.</exception>
    public void WriteColor(OahuColor value)
    {
        var span = Reserve(OahuFormat.ColorSize);
        span[0] = value.Red;
        span[1] = value.Green;
        span[2] = value.Blue;
        span[3] = value.Alpha;
    }

    /// <summary>
    /// Writes <paramref name="value"/> as its UTF-8 byte length, written as a count, followed by its UTF-8 bytes.
    /// </summary>
    /// <remarks>
    /// The length is in bytes, not characters. No terminator or byte-order mark is added, and U+0000 and U+FEFF are
    /// written as ordinary characters. A string that is not well-formed UTF-16 is still written: each lone surrogate,
    /// a high surrogate that no low surrogate follows or a low surrogate that no high surrogate comes before, is
    /// written as U+FFFD, the bytes <c>ef bf bd</c>. So the bytes are always well-formed UTF-8, and the length counts
    /// three bytes for each replaced surrogate. A string cut in the middle of a character then shows one replacement
    /// character instead of ending the app. The string's UTF-8 bytes, with its length and the bytes written before it,
    /// must fit in <see cref="Array.MaxLength"/> bytes, which also keeps the length within the largest count; a write
    /// that does not fit throws and leaves the written bytes as they were.
    /// </remarks>
    /// <param name="value">The string to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The message would be longer than <see cref="Array.MaxLength"/> bytes.</exception>
    public void WriteString(string value)
    {
        if (value is null)
        {
            _faulted = true;
            ArgumentNullException.ThrowIfNull(value);
        }

        // Each UTF-16 char takes 1 to 3 UTF-8 bytes: a char below U+0800 takes 1 or 2, any other char outside a pair
        // takes 3, a lone surrogate included, since it becomes the three bytes of U+FFFD, and a pair's two chars take
        // 4. So the byte length is from value.Length to three times that. When both bounds take the same number of
        // length bytes and the larger fits in the buffer, the string is encoded once, straight after the length.
        // Otherwise its exact byte length is counted first.
        var maxByteCount = (long)value.Length * 3;
        var prefixSize = VarUIntSize((ulong)value.Length);
        long byteCapacity;
        if (prefixSize == VarUIntSize((ulong)maxByteCount) && _count + prefixSize + maxByteCount <= _buffer.Length)
        {
            byteCapacity = maxByteCount;
        }
        else
        {
            byteCapacity = Utf8ByteCount(value);
            prefixSize = VarUIntSize((ulong)byteCapacity);
            EnsureCapacity(_count + prefixSize + byteCapacity);
        }

        var destination = _buffer.AsSpan(_count + prefixSize, (int)byteCapacity);
        var status = Utf8.FromUtf16(value, destination, out _, out var bytesWritten, replaceInvalidSequences: true);

        Debug.Assert(status == OperationStatus.Done);
        Debug.Assert(VarUIntSize((ulong)bytesWritten) == prefixSize);
        WriteVarUInt(_buffer.AsSpan(_count, prefixSize), (ulong)bytesWritten);
        _count += prefixSize + bytesWritten;
    }

    /// <summary>
    /// Writes the presence byte of a nullable value: 0 when the value is absent, 1 when it is present.
    /// </summary>
    /// <remarks>
    /// A nullable value is its presence byte, followed by the value only when it is present. After writing
    /// <see langword="true"/>, write the value itself; after <see langword="false"/>, write nothing more for it.
    /// </remarks>
    /// <param name="present"><see langword="true"/> when the value is present.</param>
    /// <exception cref="InvalidOperationException">The message would be longer than <see cref="Array.MaxLength"/> bytes.</exception>
    public void WritePresence(bool present) => Reserve(1)[0] = present ? (byte)1 : (byte)0;

    /// <summary>
    /// Writes a list: the number of items, written as a count, followed by each item in order, written by
    /// <paramref name="writeItem"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The list is an <see cref="OahuList{T}"/>, the list of a contract value, and it is passed without boxing. It is
    /// immutable, so its count and items cannot change while it is written. Every item must take at least one byte,
    /// because a reader rejects a count larger than the bytes that remain after it. Items can be of any kind, including
    /// lists and nullable values.
    /// </para>
    /// <para>
    /// Pass a method group of a static method or a <see langword="static"/> lambda for <paramref name="writeItem"/>, so
    /// that the delegate is created once and cached. The method itself allocates nothing.
    /// </para>
    /// <para>
    /// After each item, the method checks that the item wrote at least one byte, so that a reader accepts the count. An
    /// item that writes nothing is refused, even when other items write more than one byte.
    /// </para>
    /// <para>
    /// <paramref name="writeItem"/> must not call <see cref="Reset"/>, because that would remove the list's count and
    /// everything written before it. After each item, the method throws if that item reset the writer.
    /// </para>
    /// <para>
    /// A list does not add nesting depth and does not call <see cref="EnterNested"/>: the codec of a record or union
    /// item does that itself. After each item, the method throws if that item left the depth different from what it
    /// was before it, because the item called <see cref="EnterNested"/> and <see cref="ExitNested"/> a different
    /// number of times. So an item that enters without exiting is reported as that fault, not as a value nested too
    /// deep.
    /// </para>
    /// <para>
    /// A <see langword="null"/> <paramref name="writeItem"/> throws before anything is written. If
    /// <paramref name="writeItem"/> throws, the writer was reset, an item changed the depth, or an item wrote no bytes,
    /// the exception propagates and the writer's contents are unspecified: call
    /// <see cref="Reset"/> before writing another message.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The type of the items.</typeparam>
    /// <param name="items">The items to write.</param>
    /// <param name="writeItem">Writes one item to the writer it is given.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writeItem"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The message would be longer than <see cref="Array.MaxLength"/> bytes, <paramref name="writeItem"/> reset the
    /// writer, an item left the nesting depth different from what it was before it, or an item wrote no bytes.
    /// </exception>
    public void WriteList<T>(OahuList<T> items, Action<OahuWriter, T> writeItem)
    {
        if (writeItem is null)
        {
            _faulted = true;
            ArgumentNullException.ThrowIfNull(writeItem);
        }

        var span = items.AsSpan();
        _sequences++;
        var completed = false;
        try
        {
            WriteCount(span.Length);
            var resets = _resets;
            var depth = _depth;
            for (var i = 0; i < span.Length; i++)
            {
                var itemStart = _count;
                writeItem(this, span[i]);

                // The checks run after each item, so that an item that enters without exiting is reported here rather
                // than reaching the depth limit within the list and being reported as a too-deep value. A reset
                // followed by enough writes can leave _count above itemStart, so the byte check alone misses it. A
                // reset also zeroes the depth, so it is checked first.
                if (_resets != resets)
                {
                    throw new InvalidOperationException(
                        "An item writer reset the writer while its list was being written.");
                }

                if (_depth != depth)
                {
                    throw new InvalidOperationException(
                        $"An item of the list left the nesting depth at {_depth}, not {depth} as before it. Every " +
                        "item must call ExitNested once for each EnterNested.");
                }

                // Only Reset lowers _count, so once every item has written a byte, the items have written at least as
                // many bytes as there are items, and a reader's count check passes.
                if (_count == itemStart)
                {
                    throw new InvalidOperationException(
                        $"The item at position {i} of the list wrote no bytes. Every item must write at least one " +
                        "byte.");
                }
            }

            completed = true;
        }
        finally
        {
            EndSequence(completed);
        }
    }

    // Ends a WriteList or WriteBatch call. One that did not complete, whatever threw, faults the writer until Reset.
    private void EndSequence(bool completed)
    {
        _sequences--;
        if (!completed)
            _faulted = true;
    }

    /// <summary>
    /// Writes a keyed list's batch: the number of operations, written as a count, followed by each operation in order,
    /// its tag and then its payload. A row is written by <paramref name="writeRow"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The tag is written as a variable-length integer, as an enum's index is: 0 for
    /// <see cref="ListOp{T}.Insert"/>, 1 for <see cref="ListOp{T}.Remove"/>, 2 for <see cref="ListOp{T}.Move"/>, 3 for
    /// <see cref="ListOp{T}.Replace"/> and 4 for <see cref="ListOp{T}.Clear"/>, so it is always one byte. The payload of
    /// an insert or a replace is its index, then its row; of a remove, its index; of a move, its from index, then its to
    /// index; of a clear, nothing. Each index is written as a count.
    /// </para>
    /// <para>
    /// A batch has at least one operation. An empty list is replayed as one <see cref="ListOp{T}.Clear"/>, and a
    /// delivered batch is never empty, so the format gives an empty batch no bytes and a reader rejects one.
    /// </para>
    /// <para>
    /// <see cref="IReadOnlyCollection{T}.Count"/> is read once, before the count is written, and the batch must not
    /// change while it is written. The batch is already active while the count is read. The count getter, batch
    /// indexer and row's key getter cannot obtain a completed span. If any of them writes bytes, resets the writer,
    /// changes its nesting depth or faults it, the batch fails before it writes the count or the affected operation.
    /// The method reads each operation once, just before it writes it, and checks it then:
    /// that it is not <see langword="null"/>, that its indexes are not negative, and that the row of an insert or a
    /// replace is not <see langword="null"/> and has a valid key. So a batch that fails this check at an operation after
    /// the first has already written the operations before it, and none of the failing operation's bytes. The method
    /// does not check whether an index is in range for the list or whether keys stay unique; whoever applies the batch
    /// does.
    /// </para>
    /// <para>
    /// A row's key, its <see cref="IOahuKeyed.Key"/>, is read once for the check, and it is valid when it follows the
    /// rules of <see cref="IOahuKeyed"/>: it is not <see langword="null"/>, it holds no lone surrogate and it holds no
    /// U+0000. A surrogate pair, U+FFFD itself and an empty key are valid. A lone surrogate would be written as U+FFFD
    /// and U+0000 can be read as U+FFFD, so two keys could arrive as one; the method refuses such a key rather than
    /// write it. The message of the refusal names the operation's position in the batch and the first char, from the
    /// left, that breaks the rule, and its index in the key, counted in UTF-16 code units; a high surrogate that U+0000
    /// follows is that char, as a lone surrogate. In the printed key, each UTF-16 code unit outside printable ASCII
    /// (U+0020 through U+007E) appears as \uXXXX. A supplementary character therefore appears as two escapes.
    /// Printable ASCII appears as itself, with backslashes and double quotes escaped. The message shows up to
    /// 32 code units before the reported one and 32 after it. A cut that would split a surrogate pair shows one
    /// fewer code unit at that edge. An unescaped ellipsis marks each cut. An ellipsis in the key appears as \u2026.
    /// The check scans the key once and allocates nothing for a valid key. It checks what <see
    /// cref="IOahuKeyed.Key"/> returns, not the bytes <paramref name="writeRow"/> writes for it.
    /// </para>
    /// <para>
    /// Pass a method group of a static method or a <see langword="static"/> lambda for <paramref name="writeRow"/>, so
    /// that the delegate is created once and cached. The method itself allocates nothing.
    /// </para>
    /// <para>
    /// A batch and its operations do not add nesting depth and do not call <see cref="EnterNested"/>: a row is a record
    /// or a union, and its codec does that itself, so a row of a batch is at depth 1. After each row, the method throws
    /// if <paramref name="writeRow"/> reset the writer, changed the depth, or wrote no bytes. Even an empty key takes
    /// one byte for its length.
    /// </para>
    /// <para>
    /// A <see langword="null"/> <paramref name="batch"/> or <paramref name="writeRow"/>, or an empty batch, throws before
    /// the batch writes any bytes. An exception from the count getter, batch indexer, row's key getter or
    /// <paramref name="writeRow"/> propagates. After any failure, the writer's contents are unspecified and
    /// <see cref="GetCompletedSpan"/> refuses them. This includes a getter or indexer that changed the writer, an
    /// invalid operation or key, and a row writer that reset the writer, changed the nesting depth or wrote no bytes.
    /// Call <see cref="Reset"/> before writing another message.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The type of a row.</typeparam>
    /// <param name="batch">The operations to write, at least one.</param>
    /// <param name="writeRow">Writes one row to the writer it is given.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="batch"/> or <paramref name="writeRow"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">An operation has a negative index.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="batch"/> is empty, an operation is <see langword="null"/>, or the row of an insert or a replace is
    /// <see langword="null"/> or has a key that is <see langword="null"/>, holds a lone surrogate or holds U+0000.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The message would exceed <see cref="Array.MaxLength"/>, the count getter, indexer or key getter changed
    /// the writer, or <paramref name="writeRow"/> reset the writer, changed its nesting depth or wrote no bytes.
    /// </exception>
    public void WriteBatch<T>(IReadOnlyList<ListOp<T>> batch, Action<OahuWriter, T> writeRow)
        where T : IOahuKeyed
    {
        if (batch is null || writeRow is null)
        {
            _faulted = true;
            ArgumentNullException.ThrowIfNull(batch);
            ArgumentNullException.ThrowIfNull(writeRow);
        }

        _sequences++;
        var completed = false;
        try
        {
            var resets = _resets;
            var beforeCount = BatchAccessorState;
            var count = batch.Count;
            CheckBatchAccessor(beforeCount, "The batch's Count getter");
            if (count == 0)
            {
                throw new ArgumentException(
                    "A batch has at least one operation. An empty list is replayed as one Clear.", nameof(batch));
            }

            WriteCount(count);
            var depth = _depth;
            for (var i = 0; i < count; i++)
            {
                // Each operation is read once and checked just before it is written, as WriteList writes each item: a
                // failure leaves the operations before it written, and the writer must then be reset.
                var beforeItem = BatchAccessorState;
                var item = batch[i];
                CheckBatchAccessor(beforeItem, "The batch indexer");
                var operation = BatchOperation<T>.Of(item, i);
                CheckOperation(operation, i);
                WriteVarUInt(operation.Tag);
                if (operation.IndexCount > 0)
                    WriteCount(operation.First);
                if (operation.IndexCount > 1)
                    WriteCount(operation.Second);
                if (!operation.HasRow)
                    continue;

                var rowStart = _count;
                writeRow(this, operation.Row);

                // As in WriteList: a reset also zeroes the depth, so it is checked first.
                if (_resets != resets)
                {
                    throw new InvalidOperationException(
                        "A row writer reset the writer while its batch was being written.");
                }

                if (_depth != depth)
                {
                    throw new InvalidOperationException(
                        $"A row of the batch left the nesting depth at {_depth}, not {depth} as before it. Every row " +
                        "must call ExitNested once for each EnterNested.");
                }

                if (_count == rowStart)
                {
                    throw new InvalidOperationException(
                        $"The row of the batch operation at position {i} wrote no bytes. Every row must write its key.");
                }
            }

            completed = true;
        }
        finally
        {
            EndSequence(completed);
        }
    }

    // A successful write can only append bytes. A reset can restore the byte count and depth, so track it separately.
    private readonly record struct AccessorState(int Bytes, int Depth, int Resets, bool Faulted);

    private AccessorState BatchAccessorState => new(_count, _depth, _resets, _faulted);

    private void CheckBatchAccessor(AccessorState before, string accessor)
    {
        if (BatchAccessorState != before)
        {
            var change = _resets != before.Resets ? "reset" : "changed";
            throw new InvalidOperationException($"{accessor} {change} the writer.");
        }
    }

    private void CheckOperation<T>(BatchOperation<T> operation, int position)
        where T : IOahuKeyed
    {
        if ((operation.IndexCount > 0 && operation.First < 0) || (operation.IndexCount > 1 && operation.Second < 0))
        {
            throw new ArgumentOutOfRangeException(
                "batch", $"The operation at position {position} of the batch has a negative index.");
        }

        if (!operation.HasRow)
            return;

        if (operation.Row is null)
            throw new ArgumentException($"The operation at position {position} of the batch has a null row.", "batch");

        var beforeKey = BatchAccessorState;
        var key = operation.Row.Key;
        CheckBatchAccessor(beforeKey, "The row's Key getter");
        CheckKey(key, position);
    }

    // A row key is not null, holds no lone surrogate and holds no U+0000, as IOahuKeyed says: the format writes a lone
    // surrogate as U+FFFD, and a runtime whose strings cannot hold U+0000 reads each U+0000 as U+FFFD, so two keys would
    // arrive as one. Nothing is allocated unless the key breaks the rule. The first offending char from the left is
    // reported; a high surrogate that U+0000 follows is lone.
    private static void CheckKey(string? key, int position)
    {
        if (key is null)
        {
            throw new ArgumentException(
                $"The operation at position {position} of the batch has a row with a null key.", "batch");
        }

        var index = FindForbiddenKeyChar(key);
        if (index < 0)
            return;

        var c = key[index];
        throw c == '\0'
            ? KeyCharacterError(key, index, position, "U+0000")
            : KeyCharacterError(key, index, position, $"a lone surrogate, U+{(int)c:X4},");
    }

    // The index of the first U+0000 or lone surrogate in key, or -1 when it holds neither. It takes two vectorized
    // searches rather than one search for U+0000 and the surrogates together: SearchValues falls back to a char at a
    // time test for each non-ASCII char of a set that mixes U+0000 with the surrogates, which makes keys with non-ASCII
    // text several times slower, while a set of the surrogates alone is one range. The first search finds the first
    // U+0000; the second looks for surrogates only before it, since the first offending char is the one reported. From
    // a surrogate the second search finds, the key is read a char at a time, stepping over each well-formed pair, until
    // KeyScanStretch chars in a row after a pair hold no surrogate; the search then resumes. A search costs more to
    // start than a few chars cost to read, so pairs a few chars apart, such as emoji in text, are read through rather
    // than searched for one by one. A surrogate that is not half of a pair is lone. The search uses SearchValues
    // because IndexOfAnyInRange allocates before the JIT optimizes it, which the tests that check that a valid key
    // allocates nothing would see.
    internal static int FindForbiddenKeyChar(ReadOnlySpan<char> key)
    {
        var nul = key.IndexOf('\0');
        var head = nul < 0 ? key : key[..nul];

        var i = 0;
        while (true)
        {
            var found = head[i..].IndexOfAny(Surrogates);
            if (found < 0)
                return nul;

            i += found;
            var end = i + 1;
            while (i < end)
            {
                var c = head[i];
                if (char.IsSurrogate(c))
                {
                    if (!char.IsHighSurrogate(c) || i + 1 == head.Length || !char.IsLowSurrogate(head[i + 1]))
                        return i;

                    i += 2;
                    end = Math.Min(head.Length, i + KeyScanStretch);
                }
                else
                {
                    i++;
                }
            }

            if (i == head.Length)
                return nul;
        }
    }

    private static ArgumentException KeyCharacterError(string key, int index, int position, string character) =>
        new(
            $"The operation at position {position} of the batch has the row key \"{PrintableKey(key, index)}\", " +
            $"which has {character} at index {index}. A row key must not contain U+0000 or a lone surrogate: either " +
            "can reach a native runtime as U+FFFD, and two keys would then be one.",
            "batch");

    // Show up to KeyContextChars UTF-16 code units on either side of index, escaping each unit outside printable
    // ASCII. Only a cut contributes an unescaped ellipsis. Keep a surrogate pair together at each edge.
    internal static string PrintableKey(string key, int index)
    {
        var start = Math.Max(0, index - KeyContextChars);
        if (start > 0 && char.IsLowSurrogate(key[start]) && char.IsHighSurrogate(key[start - 1]))
            start++;

        var end = (int)Math.Min(key.Length, (long)index + 1 + KeyContextChars);
        if (end < key.Length && char.IsHighSurrogate(key[end - 1]) && char.IsLowSurrogate(key[end]))
            end--;

        var builder = new StringBuilder(end - start + 16);
        if (start > 0)
            builder.Append('\u2026');

        foreach (var c in key.AsSpan(start, end - start))
        {
            if (c == '\\')
                builder.Append(@"\\");
            else if (c == '"')
                builder.Append("\\\"");
            else if (c is < ' ' or > '~')
                builder.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
            else
                builder.Append(c);
        }

        if (end < key.Length)
            builder.Append('\u2026');

        return builder.ToString();
    }

    // The parts of one operation that the format writes. Of names each of the five cases and has no discard arm, so
    // the compiler checks that it handles every case of the closed ListOp<T>.
    private readonly record struct BatchOperation<T>(byte Tag, int IndexCount, int First, int Second, bool HasRow, T Row)
        where T : IOahuKeyed
    {
        public static BatchOperation<T> Of(ListOp<T>? operation, int position) => operation switch
        {
            null => throw new ArgumentException($"The operation at position {position} of the batch is null.", "batch"),
            ListOp<T>.Insert insert => new(OahuFormat.InsertTag, 1, insert.Index, 0, true, insert.Item),
            ListOp<T>.Remove remove => new(OahuFormat.RemoveTag, 1, remove.Index, 0, false, default!),
            ListOp<T>.Move move => new(OahuFormat.MoveTag, 2, move.From, move.To, false, default!),
            ListOp<T>.Replace replace => new(OahuFormat.ReplaceTag, 1, replace.Index, 0, true, replace.Item),
            ListOp<T>.Clear => new(OahuFormat.ClearTag, 0, 0, 0, false, default!),
        };
    }

    // Seven value bits per byte; zero still takes one byte.
    private static int VarUIntSize(ulong value) => (70 - BitOperations.LeadingZeroCount(value | 1)) / 7;

    private static void WriteVarUInt(Span<byte> span, ulong value)
    {
        var i = 0;
        while (value >= 0x80)
        {
            span[i++] = (byte)(value | 0x80);
            value >>= 7;
        }

        span[i] = (byte)value;
    }

    // The number of UTF-8 bytes WriteString writes for value: 1, 2 or 3 for each char outside a pair, a lone surrogate
    // counted as the three bytes of U+FFFD, and 4 for each well-formed pair. Counted as a long because the bytes of a
    // string can exceed int range. A vectorized search skips the leading ASCII chars, then the rest is counted a char
    // at a time. Nothing is allocated. The search uses SearchValues because IndexOfAnyExceptInRange allocates before
    // the JIT optimizes it.
    internal static long Utf8ByteCount(ReadOnlySpan<char> value)
    {
        var firstNonAscii = value.IndexOfAnyExcept(AsciiChars);
        if (firstNonAscii < 0)
            return value.Length;

        long count = firstNonAscii;
        for (var i = firstNonAscii; i < value.Length; i++)
        {
            var c = value[i];
            if (c < 0x80)
            {
                count += 1;
            }
            else if (c < 0x800)
            {
                count += 2;
            }
            else if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                count += 4;
                i++;
            }
            else
            {
                count += 3;
            }
        }

        return count;
    }

    private Span<byte> Reserve(int size)
    {
        EnsureCapacity((long)_count + size);
        var span = _buffer.AsSpan(_count, size);
        _count += size;
        return span;
    }

    private void EnsureCapacity(long required)
    {
        if (required > _buffer.Length)
            Grow(required);
    }

    private void Grow(long required)
    {
        if (required > Array.MaxLength)
        {
            _faulted = true;
            throw new InvalidOperationException($"The writer cannot hold more than {Array.MaxLength} bytes.");
        }

        var doubled = Math.Min((long)_buffer.Length * 2, Array.MaxLength);
        try
        {
            Array.Resize(ref _buffer, (int)Math.Max(doubled, required));
        }
        catch
        {
            // An OutOfMemoryException leaves the bytes as they were, but the write that needed the room did not happen.
            _faulted = true;
            throw;
        }
    }
}

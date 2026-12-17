using System.Globalization;

namespace AdamE.Oahu;

/// <summary>
/// The bytes value of a contract: an immutable run of bytes of any content, such as an image or a file's content, that
/// is equal to another when their bytes are equal.
/// </summary>
/// <remarks>
/// <para>
/// Build one with <see cref="Create(ReadOnlySpan{byte})"/>, which takes an array or a span, such as
/// <c>OahuBytes.Create(File.ReadAllBytes(path))</c>. The wire format writes it as its length, then its bytes, unchanged:
/// the bytes are not text, and nothing checks them.
/// </para>
/// <para>
/// <b>Immutable.</b> Nothing changes a value after it is built: it has no member that changes it, and nothing it gives
/// out lets its bytes change. <see cref="Create(ReadOnlySpan{byte})"/> always copies the bytes it is given, so changing
/// the array or span it was built from afterwards does not change the value, and there is no way to build one around an
/// array without a copy. <see cref="AsSpan"/> and <see cref="AsMemory"/> are read-only, <see cref="ToArray"/> returns
/// a copy, and the stream of <see cref="OpenRead"/> cannot be written and never hands the array to other code. Code
/// that reaches the array behind the span or the memory and writes to it, as
/// <see cref="System.Runtime.InteropServices.MemoryMarshal"/> lets it, with
/// <see cref="System.Runtime.InteropServices.MemoryMarshal.TryGetArray{T}(ReadOnlyMemory{T}, out ArraySegment{T})"/>
/// for one, breaks that guarantee for every copy of the value, and is not supported. <see cref="Stream"/> itself
/// reaches that array: a stream that does not override
/// <see cref="Stream.WriteAsync(ReadOnlyMemory{byte}, CancellationToken)"/> is given the value's own array when it is
/// written the memory. A stream that only reads what it is given to write, as every stream should, is safe. To write
/// a value to a stream that may not, copy it there from <see cref="OpenRead"/>.
/// </para>
/// <para>
/// <b>Equal by content.</b> Two values are equal when they have the same length and the same byte at each position.
/// <see cref="Equals(OahuBytes)"/>, <see cref="Equals(object)"/>, <c>==</c> and <c>!=</c> all make that comparison. So a
/// record with a bytes field compares by the bytes, through the record's own compiler-generated equality. Comparing two
/// values of the same length takes time linear in their length, so comparing two large equal values reads both
/// whole; values of different lengths compare at once, and so do two copies of one value, such as an unchanged field of
/// a record and of a record copied from it with <see langword="with"/>. <see cref="GetHashCode"/> reads every byte,
/// each time it is called.
/// </para>
/// <para>
/// <b>Never null.</b> It is a struct, so a bytes field of a record cannot be <see langword="null"/>.
/// <see langword="default"/>, <c>new OahuBytes()</c>, <see cref="Empty"/> and the value created from no bytes are the
/// same value, the empty value, and each behaves as the empty value everywhere. A value that may be absent is an
/// <c>OahuBytes?</c>, a <see cref="Nullable{T}"/>, which the wire format writes with a presence byte; an absent value
/// and an empty one are different values.
/// </para>
/// <para>
/// <b>Cost.</b> The value is one reference to an array, which it shares with every copy of it, so copying it copies no
/// bytes. Reading <see cref="Length"/>, <see cref="AsSpan"/> and <see cref="AsMemory"/> allocates nothing. A message
/// holds the whole value, so writing it copies its bytes into the message, and reading it copies them out into an array
/// of its own. <see cref="ToString"/> gives the length alone, never the bytes, which may be a secret.
/// </para>
/// </remarks>
public readonly struct OahuBytes : IEquatable<OahuBytes>
{
    // Null for the empty value, so that default is the empty value. Never an empty array, so that two empty values
    // hold the same reference. Never changed, and never exposed in a way that lets it change.
    private readonly byte[]? _bytes;

    private OahuBytes(byte[] bytes) => _bytes = bytes.Length == 0 ? null : bytes;

    /// <summary>The empty value, the same value as <see langword="default"/>.</summary>
    public static OahuBytes Empty => default;

    /// <summary>The number of bytes.</summary>
    public int Length => _bytes?.Length ?? 0;

    /// <summary>Whether the value has no bytes.</summary>
    public bool IsEmpty => _bytes is null;

    /// <summary>Two values are equal when they have the same length and the same bytes, in order.</summary>
    /// <param name="left">A value.</param>
    /// <param name="right">Another value.</param>
    /// <returns>Whether the two values are equal, as <see cref="Equals(OahuBytes)"/> says.</returns>
    public static bool operator ==(OahuBytes left, OahuBytes right) => left.Equals(right);

    /// <summary>Two values differ when their lengths differ or a byte at the same position differs.</summary>
    /// <param name="left">A value.</param>
    /// <param name="right">Another value.</param>
    /// <returns>Whether the two values are not equal, as <see cref="Equals(OahuBytes)"/> says.</returns>
    public static bool operator !=(OahuBytes left, OahuBytes right) => !left.Equals(right);

    /// <summary>Returns a value of a copy of <paramref name="bytes"/>.</summary>
    /// <remarks>
    /// It takes an array or a span. The bytes are always copied, so changing the array or span afterwards does not
    /// change the value. No bytes give the empty value, with no allocation.
    /// </remarks>
    /// <param name="bytes">The bytes, in order.</param>
    /// <returns>A value of the bytes.</returns>
    public static OahuBytes Create(ReadOnlySpan<byte> bytes) => bytes.IsEmpty ? default : new(bytes.ToArray());

    // Takes the array it is given, which the caller must never change or hand out afterwards. OahuReader.ReadBytes
    // uses it for the array it has just filled; everything else copies.
    internal static OahuBytes Own(byte[] bytes) => new(bytes);

    /// <summary>The bytes, as a read-only span.</summary>
    /// <remarks>The span is empty for the empty value. Reading it allocates nothing.</remarks>
    /// <returns>A span over the bytes.</returns>
    public ReadOnlySpan<byte> AsSpan() => new(_bytes);

    /// <summary>The bytes, as read-only memory, for an API that takes memory, such as an asynchronous write to a stream.</summary>
    /// <remarks>The memory is empty for the empty value. Reading it allocates nothing.</remarks>
    /// <returns>Memory over the bytes.</returns>
    public ReadOnlyMemory<byte> AsMemory() => new(_bytes);

    /// <summary>Returns a new array of a copy of the bytes.</summary>
    /// <remarks>
    /// Each call copies the bytes into a new array, which the caller may change without changing the value. The empty
    /// value gives an empty array, which allocates nothing.
    /// </remarks>
    /// <returns>An array of the bytes.</returns>
    public byte[] ToArray() => AsSpan().ToArray();

    /// <summary>Returns a stream that reads the bytes, from the first.</summary>
    /// <remarks>
    /// The stream reads the value's own bytes and is at position 0. It can seek, and it cannot be written or resized.
    /// It never hands the value's array to other code: each read copies into the caller's buffer, and
    /// <see cref="Stream.CopyTo(Stream)"/> and <see cref="Stream.CopyToAsync(Stream)"/> copy through a buffer of their
    /// own, so a destination that changes the buffer it is given to write does not change the value. It is not a
    /// <see cref="MemoryStream"/>. Each call returns a new stream, which allocates the stream alone. The empty value
    /// gives a stream with no bytes.
    /// </remarks>
    /// <returns>A read-only stream of the bytes.</returns>
    public Stream OpenRead() => new OahuBytesStream(_bytes ?? []);

    /// <summary>Whether this value and <paramref name="other"/> have the same length and the same bytes, in order.</summary>
    /// <remarks>
    /// Two copies of one value are equal at once, without reading their bytes, and two values of different lengths are
    /// not equal at once. Otherwise the comparison reads the bytes until they differ, in time linear in the length, and
    /// allocates nothing. Every empty value equals every other, including <see langword="default"/>.
    /// </remarks>
    /// <param name="other">The value to compare with.</param>
    /// <returns>Whether the two values are equal.</returns>
    public bool Equals(OahuBytes other)
    {
        var bytes = _bytes;
        var others = other._bytes;
        if (bytes == others)
            return true;

        if (bytes is null || others is null || bytes.Length != others.Length)
            return false;

        return new ReadOnlySpan<byte>(bytes).SequenceEqual(others);
    }

    /// <summary>Whether <paramref name="obj"/> is an <see cref="OahuBytes"/> equal to this one.</summary>
    /// <param name="obj">The object to compare with.</param>
    /// <returns>
    /// Whether <paramref name="obj"/> is an <see cref="OahuBytes"/> equal to this value as
    /// <see cref="Equals(OahuBytes)"/> says. An array of the same bytes is not.
    /// </returns>
    public override bool Equals(object? obj) => obj is OahuBytes other && Equals(other);

    /// <summary>Returns a hash code of the bytes, consistent with <see cref="Equals(OahuBytes)"/>.</summary>
    /// <remarks>
    /// The hash code is of every byte, in order, so two equal values have the same hash code. It is computed again on
    /// each call, in time linear in the length, and is not cached. It allocates nothing. Like a string's, it differs from
    /// one run of the process to the next.
    /// </remarks>
    /// <returns>The hash code.</returns>
    public override int GetHashCode()
    {
        var hash = default(HashCode);
        hash.AddBytes(AsSpan());
        return hash.ToHashCode();
    }

    /// <summary>Returns the value's length, such as <c>OahuBytes(1024 bytes)</c>, and never its bytes.</summary>
    /// <remarks>
    /// The bytes may be a secret, such as a key or a private file, so the text holds only the length, in the invariant
    /// culture and with no digit grouping: <c>OahuBytes(0 bytes)</c>, <c>OahuBytes(1 byte)</c>.
    /// </remarks>
    /// <returns>The text of the value.</returns>
    public override string ToString()
    {
        var length = Length;
        return "OahuBytes(" + length.ToString(CultureInfo.InvariantCulture) + (length == 1 ? " byte)" : " bytes)");
    }
}

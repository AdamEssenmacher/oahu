using System.Globalization;
using AdamE.Oahu.Tests.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Contracts;

public sealed class OahuBytesTests
{
    // Keep each value made in the allocation tests reachable, so that the runtime cannot drop the work. A value is kept
    // in a field of its own type, because storing it as an object would box it.
    private static OahuBytes _bytes;
    private static int _number;
    private static bool _flag;

    public sealed record Attachment(string Name, OahuBytes Content);

    public sealed record Holder(OahuBytes? Preview);

    // Construction

    [Fact]
    public void Create_takes_an_array_or_a_span_and_keeps_its_bytes_in_order()
    {
        byte[] array = [1, 2, 3];
        ReadOnlySpan<byte> span = [1, 2, 3];

        foreach (var value in new[] { OahuBytes.Create(array), OahuBytes.Create(span), OahuBytes.Create(array.AsSpan()) })
        {
            Assert.Equal(3, value.Length);
            Assert.False(value.IsEmpty);
            Assert.Equal("010203", Hex.Of(value.AsSpan()));
        }
    }

    [Fact]
    public void Default_new_Empty_and_a_value_of_no_bytes_are_the_empty_value()
    {
        var values = new[]
        {
            default, new OahuBytes(), OahuBytes.Empty, OahuBytes.Create([]), OahuBytes.Create(Array.Empty<byte>()),
            OahuBytes.Create(new byte[] { 1, 2 }.AsSpan(1, 0)),
        };

        foreach (var value in values)
        {
            Assert.Equal(0, value.Length);
            Assert.True(value.IsEmpty);
            Assert.True(value.AsSpan().IsEmpty);
            Assert.True(value.AsMemory().IsEmpty);
            Assert.Empty(value.ToArray());
            Assert.Equal("OahuBytes(0 bytes)", value.ToString());
            AssertEqual(OahuBytes.Empty, value);
        }
    }

    [Fact]
    public void A_record_s_default_bytes_field_is_the_empty_value()
    {
        Assert.True(new Attachment("a", OahuBytes.Create([])) == new Attachment("a", default));
    }

    [Fact]
    public void Creating_an_empty_value_allocates_nothing()
    {
        Assert.Equal(0, Allocations.Smallest(() => _bytes = OahuBytes.Create([])));
        Assert.Equal(0, Allocations.Smallest(() => _bytes = OahuBytes.Create(ReadOnlySpan<byte>.Empty)));
        Assert.Equal(0, Allocations.Smallest(() => _bytes = OahuBytes.Empty));
    }

    // Immutability

    [Fact]
    public void Changing_the_array_a_value_was_built_from_does_not_change_the_value()
    {
        byte[] source = [1, 2, 3];
        var fromArray = OahuBytes.Create(source);
        var fromSpan = OahuBytes.Create(source.AsSpan());

        source[0] = 9;
        Array.Resize(ref source, 1);

        Assert.Equal("010203", Hex.Of(fromArray.AsSpan()));
        Assert.Equal("010203", Hex.Of(fromSpan.AsSpan()));
    }

    [Fact]
    public void Changing_the_span_a_value_was_built_from_does_not_change_the_value()
    {
        Span<byte> source = stackalloc byte[] { 1, 2 };
        var value = OahuBytes.Create(source);

        source[1] = 7;

        Assert.Equal("0102", Hex.Of(value.AsSpan()));
    }

    [Fact]
    public void ToArray_returns_a_new_copy_each_time()
    {
        var value = OahuBytes.Create([1, 2, 3]);

        var first = value.ToArray();
        var second = value.ToArray();
        first[0] = 9;

        Assert.NotSame(first, second);
        Assert.Equal([1, 2, 3], second);
        Assert.Equal("010203", Hex.Of(value.AsSpan()));
        Assert.Equal([1, 2, 3], value.ToArray());
    }

    [Fact]
    public void AsMemory_reads_the_same_bytes_as_AsSpan()
    {
        var value = OahuBytes.Create([1, 2, 3]);

        Assert.True(value.AsMemory().Span.SequenceEqual(value.AsSpan()));
        Assert.Equal(3, value.AsMemory().Length);
    }

    [Fact]
    public void OpenRead_gives_a_read_only_stream_of_exactly_the_bytes_that_does_not_hand_out_its_buffer()
    {
        var value = OahuBytes.Create([1, 2, 3, 4]);
        using var stream = value.OpenRead();

        Assert.Equal(0, stream.Position);
        Assert.Equal(4, stream.Length);
        Assert.True(stream.CanRead);
        Assert.False(stream.CanWrite);
        Assert.Throws<NotSupportedException>(() => stream.WriteByte(9));
        Assert.Throws<NotSupportedException>(() => stream.Write([9], 0, 1));
        Assert.Throws<NotSupportedException>(() => stream.SetLength(1));

        var memoryStream = Assert.IsAssignableFrom<MemoryStream>(stream);
        Assert.Throws<UnauthorizedAccessException>(() => memoryStream.GetBuffer());
        Assert.False(memoryStream.TryGetBuffer(out _));

        var read = new byte[8];
        Assert.Equal(4, stream.Read(read, 0, read.Length));
        Assert.Equal(0, stream.Read(read, 0, read.Length));
        Assert.Equal("01020304", Hex.Of(read.AsSpan(0, 4)));

        // Writing through ToArray's copy changes neither the value nor a stream opened afterwards.
        value.ToArray()[0] = 9;
        using var again = value.OpenRead();
        Assert.Equal(1, again.ReadByte());
    }

    [Fact]
    public void OpenRead_of_the_empty_value_gives_a_stream_with_no_bytes()
    {
        using var stream = default(OahuBytes).OpenRead();

        Assert.Equal(0, stream.Length);
        Assert.Equal(0, stream.Position);
        Assert.False(stream.CanWrite);
        Assert.Equal(-1, stream.ReadByte());
        Assert.False(((MemoryStream)stream).TryGetBuffer(out _));
    }

    [Fact]
    public void Each_OpenRead_is_a_new_stream_at_the_start()
    {
        var value = OahuBytes.Create([5, 6]);
        using var first = value.OpenRead();
        Assert.Equal(5, first.ReadByte());

        using var second = value.OpenRead();
        Assert.NotSame(first, second);
        Assert.Equal(5, second.ReadByte());
    }

    [Fact]
    public void Its_interfaces_have_no_member_that_changes_it()
    {
        Assert.Equal([typeof(IEquatable<OahuBytes>)], typeof(OahuBytes).GetInterfaces());
    }

    // Equality

    [Fact]
    public void Values_with_the_same_bytes_are_equal_though_they_were_created_apart()
    {
        AssertEqual(OahuBytes.Create([1, 2, 3]), OahuBytes.Create(new byte[] { 1, 2, 3 }));
        AssertEqual(OahuBytes.Create(new byte[1000]), OahuBytes.Create(new byte[1000]));
    }

    [Fact]
    public void A_value_equals_itself_and_its_copies()
    {
        var value = OahuBytes.Create([1, 2]);
        var copy = value;

        AssertEqual(value, value);
        AssertEqual(value, copy);
    }

    [Fact]
    public void Values_of_the_same_length_with_different_bytes_are_not_equal()
    {
        AssertNotEqual(OahuBytes.Create([1, 2, 3]), OahuBytes.Create([1, 2, 4]));
        AssertNotEqual(OahuBytes.Create([0]), OahuBytes.Create([0xff]));

        var large = new byte[4096];
        var other = new byte[4096];
        other[^1] = 1;
        AssertNotEqual(OahuBytes.Create(large), OahuBytes.Create(other));
    }

    [Fact]
    public void A_value_does_not_equal_its_prefix_or_a_longer_value()
    {
        AssertNotEqual(OahuBytes.Create([1, 2]), OahuBytes.Create([1, 2, 3]));
        AssertNotEqual(OahuBytes.Create([1]), default);
        AssertNotEqual(default, OahuBytes.Create([0]));
    }

    [Fact]
    public void A_value_does_not_equal_another_type_holding_the_same_bytes()
    {
        var value = OahuBytes.Create([1, 2]);

        Assert.False(value.Equals((object)new byte[] { 1, 2 }));
        Assert.False(value.Equals((object)OahuList.Create<byte>(1, 2)));
        Assert.False(value.Equals(null));
        Assert.True(value.Equals((object)OahuBytes.Create([1, 2])));
    }

    [Fact]
    public void A_record_with_a_bytes_field_compares_by_the_bytes()
    {
        var first = new Attachment("photo", OahuBytes.Create([0xff, 0xd8, 0xff]));
        var second = new Attachment("photo", OahuBytes.Create(new byte[] { 0xff, 0xd8, 0xff }));

        Assert.NotSame(first, second);
        Assert.True(first == second);
        Assert.False(first != second);
        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.True(EqualityComparer<Attachment>.Default.Equals(first, second));

        Assert.True(first != second with { Content = OahuBytes.Create([0xff, 0xd8]) });
        Assert.True(first != second with { Content = OahuBytes.Create([0xff, 0xd8, 0xfe]) });
        Assert.True(first == first with { Name = "photo" });
    }

    [Fact]
    public void An_absent_value_differs_from_an_empty_one()
    {
        OahuBytes? absent = null;
        OahuBytes? empty = OahuBytes.Empty;
        OahuBytes? alsoEmpty = default(OahuBytes);

        Assert.False(absent == empty);
        Assert.True(empty == alsoEmpty);
        Assert.True(new Holder(null) == new Holder(null));
        Assert.True(new Holder(OahuBytes.Create([1])) == new Holder(OahuBytes.Create([1])));
        Assert.False(new Holder(null) == new Holder(default(OahuBytes)));
    }

    [Fact]
    public void Equal_values_have_equal_hash_codes()
    {
        Assert.Equal(OahuBytes.Create([1, 2, 3]).GetHashCode(), OahuBytes.Create(new byte[] { 1, 2, 3 }).GetHashCode());
        Assert.Equal(OahuBytes.Empty.GetHashCode(), default(OahuBytes).GetHashCode());
        Assert.Equal(OahuBytes.Create(new byte[5000]).GetHashCode(), OahuBytes.Create(new byte[5000]).GetHashCode());
    }

    [Fact]
    public void The_hash_code_depends_on_the_bytes()
    {
        // Distinct contents give distinct hash codes almost always; a hash code that ignored the bytes would give one.
        var hashes = Enumerable.Range(0, 64).Select(i => OahuBytes.Create([(byte)i, 7]).GetHashCode()).ToHashSet();

        Assert.True(hashes.Count > 60, $"64 values of two bytes gave {hashes.Count} hash codes.");
    }

    [Fact]
    public void Values_work_as_keys_of_a_dictionary_and_a_set()
    {
        var counts = new Dictionary<OahuBytes, int> { [OahuBytes.Create([1, 2])] = 1 };
        counts[OahuBytes.Create([1, 2])]++;

        Assert.Equal(2, counts[OahuBytes.Create(new byte[] { 1, 2 })]);
        Assert.Single(new HashSet<OahuBytes> { OahuBytes.Create([1]), OahuBytes.Create(new byte[] { 1 }) });
        Assert.Equal(2, new HashSet<OahuBytes> { OahuBytes.Create([1]), OahuBytes.Create([1, 0]) }.Count);
    }

    // Text

    [Theory]
    [InlineData(0, "OahuBytes(0 bytes)")]
    [InlineData(1, "OahuBytes(1 byte)")]
    [InlineData(2, "OahuBytes(2 bytes)")]
    [InlineData(1024, "OahuBytes(1024 bytes)")]
    [InlineData(1_234_567, "OahuBytes(1234567 bytes)")]
    public void ToString_gives_the_length_in_the_invariant_culture_without_grouping(int length, string text)
    {
        var value = OahuBytes.Create(new byte[length]);
        var previous = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberGroupSeparator = ".";
        culture.NumberFormat.NegativeSign = "~";
        try
        {
            CultureInfo.CurrentCulture = culture;
            Assert.Equal(text, value.ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void ToString_never_holds_the_bytes()
    {
        var secret = OahuBytes.Create("hunter2"u8);

        Assert.Equal("OahuBytes(7 bytes)", secret.ToString());
        Assert.DoesNotContain("hunter2", secret.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("68756e74", secret.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Attachment { Name = key, Content = OahuBytes(7 bytes) }", new Attachment("key", secret).ToString());
    }

    // Allocations

    [Fact]
    public void Reading_comparing_and_hashing_allocate_nothing()
    {
        var value = OahuBytes.Create([1, 2, 3, 4]);
        var same = OahuBytes.Create([1, 2, 3, 4]);

        Assert.Equal(0, Allocations.Smallest(() => _number = value.Length + value.AsSpan()[3] + value.AsMemory().Length));
        Assert.Equal(0, Allocations.Smallest(() => _flag = value == same));
        Assert.Equal(0, Allocations.Smallest(() => _flag = value.Equals(same)));
        Assert.Equal(0, Allocations.Smallest(() => _flag = EqualityComparer<OahuBytes>.Default.Equals(value, same)));
        Assert.Equal(0, Allocations.Smallest(() => _number = value.GetHashCode()));
        Assert.Equal(0, Allocations.Smallest(() => _bytes = value));
    }

    private static void AssertEqual(OahuBytes expected, OahuBytes actual)
    {
        Assert.True(expected == actual, $"{expected} == {actual}");
        Assert.False(expected != actual, $"{expected} != {actual}");
        Assert.True(expected.Equals(actual));
        Assert.True(actual.Equals(expected));
        Assert.True(expected.Equals((object)actual));
        Assert.True(EqualityComparer<OahuBytes>.Default.Equals(expected, actual));
        Assert.Equal(expected.GetHashCode(), actual.GetHashCode());
    }

    private static void AssertNotEqual(OahuBytes expected, OahuBytes actual)
    {
        Assert.False(expected == actual, $"{expected} == {actual}");
        Assert.True(expected != actual, $"{expected} != {actual}");
        Assert.False(expected.Equals(actual));
        Assert.False(actual.Equals(expected));
        Assert.False(expected.Equals((object)actual));
        Assert.False(EqualityComparer<OahuBytes>.Default.Equals(expected, actual));
    }
}

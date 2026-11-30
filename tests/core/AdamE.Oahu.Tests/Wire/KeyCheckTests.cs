using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Wire;

// The search for a forbidden char in a row key, checked against a plain char at a time reference. The messages built
// from what it finds are checked in BatchTests.
public sealed class KeyCheckTests
{
    // The chars the short keys are made of: an ordinary char, U+0000, the first and last high and low surrogates, and
    // U+FFFD, which is not a surrogate.
    private static readonly char[] Alphabet = ['a', '\0', '\uD800', '\uDBFF', '\uDC00', '\uDFFF', '�'];

    private const int LongestShortKey = 5;

    // Keeps each found index reachable in the allocation test, so that the runtime cannot drop the call.
    private static int _sink;

    // The index of the first U+0000 or lone surrogate, found one char at a time, or -1.
    private static int Reference(string key)
    {
        for (var i = 0; i < key.Length; i++)
        {
            var c = key[i];
            if (c == '\0')
                return i;

            if (char.IsHighSurrogate(c) && i + 1 < key.Length && char.IsLowSurrogate(key[i + 1]))
            {
                i++;
                continue;
            }

            if (char.IsSurrogate(c))
                return i;
        }

        return -1;
    }

    [Fact]
    public void Every_short_key_over_the_chars_that_matter_gets_the_reference_index()
    {
        var chars = new char[LongestShortKey];
        var checkedKeys = 0;
        for (var length = 0; length <= LongestShortKey; length++)
        {
            var combinations = 1;
            for (var i = 0; i < length; i++)
                combinations *= Alphabet.Length;

            for (var n = 0; n < combinations; n++)
            {
                var rest = n;
                for (var i = 0; i < length; i++)
                {
                    chars[i] = Alphabet[rest % Alphabet.Length];
                    rest /= Alphabet.Length;
                }

                var key = new string(chars, 0, length);
                Assert.True(
                    Reference(key) == OahuWriter.FindForbiddenKeyChar(key),
                    $"The key {Describe(key)} gets {OahuWriter.FindForbiddenKeyChar(key)}, not {Reference(key)}.");
                checkedKeys++;
            }
        }

        Assert.Equal(19_608, checkedKeys);
    }

    [Theory]
    [InlineData(15, 70, 2_000)]
    [InlineData(4_000, 4_000, 30)]
    public void Random_longer_keys_get_the_reference_index(int shortest, int longest, int count)
    {
        var random = new Random(shortest);
        for (var n = 0; n < count; n++)
        {
            var key = RandomKey(random, random.Next(shortest, longest + 1), forbiddenChars: n % 3);
            Assert.True(
                Reference(key) == OahuWriter.FindForbiddenKeyChar(key),
                $"The key {Describe(key)} gets {OahuWriter.FindForbiddenKeyChar(key)}, not {Reference(key)}.");
        }
    }

    [Fact]
    public void Long_valid_keys_with_non_ASCII_text_and_surrogate_pairs_allocate_nothing()
    {
        string[] keys =
        [
            string.Concat(Enumerable.Repeat("заказ-注文-café-", 250)),
            string.Concat(Enumerable.Repeat("\U0001F600", 2_000)),
            string.Concat(Enumerable.Repeat("tasks \U0001F600 done ", 300)),
        ];

        foreach (var key in keys)
        {
            Assert.Equal(-1, OahuWriter.FindForbiddenKeyChar(key));
            Assert.Equal(0, Allocations.Smallest(() => _sink = OahuWriter.FindForbiddenKeyChar(key)));
        }
    }

    // A key of valid text in runs of ASCII, other chars outside the surrogates and surrogate pairs, with forbiddenChars
    // of its chars, at random places, then replaced by one of U+0000 and the surrogates. A replaced char can be half of
    // a pair, which leaves the other half lone.
    private static string RandomKey(Random random, int length, int forbiddenChars)
    {
        var chars = new List<char>(length + 1);
        while (chars.Count < length)
        {
            var run = random.Next(1, 12);
            var kind = random.Next(100);
            for (var i = 0; i < run && chars.Count < length; i++)
            {
                if (kind < 25)
                {
                    chars.Add((char)random.Next(0x20, 0x7F));
                }
                else if (kind < 45)
                {
                    chars.Add((char)random.Next(0x80, 0xD800));
                }
                else if (kind < 80)
                {
                    chars.Add((char)random.Next(0xD800, 0xDC00));
                    chars.Add((char)random.Next(0xDC00, 0xE000));
                }
                else
                {
                    chars.Add((char)random.Next(0xE000, 0x10000));
                }
            }
        }

        for (var i = 0; i < forbiddenChars; i++)
            chars[random.Next(chars.Count)] = Alphabet[random.Next(1, 6)];

        return new string([.. chars]);
    }

    private static string Describe(string key) =>
        string.Concat(key.Select(c => $"\\u{(int)c:X4}"));
}

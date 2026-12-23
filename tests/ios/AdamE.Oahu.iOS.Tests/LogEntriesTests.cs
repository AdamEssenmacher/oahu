using System.Text;
using System.Text.RegularExpressions;
using AdamE.Oahu.Apple;
using Xunit;

namespace AdamE.Oahu.iOS.Tests;

public sealed partial class LogEntriesTests
{
    [Fact]
    public void A_message_that_fits_is_one_entry_without_a_number()
    {
        var message = new string('a', LogEntries.MaxEntryBytes);

        Assert.Equal([message], LogEntries.Split(message));
    }

    [Fact]
    public void A_long_line_is_split_between_characters_into_numbered_entries_that_fit()
    {
        var message = new string('a', 3000);

        var entries = LogEntries.Split(message);

        Assert.Equal(4, entries.Count);
        Assert.Equal(message, Reassemble(message, entries));
    }

    [Fact]
    public void A_split_falls_at_the_end_of_a_line_where_one_fits()
    {
        var lines = Enumerable.Range(1, 60).Select(static index => "  inner " + index + ": " + new string('T', 40)).ToList();
        var message = "System.AggregateException\n" + string.Join('\n', lines);

        var entries = LogEntries.Split(message);

        Assert.True(entries.Count > 1);
        foreach (var entry in entries.SkipLast(1))
            Assert.EndsWith(new string('T', 40), entry, StringComparison.Ordinal);
        Assert.Equal(message, Reassemble(message, entries));
    }

    [Theory]
    [InlineData("é")]
    [InlineData("€")]
    [InlineData("\U0001F600")]
    [InlineData("a\U0001F600")]
    public void Multibyte_characters_are_never_split(string unit)
    {
        var builder = new StringBuilder("x");
        while (Encoding.UTF8.GetByteCount(builder.ToString()) < 3000)
            builder.Append(unit);
        var message = builder.ToString();

        var entries = LogEntries.Split(message);

        var strict = new UTF8Encoding(false, throwOnInvalidBytes: true);
        foreach (var entry in entries)
            Assert.Equal(entry, strict.GetString(strict.GetBytes(entry)));
        Assert.Equal(message, Reassemble(message, entries));
    }

    [Fact]
    public void The_number_takes_room_from_the_entry_when_the_count_has_more_digits()
    {
        var message = new string('a', 30_000);

        var entries = LogEntries.Split(message, 100);

        Assert.Equal(entries.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), Number().Match(entries[^1]).Groups[2].Value);
        Assert.Equal(message, Reassemble(message, entries, 100));
    }

    // Checks each entry's number, count and size, then puts the parts back together, with a line break where a split
    // left one out.
    private static string Reassemble(string message, List<string> entries, int maxBytes = LogEntries.MaxEntryBytes)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            Assert.True(Encoding.UTF8.GetByteCount(entry) <= maxBytes, $"Entry {index + 1} has {Encoding.UTF8.GetByteCount(entry)} bytes.");
            var match = Number().Match(entry);
            Assert.True(match.Success, "Entry " + (index + 1) + " has no number.");
            Assert.Equal((index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), match.Groups[1].Value);
            Assert.Equal(entries.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), match.Groups[2].Value);
            var part = entry[match.Length..];
            Assert.NotEmpty(part);
            if (builder.Length > 0 && message[builder.Length] == '\n')
                builder.Append('\n');
            builder.Append(part);
        }

        return builder.ToString();
    }

    [GeneratedRegex(@"^(\d+)/(\d+) ")]
    private static partial Regex Number();
}

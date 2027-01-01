using System.Globalization;
using System.Text;

namespace AdamE.Oahu.Apple;

/// <summary>Splits a message into entries that the unified log keeps whole.</summary>
/// <remarks>
/// The unified log cuts the text of one entry after about 1,015 UTF-8 bytes and marks the cut with <c>&lt;…&gt;</c>, as
/// measured on an iOS 27.2 simulator through <c>CoreFoundation.OSLog</c>. A longer message is written as
/// several entries, each starting with its number and the count, such as <c>1/3 </c>, so a reader of Console sees
/// which entries belong together and that none is missing. A split falls at the end of a line when one fits, and the
/// line break there is left out; otherwise between two characters, never inside a surrogate pair, so never inside a
/// UTF-8 sequence.
/// </remarks>
internal static class LogEntries
{
    /// <summary>The most UTF-8 bytes in one entry, the number included, with room to spare under the log's cut.</summary>
    internal const int MaxEntryBytes = 1000;

    internal static List<string> Split(string message, int maxEntryBytes = MaxEntryBytes)
    {
        if (Encoding.UTF8.GetByteCount(message) <= maxEntryBytes)
            return [message];

        // The number before each part takes room from it, so the count is found by trying: a count with more digits
        // leaves less room in each part, which may take more parts.
        for (var assumed = 2; ; assumed *= 10)
        {
            var digits = assumed.ToString(CultureInfo.InvariantCulture).Length;
            var parts = Parts(message, maxEntryBytes - (2 * digits) - 2);
            if (parts.Count.ToString(CultureInfo.InvariantCulture).Length <= digits)
            {
                var count = parts.Count.ToString(CultureInfo.InvariantCulture);
                for (var i = 0; i < parts.Count; i++)
                    parts[i] = (i + 1).ToString(CultureInfo.InvariantCulture) + "/" + count + " " + parts[i];
                return parts;
            }
        }
    }

    private static List<string> Parts(string message, int budget)
    {
        if (budget < 4)
            throw new ArgumentOutOfRangeException(nameof(budget), budget, "An entry must hold at least one character.");

        var parts = new List<string>();
        var start = 0;
        while (start < message.Length)
        {
            // The longest run of whole characters from start that fits.
            var end = start;
            var bytes = 0;
            while (end < message.Length)
            {
                var width = char.IsHighSurrogate(message[end]) && end + 1 < message.Length && char.IsLowSurrogate(message[end + 1]) ? 2 : 1;
                var size = Encoding.UTF8.GetByteCount(message.AsSpan(end, width));
                if (bytes + size > budget)
                    break;
                bytes += size;
                end += width;
            }

            if (end == message.Length)
            {
                parts.Add(message[start..]);
                break;
            }

            // The last line break that ends a nonempty part, the one just past the run included.
            var lineEnd = message.LastIndexOf('\n', end, end - start);
            if (lineEnd > start)
            {
                parts.Add(message[start..lineEnd]);
                start = lineEnd + 1;
            }
            else
            {
                parts.Add(message[start..end]);
                start = end;
            }
        }

        return parts;
    }
}

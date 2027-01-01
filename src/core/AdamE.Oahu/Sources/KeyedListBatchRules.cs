using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace AdamE.Oahu;

// The rules an operation of a keyed list's batch keeps where it applies, as IOahuKeyedList<T> and ListOp<T> give them,
// and the rule a row key keeps, as IOahuKeyed gives it.
//
// This file is compiled into three assemblies: the core, AdamE.Oahu, where KeyedListSource<T> checks each batch it is
// given and OahuWriter checks each row key it writes, the testing package, AdamE.Oahu.Testing, which links it, for
// the conformance check of a keyed list that is not Oahu's own, and the Terminal.Gui host, AdamE.Oahu.TerminalGui,
// which links it to check a batch before it changes the rows a list view shows. So all apply the same rules, with the
// same words, without one seeing another's internals and without any of it becoming public. The type is internal in
// each assembly, and the file uses nothing but public core types and the framework.
internal static class KeyedListBatchRules
{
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

    // Applies the operation to the rows and their keys when it is valid where it applies, and returns null; otherwise
    // returns what is wrong with it, and changes nothing.
    internal static string? Apply<T>(
        ListOp<T>? operation, ImmutableList<T>.Builder rows, ImmutableHashSet<string>.Builder rowKeys)
        where T : IOahuKeyed
    {
        switch (operation)
        {
            case ListOp<T>.Insert(var index, var row):
                if (IndexFault(index, rows.Count + 1) is { } badInsert)
                    return badInsert;
                if (row is null)
                    return "its row is null";
                var key = row.Key;
                if (KeyFault(key) is { } badKey)
                    return badKey;
                if (!rowKeys.Add(key))
                    return $"the row at index {IndexOfKey(rows, key)} already has the key of the row it inserts";

                rows.Insert(index, row);
                break;

            case ListOp<T>.Remove(var index):
                if (IndexFault(index, rows.Count) is { } badRemove)
                    return badRemove;
                rowKeys.Remove(rows[index].Key);
                rows.RemoveAt(index);
                break;

            case ListOp<T>.Move(var from, var to):
                if ((IndexFault(from, rows.Count) ?? IndexFault(to, rows.Count)) is { } badMove)
                    return badMove;
                var moved = rows[from];
                rows.RemoveAt(from);
                rows.Insert(to, moved);
                break;

            case ListOp<T>.Replace(var index, var row):
                if (IndexFault(index, rows.Count) is { } badReplace)
                    return badReplace;
                if (row is null)
                    return "its row is null";
                if (!string.Equals(row.Key, rows[index].Key, StringComparison.Ordinal))
                    return "a replace keeps the key of the row it replaces";
                rows[index] = row;
                break;

            case ListOp<T>.Clear:
                rows.Clear();
                rowKeys.Clear();
                break;

            case null:
                return "it is null";
        }

        return null;
    }

    // A method of its own, so that the search's closure is made only for a batch that is not valid.
    private static int IndexOfKey<T>(ImmutableList<T>.Builder rows, string key)
        where T : IOahuKeyed =>
        rows.FindIndex(row => string.Equals(row.Key, key, StringComparison.Ordinal));

    private static string? IndexFault(int index, int count)
    {
        if ((uint)index < (uint)count)
            return null;

        // With the invariant culture, as every message of Oahu's is: a negative index is otherwise written with the
        // sign of the thread's culture, which is the app's.
        var culture = CultureInfo.InvariantCulture;
        return count == 0
            ? string.Create(culture, $"the index is {index}, and the list has no rows")
            : string.Create(culture, $"the index {index} is not from 0 to {count - 1}");
    }

    // The rule the writer keeps for a row key, checked here so that the mistake is reported where it is made: what is
    // wrong with the key, or null.
    internal static string? KeyFault(string? key)
    {
        if (key is null)
            return "the row's key is null";

        var index = FindForbiddenKeyChar(key);
        return index < 0
            ? null
            : $"the row's key \"{PrintableKey(key, index)}\" has U+0000 or a lone surrogate at index {index}";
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
            builder.Append('…');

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
            builder.Append('…');

        return builder.ToString();
    }
}

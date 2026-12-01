namespace AdamE.Oahu;

/// <summary>The operations that turn one list of keyed rows into another, matching rows by key.</summary>
internal static class KeyedListDiff
{
    // The operations from old to next, in the order they apply: a remove of each row whose key is not in next, then a
    // move of each kept row that changed places, then an insert of each new row, then a replace of each kept row whose
    // value differs. A row whose key stays is never removed and inserted again. With no key in common it is a clear, if
    // old has rows, and the inserts. Both lists have unique keys, and nextKeys holds those of next.
    internal static List<ListOp<T>> Between<T>(IReadOnlyCollection<T> old, List<T> next, HashSet<string> nextKeys)
        where T : IOahuKeyed
    {
        var operations = new List<ListOp<T>>();

        // The kept rows, in the order they have now, and where each row to remove is.
        var kept = new List<string>();
        var keptRows = new Dictionary<string, T>(StringComparer.Ordinal);
        var removed = new List<int>();
        var index = 0;
        foreach (var row in old)
        {
            if (nextKeys.Contains(row.Key))
            {
                kept.Add(row.Key);
                keptRows.Add(row.Key, row);
            }
            else
            {
                removed.Add(index);
            }

            index++;
        }

        if (kept.Count == 0)
        {
            if (old.Count > 0)
                operations.Add(new ListOp<T>.Clear());
            for (var i = 0; i < next.Count; i++)
                operations.Add(new ListOp<T>.Insert(i, next[i]));
            return operations;
        }

        // From the end, so that each remove leaves the indexes before it as they were.
        for (var i = removed.Count - 1; i >= 0; i--)
            operations.Add(new ListOp<T>.Remove(removed[i]));

        AddMoves(kept, next, keptRows, operations);

        // The kept rows are in order now, so each new row goes in at its final index, front to back.
        for (var i = 0; i < next.Count; i++)
        {
            if (!keptRows.ContainsKey(next[i].Key))
                operations.Add(new ListOp<T>.Insert(i, next[i]));
        }

        var comparer = EqualityComparer<T>.Default;
        for (var i = 0; i < next.Count; i++)
        {
            if (keptRows.TryGetValue(next[i].Key, out var before) && !comparer.Equals(before, next[i]))
                operations.Add(new ListOp<T>.Replace(i, next[i]));
        }

        return operations;
    }

    // Adds the moves that put the kept rows, now in the order of kept, in the order they have in next. The longest run
    // of rows already in that order stays, and every other row moves once, to just after the row that comes before it
    // in next. Rows are taken in the order of next, so the row before a moved one is already where it will stay, and
    // nothing comes between the two afterwards.
    private static void AddMoves<T>(
        List<string> kept, List<T> next, Dictionary<string, T> keptRows, List<ListOp<T>> operations)
        where T : IOahuKeyed
    {
        var target = new List<string>(kept.Count);
        var place = new Dictionary<string, int>(kept.Count, StringComparer.Ordinal);
        foreach (var row in next)
        {
            if (keptRows.ContainsKey(row.Key))
            {
                place.Add(row.Key, target.Count);
                target.Add(row.Key);
            }
        }

        var places = new int[kept.Count];
        for (var i = 0; i < kept.Count; i++)
            places[i] = place[kept[i]];

        var stays = LongestIncreasing(places);
        var staying = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < kept.Count; i++)
        {
            if (stays[i])
                staying.Add(kept[i]);
        }

        if (staying.Count == kept.Count)
            return;

        // The search for each index reads the working list, which is simple and slow for a long list with many moves.
        var working = new List<string>(kept);
        for (var i = 0; i < target.Count; i++)
        {
            var key = target[i];
            if (staying.Contains(key))
                continue;

            var from = working.IndexOf(key);
            working.RemoveAt(from);
            var to = i == 0 ? 0 : working.IndexOf(target[i - 1]) + 1;
            working.Insert(to, key);
            if (from != to)
                operations.Add(new ListOp<T>.Move(from, to));
        }
    }

    // Marks the members of a longest increasing subsequence of values, by patience sorting.
    private static bool[] LongestIncreasing(int[] values)
    {
        // tails[k] is the index of the smallest value that ends an increasing subsequence of length k + 1.
        var tails = new int[values.Length];
        var previous = new int[values.Length];
        var length = 0;
        for (var i = 0; i < values.Length; i++)
        {
            var low = 0;
            var high = length;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (values[tails[middle]] < values[i])
                    low = middle + 1;
                else
                    high = middle;
            }

            previous[i] = low > 0 ? tails[low - 1] : -1;
            tails[low] = i;
            if (low == length)
                length++;
        }

        var marks = new bool[values.Length];
        for (var i = length > 0 ? tails[length - 1] : -1; i >= 0; i = previous[i])
            marks[i] = true;
        return marks;
    }
}

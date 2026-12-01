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
        var place = new Dictionary<string, int>(kept.Count, StringComparer.Ordinal);
        foreach (var row in next)
        {
            if (keptRows.ContainsKey(row.Key))
                place.Add(row.Key, place.Count);
        }

        var places = new int[kept.Count];
        var originals = new int[kept.Count];
        var inOrder = true;
        for (var old = 0; old < kept.Count; old++)
        {
            var target = place[kept[old]];
            places[old] = target;
            originals[target] = old;
            inOrder &= target == old;
        }

        if (inOrder)
            return;

        var stays = LongestIncreasing(places);
        var positions = new MovePositions(kept.Count);
        var anchor = -1;
        foreach (var old in originals)
        {
            if (stays[old])
            {
                anchor = old;
                continue;
            }

            var (from, to) = positions.MoveAfter(old, anchor);
            if (from != to)
                operations.Add(new ListOp<T>.Move(from, to));
        }
    }

    // Bucket zero holds moves to the front. Each original row has one more bucket, initially holding just that row.
    // Moving a row takes it from its original bucket and appends it to the last staying row's bucket. As we visit
    // rows in target order, all earlier moves after that anchor are already there, in their final relative order.
    private sealed class MovePositions(int count)
    {
        // A Fenwick tree of changes to bucket sizes. Prefix sums give current indexes in logarithmic time.
        private readonly int[] _changes = new int[count + 1];

        public (int From, int To) MoveAfter(int original, int anchor)
        {
            var from = Before(original);
            Adjust(original + 1, -1);
            var to = Before(anchor + 1);
            Adjust(anchor + 1, 1);
            return (from, to);
        }

        // Initially there are 'original' rows before this row. Include changes up to and including bucket 'original'.
        private int Before(int original)
        {
            var position = original;
            for (var bucket = original; bucket >= 0; bucket = (bucket & (bucket + 1)) - 1)
                position += _changes[bucket];
            return position;
        }

        private void Adjust(int bucket, int delta)
        {
            for (; bucket < _changes.Length; bucket |= bucket + 1)
                _changes[bucket] += delta;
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

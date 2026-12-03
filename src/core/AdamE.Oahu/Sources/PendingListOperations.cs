using System.Collections;
using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace AdamE.Oahu;

// A keyed-list source appends operations during delivery and can discard a prefix from inside a callback.
// A batch shares fully covered arrays and copies partial pages so it holds only the operations it delivers.
internal sealed class PendingListOperations<T>
{
    private const int PageSize = 256;
    private readonly List<T[]> _pages = [];
    private int _firstOffset;
    private int _lastEnd;

    // Overlapping batches can share the directory of full pages between their two boundary pages.
    private T[][] _middlePages = [];
    private int _middleStart;

    internal int Count => _pages.Count == 0 ? 0 : (int)((_pages.Count - 1L) * PageSize + _lastEnd - _firstOffset);

    internal void AddRange(ImmutableArray<T> operations)
    {
        // All pending operations may be owed to one observer as a single IReadOnlyList.
        if (operations.Length > int.MaxValue - Count)
            throw new OverflowException("The pending keyed-list operations exceed the maximum batch length.");

        // The incoming ImmutableArray can wrap caller-owned storage. Each pending page owns its array.
        var remaining = operations.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (_pages.Count == 0 || _lastEnd == PageSize)
            {
                _pages.Add(new T[Math.Min(PageSize, remaining.Length)]);
                _lastEnd = 0;
            }

            var length = Math.Min(PageSize - _lastEnd, remaining.Length);
            var page = _pages[^1];
            if (_lastEnd + length > page.Length)
            {
                var capacity = Math.Min(PageSize, Math.Max(2 * page.Length, _lastEnd + length));
                Array.Resize(ref page, capacity);
                _pages[^1] = page;
            }

            remaining[..length].CopyTo(page.AsSpan(_lastEnd));
            remaining = remaining[length..];
            _lastEnd += length;
        }
    }

    internal IReadOnlyList<T> GetBatch(int start, int count)
    {
        var offset = (uint)start + (uint)_firstOffset;
        var firstPage = (int)(offset / PageSize);
        var end = offset + (uint)count - 1;
        var lastPage = (int)(end / PageSize);
        var firstOffset = (int)(offset % PageSize);
        if (firstPage == lastPage)
            return ImmutableCollectionsMarshal.AsImmutableArray(SlicePage(_pages[firstPage], firstOffset, count));

        var first = SlicePage(_pages[firstPage], firstOffset, PageSize - firstOffset);
        var last = SlicePage(_pages[lastPage], 0, (int)(end % PageSize) + 1);
        var middleCount = lastPage - firstPage - 1;
        if (_middleStart != firstPage + 1 || _middlePages.Length != middleCount)
        {
            _middleStart = firstPage + 1;
            _middlePages = CollectionsMarshal.AsSpan(_pages).Slice(_middleStart, middleCount).ToArray();
        }

        return new Batch(first, _middlePages, last, count);
    }

    // A later append can fill spare capacity with rows outside this batch.
    private static T[] SlicePage(T[] page, int start, int count) =>
        start == 0 && count == page.Length ? page : page.AsSpan(start, count).ToArray();

    internal void RemoveFirst(int count)
    {
        if (count == Count)
        {
            Clear();
            return;
        }

        var offset = (uint)_firstOffset + (uint)count;
        _firstOffset = (int)(offset % PageSize);
        var pages = (int)(offset / PageSize);
        if (pages > 0)
        {
            _pages.RemoveRange(0, pages);
            _middlePages = [];
        }

        if (_firstOffset > 0)
        {
            // A delivered batch may still share this page. Keep the live slots at their offsets in a fresh array.
            var page = _pages[0];
            var retained = new T[page.Length];
            page.AsSpan(_firstOffset).CopyTo(retained.AsSpan(_firstOffset));
            _pages[0] = retained;
        }
    }

    internal void Clear()
    {
        _pages.Clear();
        _middlePages = [];
        _firstOffset = 0;
        _lastEnd = 0;
    }

    // IList also lets LINQ use the indexer for Last and ElementAt.
    private sealed class Batch(T[] first, T[][] middle, T[] last, int count) : IReadOnlyList<T>, IList<T>
    {
        public int Count => count;

        public T this[int index]
        {
            get
            {
                if (index < 0 || index >= Count)
                    throw new ArgumentOutOfRangeException(nameof(index), index, "The index is outside the batch.");
                if (index < first.Length)
                    return first[index];

                var offset = (uint)(index - first.Length);
                var pageIndex = offset / PageSize;
                var page = pageIndex < middle.Length ? middle[pageIndex] : last;
                return page[offset % PageSize];
            }
        }

        public IEnumerator<T> GetEnumerator()
        {
            foreach (var operation in first)
                yield return operation;

            foreach (var page in middle)
                foreach (var operation in page)
                    yield return operation;

            foreach (var operation in last)
                yield return operation;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        T IList<T>.this[int index]
        {
            get => this[index];
            set => throw new NotSupportedException();
        }

        // Let LINQ and List<T> materialize the batch with one allocation for its elements.
        void ICollection<T>.CopyTo(T[] array, int arrayIndex)
        {
            ArgumentNullException.ThrowIfNull(array);
            ArgumentOutOfRangeException.ThrowIfNegative(arrayIndex);
            if (Count > array.Length - arrayIndex)
                throw new ArgumentException("The destination array is too small for the batch.", nameof(array));

            first.CopyTo(array, arrayIndex);
            arrayIndex += first.Length;
            foreach (var page in middle)
            {
                page.CopyTo(array, arrayIndex);
                arrayIndex += page.Length;
            }

            last.CopyTo(array, arrayIndex);
        }

        bool ICollection<T>.Contains(T item) => IndexOf(item) >= 0;

        public int IndexOf(T item)
        {
            var index = Array.IndexOf(first, item);
            if (index >= 0)
                return index;

            var offset = first.Length;
            foreach (var page in middle)
            {
                index = Array.IndexOf(page, item);
                if (index >= 0)
                    return offset + index;
                offset += page.Length;
            }

            index = Array.IndexOf(last, item);
            return index >= 0 ? offset + index : -1;
        }

        bool ICollection<T>.IsReadOnly => true;
        void ICollection<T>.Add(T item) => throw new NotSupportedException();
        void ICollection<T>.Clear() => throw new NotSupportedException();
        bool ICollection<T>.Remove(T item) => throw new NotSupportedException();
        void IList<T>.Insert(int index, T item) => throw new NotSupportedException();
        void IList<T>.RemoveAt(int index) => throw new NotSupportedException();
    }
}

using System.Collections;
using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace AdamE.Oahu;

// A keyed-list source appends operations during delivery and can discard a prefix from inside a callback.
// A published slot is never overwritten. A batch holds just the pages its range touches and its own bounds.
internal sealed class PendingListOperations<T>
{
    private const int PageSize = 256;
    private readonly List<T[]> _pages = [];
    private int _firstOffset;
    private int _lastEnd;

    // Several overlapping batches can use the same page references even when their operation counts differ.
    private T[][]? _batchPages;
    private int _firstBatchPage;

    internal int Count => _pages.Count == 0 ? 0 : (int)((_pages.Count - 1L) * PageSize + _lastEnd - _firstOffset);

    internal void AddRange(ImmutableArray<T> operations)
    {
        // All pending operations may be owed to one observer as a single IReadOnlyList.
        if (operations.Length > int.MaxValue - Count)
            throw new OverflowException("The pending keyed-list operations exceed the maximum batch length.");

        // A small first batch already owns a correctly sized array. Any append to it must grow into a new array.
        if (_pages.Count == 0 && operations.Length <= PageSize)
        {
            _pages.Add(ImmutableCollectionsMarshal.AsArray(operations)!);
            _lastEnd = operations.Length;
            return;
        }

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
                _batchPages = null;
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
        var lastPage = (int)((offset + (uint)count - 1) / PageSize);
        var firstOffset = (int)(offset % PageSize);
        if (firstOffset == 0 && count == _pages[firstPage].Length)
            return ImmutableCollectionsMarshal.AsImmutableArray(_pages[firstPage]);

        var pageCount = lastPage - firstPage + 1;
        if (_batchPages is null || _firstBatchPage != firstPage || _batchPages.Length != pageCount)
        {
            _batchPages = CollectionsMarshal.AsSpan(_pages).Slice(firstPage, pageCount).ToArray();
            _firstBatchPage = firstPage;
        }

        return new Batch(_batchPages, firstOffset, count);
    }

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
            _batchPages = null;
        }
    }

    internal void Clear()
    {
        _pages.Clear();
        _batchPages = null;
        _firstOffset = 0;
        _lastEnd = 0;
    }

    private sealed class Batch(T[][] pages, int firstOffset, int count) : IReadOnlyList<T>
    {
        public int Count => count;

        public T this[int index]
        {
            get
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Count, nameof(index));
                var offset = (uint)firstOffset + (uint)index;
                return pages[offset / PageSize][offset % PageSize];
            }
        }

        public IEnumerator<T> GetEnumerator()
        {
            for (var i = 0; i < Count; i++)
                yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

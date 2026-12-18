using System.Globalization;

namespace SeamBench;

/// <summary>
/// What the managed side allocated and collected between a block's start and its end. The native driver adds its
/// own side's figures to these.
/// </summary>
internal sealed class BenchMemory
{
    private long _allocated;
    private int _collections, _generation1, _generation2;
    private TimeSpan _paused;

    public void Start()
    {
        _collections = GC.CollectionCount(0);
        _generation1 = GC.CollectionCount(1);
        _generation2 = GC.CollectionCount(2);
        _paused = GC.GetTotalPauseDuration();
        // Read last, so that nothing this method allocates is counted.
        _allocated = GC.GetTotalAllocatedBytes(precise: true);
    }

    /// <summary>
    /// The block's figures, each a name and a value, with a semicolon between one and the next. A collection of a
    /// generation is also one of every younger generation, so the first count is every collection.
    /// </summary>
    public string End()
    {
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - _allocated;
        var paused = GC.GetTotalPauseDuration() - _paused;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"csAllocatedBytes={allocated};csCollections={GC.CollectionCount(0) - _collections};" +
            $"csGeneration1={GC.CollectionCount(1) - _generation1};csGeneration2={GC.CollectionCount(2) - _generation2};" +
            $"csPausedNs={paused.Ticks * 100};csHeapBytes={GC.GetTotalMemory(forceFullCollection: false)}");
    }
}

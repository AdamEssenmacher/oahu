using AdamE.Oahu.Testing;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

[OahuContract]
internal interface IZeroByteViewModel
{
    void TakeLeaf(EmptyLeaf value);

    void TakeGroup(EmptyGroup value);
}

internal sealed record EmptyLeaf;
internal sealed record EmptyQuad(EmptyLeaf A, EmptyLeaf B, EmptyLeaf C, EmptyLeaf D);
internal sealed record EmptyPart(EmptyQuad A, EmptyQuad B, EmptyQuad C, EmptyQuad D);
internal sealed record EmptyBlock(EmptyPart A, EmptyPart B, EmptyPart C, EmptyPart D);
internal sealed record EmptyGroup(EmptyBlock A, EmptyBlock B, EmptyBlock C);

public sealed class ZeroByteRecordTests
{
    [Fact]
    public void An_empty_argument_constructs_its_value_within_the_budget()
    {
        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(IZeroByteViewModel));
        var exporter = new ZeroByteViewModelExporter((IZeroByteViewModel)viewModel);
        long allocated = 0;
        loop.Run(() =>
        {
            exporter.Connect(new RecordingSink());
            exporter.Run(0, []);
            exporter.Run(1, []);

            var before = GC.GetAllocatedBytesForCurrentThread();
            exporter.Run(1, []);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        });

        Assert.Empty(loop.TakeFailures());
        var leaf = new EmptyLeaf();
        var quad = new EmptyQuad(leaf, leaf, leaf, leaf);
        var part = new EmptyPart(quad, quad, quad, quad);
        var block = new EmptyBlock(part, part, part, part);
        var group = new EmptyGroup(block, block, block);
        Assert.Equal([("TakeLeaf", (object?)leaf), ("TakeGroup", group), ("TakeGroup", group)], standIn.Calls);

        // The root and its 3 blocks, 12 parts, 48 quads and 192 leaves reach the 256-construction limit.
        // Allow 32 KiB for the record objects and dispatch overhead on the warmed call.
        Assert.InRange(allocated, 0, 32 * 1024);
        loop.Finish();
    }
}

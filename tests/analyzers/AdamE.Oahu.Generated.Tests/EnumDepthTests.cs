using AdamE.Oahu.Testing;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// An enum is an index and no nested value: a record at the deepest level the format allows can hold one, written and
/// read.
/// </summary>
public sealed class EnumDepthTests
{
    // The largest nesting depth of the format: each record of the chain is one level.
    private const int Deepest = 64;

    [Fact]
    public void An_enum_in_a_record_at_the_deepest_level_is_written_and_read()
    {
        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(IDepthsViewModel));
        var exporter = new DepthsViewModelExporter((IDepthsViewModel)viewModel);
        var sink = new RecordingSink();
        var source = (EventSource<Depth>)standIn.Stream(typeof(IDepthsViewModel).GetProperty(nameof(IDepthsViewModel.Sent))!);
        var chain = Chain(Deepest);
        loop.Run(() =>
        {
            exporter.Connect(sink);
            exporter.Subscribe(0);
        });

        loop.Run(() => source.Publish(chain));
        var bytes = Assert.Single(sink.Messages).Bytes;
        loop.Run(() => exporter.Run(0, bytes));

        var (_, read) = Assert.Single(standIn.Calls);
        Assert.Equal(chain, read);
        loop.Finish();
    }

    [Fact]
    public void The_chain_is_as_deep_as_the_format_allows()
    {
        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(IDepthsViewModel));
        var exporter = new DepthsViewModelExporter((IDepthsViewModel)viewModel);
        var sink = new RecordingSink();
        var source = (EventSource<Depth>)standIn.Stream(typeof(IDepthsViewModel).GetProperty(nameof(IDepthsViewModel.Sent))!);
        loop.Run(() =>
        {
            exporter.Connect(sink);
            exporter.Subscribe(0);
        });

        var refused = Assert.Throws<OahuFaultException>(() => loop.Run(() => source.Publish(Chain(Deepest + 1))));

        Assert.EndsWith("is at nesting depth 65, deeper than the largest nesting depth, 64.", refused.InnerException!.Message, StringComparison.Ordinal);
        Assert.Empty(sink.Messages);
    }

    private static Depth Chain(int levels)
    {
        Depth? chain = null;
        for (var level = levels; level > 0; level--)
            chain = new Depth(level % 2 == 0 ? Grade.Low : Grade.High, chain);

        return chain!;
    }
}

[OahuContract]
internal interface IDepthsViewModel
{
    IOahuEvents<Depth> Sent { get; }

    void Take(Depth value);
}

internal enum Grade
{
    Low,
    High,
}

internal sealed record Depth(Grade Grade, Depth? Next);

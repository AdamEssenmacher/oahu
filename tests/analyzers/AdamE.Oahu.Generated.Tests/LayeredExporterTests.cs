using AdamE.Oahu.Testing;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// A generated method that reads a union builds every case in one method, and one that holds itself calls itself once
/// for each level. So the stack a value needs is the widest method's frame times the deepest nesting the format
/// allows, and this shows that it fits a small stack.
/// </summary>
public sealed class LayeredExporterTests
{
    // A quarter of the smallest stack a platform gives a thread an app runs code on.
    private const int SmallStack = 128 * 1024;

    // Each level is a union and the record struct in it, one level further. A union at depth 63 puts its struct at 64.
    private const int Levels = 63;

    [Fact]
    public void A_wide_union_nested_to_the_format_s_limit_is_written_and_read_on_a_small_stack()
    {
        Exception? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    WriteAndRead();
                }
                catch (Exception caught)
                {
                    failure = caught;
                }
            },
            SmallStack);

        thread.Start();
        thread.Join();

        Assert.Null(failure);
    }

    [Fact]
    public void One_level_more_than_the_limit_is_refused_and_rejected()
    {
        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(ILayeredViewModel));
        var exporter = new LayeredViewModelExporter((ILayeredViewModel)viewModel);
        var sink = new RecordingSink();
        var source = (EventSource<Layered>)standIn.Stream(typeof(ILayeredViewModel).GetProperty(nameof(ILayeredViewModel.Sent))!);
        loop.Run(() =>
        {
            exporter.Connect(sink);
            exporter.Subscribe(0);
        });

        var refused = Assert.Throws<OahuFaultException>(() => loop.Run(() => source.Publish(Chain(Levels + 1))));

        Assert.EndsWith("is at nesting depth 65, deeper than the largest nesting depth, 64.", refused.InnerException!.Message, StringComparison.Ordinal);
        Assert.Empty(sink.Messages);
    }

    private static void WriteAndRead()
    {
        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(ILayeredViewModel));
        var exporter = new LayeredViewModelExporter((ILayeredViewModel)viewModel);
        var sink = new RecordingSink();
        var source = (EventSource<Layered>)standIn.Stream(typeof(ILayeredViewModel).GetProperty(nameof(ILayeredViewModel.Sent))!);
        var chain = Chain(Levels);

        loop.Run(() =>
        {
            exporter.Connect(sink);
            exporter.Subscribe(0);
        });
        loop.Run(() => source.Publish(chain));
        var bytes = Assert.Single(sink.Messages).Bytes;
        loop.Run(() => exporter.Run(0, bytes));

        var (_, read) = Assert.Single(standIn.Calls);
        Assert.True(chain.Equals(read));
        loop.Finish();
    }

    // A chain of unions, each of the last and widest case but the innermost, which has nothing after it.
    private static Layered Chain(int levels)
    {
        Layered? chain = null;
        for (var level = levels; level > 0; level--)
        {
            chain = new Layered.Layer19(
                "level " + level, level, level / 4.0, DateTimeOffset.UnixEpoch.AddDays(level), new OahuColor(1, 2, 3), [level, -level], new Corner(1, 2, 3.5, 4.5), chain);
        }

        return chain!;
    }
}

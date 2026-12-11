using System.Runtime.CompilerServices;
using AdamE.Oahu.Testing;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// Stack use of generated readers at the wire format's nesting limit for wide union cases and inline record fields.
/// </summary>
public sealed class LayeredExporterTests
{
    // A quarter of the smallest stack a platform gives a thread an app runs code on.
    private const int SmallStack = 128 * 1024;

    // The innermost layer is at depth 63. Its inline field is at depth 64.
    private const int Levels = 63;

    [ThreadStatic]
    private static nint s_start;

    [ThreadStatic]
    private static long s_maximum;

    [Fact]
    public void A_wide_union_nested_to_the_format_s_limit_is_written_and_read_on_a_small_stack() =>
        OnThread(SmallStack, WriteAndRead);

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

    // Sample on the decoding thread, while the enclosing records are still active. Only the numerical distance
    // between samples is used. Neither address is ever dereferenced.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe nint StackPosition()
    {
        byte marker;
        return (nint)(&marker);
    }

    internal static void SampleReaderStack()
    {
        if (s_start != 0)
            s_maximum = Math.Max(s_maximum, Math.Abs((long)(StackPosition() - s_start)));
    }

    [Fact]
    public void Wide_record_fields_fit_the_stack_budget_at_the_depth_limit() =>
        // A regression should exceed the measured budget safely and report an assertion failure.
        OnThread(8 * 1024 * 1024, ReadWideLayers);

    private static void OnThread(int stackSize, ThreadStart test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception caught)
            {
                failure = caught;
            }
        }, stackSize);

        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    private static void ReadWideLayers()
    {
        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(IWideRecordViewModel));
        var exporter = new WideRecordViewModelExporter((IWideRecordViewModel)viewModel);
        loop.Run(() => exporter.Connect(new RecordingSink()));

        // Each layer contains one more level for its wide field and its empty marker. Encode iteratively to
        // measure only the generated reader, and to present the reader with the over-limit value as well.
        var writer = new OahuWriter();
        WideLayer? expected = null;
        for (var i = 0; i < Levels; i++)
        {
            writer.WriteInt(i);
            writer.WritePresence(i + 1 < Levels);
            expected = new WideLayer(new WideField(Levels - i - 1), new StackMarker(), expected);
        }

        var bytes = writer.GetCompletedSpan().ToArray();
        loop.Run(() => AssertReaderStackBudget(() => exporter.Run(0, bytes)));
        Assert.Equal(expected, Assert.IsType<WideLayer>(Assert.Single(standIn.Calls).Value));

        // One more layer puts its inline field at depth 65. The reader rejects it before decoding the field.
        bytes[^1] = 1;
        var fault = Assert.Throws<OahuFaultException>(() => loop.Run(() => exporter.Run(0, bytes)));
        var memberFault = Assert.IsType<OahuFaultException>(fault.InnerException);
        var format = Assert.IsType<OahuFormatException>(memberFault.InnerException);
        Assert.Equal(bytes.Length, format.Offset);
        Assert.Contains("nesting depth 65", format.Message, StringComparison.Ordinal);
        Assert.Single(standIn.Calls);
    }

    [Fact]
    public void Wide_case_fields_of_a_union_that_contains_itself_fit_the_stack_budget_at_the_depth_limit() =>
        OnThread(8 * 1024 * 1024, ReadWideCases);

    private static void ReadWideCases()
    {
        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(IWideCaseViewModel));
        var exporter = new WideCaseViewModelExporter((IWideCaseViewModel)viewModel);
        loop.Run(() => exporter.Connect(new RecordingSink()));

        // Each node's wide field is one level below the node. End, at depth 64, samples the stack.
        const int nodes = OahuFormat.MaxNestingDepth - 1;
        var writer = new OahuWriter();
        for (var i = 0; i < nodes; i++)
        {
            writer.WriteIndex(0, 2);
            writer.WriteInt(i);
        }
        writer.WriteIndex(1, 2);

        WideTree expected = new WideTree.End();
        for (var i = nodes - 1; i >= 0; i--)
            expected = new WideTree.Node(new WideField(i), expected);

        var bytes = writer.GetCompletedSpan().ToArray();
        loop.Run(() => AssertReaderStackBudget(() => exporter.Run(0, bytes)));
        Assert.Equal(expected, Assert.IsType<WideTree>(Assert.Single(standIn.Calls).Value, exactMatch: false));
    }

    [Fact]
    public void A_wide_record_that_does_not_contain_itself_fits_the_stack_budget_inside_one_that_does() =>
        OnThread(8 * 1024 * 1024, ReadHeldLayers);

    private static void ReadHeldLayers()
    {
        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(IWideHolderViewModel));
        var exporter = new WideHolderViewModelExporter((IWideHolderViewModel)viewModel);
        loop.Run(() => exporter.Connect(new RecordingSink()));

        // A layer's holder is one level below it and the holder's wide field one more, at depth 64 in the last layer.
        // Each holder's marker samples the stack while the holder's fields are read.
        const int layers = OahuFormat.MaxNestingDepth - 2;
        var writer = new OahuWriter();
        HeldLayer? expected = null;
        for (var i = 0; i < layers; i++)
        {
            writer.WriteInt(i);
            writer.WritePresence(i + 1 < layers);
            expected = new HeldLayer(new WideHolder(new WideField(layers - i - 1), new StackMarker()), expected);
        }

        var bytes = writer.GetCompletedSpan().ToArray();
        loop.Run(() => AssertReaderStackBudget(() => exporter.Run(0, bytes)));
        Assert.Equal(expected, Assert.IsType<HeldLayer>(Assert.Single(standIn.Calls).Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Wide_list_items_fit_the_stack_budget_at_the_depth_limit(bool nullable) =>
        OnThread(8 * 1024 * 1024, () => ReadWideList(nullable));

    private static void ReadWideList(bool nullable)
    {
        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(IWideListViewModel));
        var exporter = new WideListViewModelExporter((IWideListViewModel)viewModel);
        loop.Run(() => exporter.Connect(new RecordingSink()));

        // Each item and its Children union take two levels. End samples the stack at depth 64.
        const int items = OahuFormat.MaxNestingDepth / 2;
        var writer = new OahuWriter();
        WideChildren children = new WideChildren.End();
        for (var i = 0; i < items; i++)
        {
            writer.WriteCount(nullable ? 2 : 1);
            if (nullable)
            {
                writer.WritePresence(false);
                writer.WritePresence(true);
            }
            writer.WriteInt(i);
            writer.WriteIndex(i == items - 1 ? 2 : nullable ? 1 : 0, 3);

            var item = new WideListItem(new WideField(items - i - 1), children);
            children = nullable ? new WideChildren.MaybeItems([null, item]) : new WideChildren.Items([item]);
        }

        var bytes = writer.GetCompletedSpan().ToArray();
        loop.Run(() => AssertReaderStackBudget(() => exporter.Run(nullable ? 1 : 0, bytes)));

        var received = Assert.Single(standIn.Calls).Value;
        if (children is WideChildren.MaybeItems maybe)
            Assert.Equal(maybe.Values, Assert.IsType<OahuList<WideListItem?>>(received));
        else
            Assert.Equal(((WideChildren.Items)children).Values, Assert.IsType<OahuList<WideListItem>>(received));
    }

    private static void AssertReaderStackBudget(Action read)
    {
        s_maximum = 0;
        s_start = StackPosition();
        try
        {
            read();
        }
        finally
        {
            s_start = 0;
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"Maximum sampled reader stack use: {s_maximum} bytes.");
        Assert.InRange(s_maximum, 1L, (long)SmallStack);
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

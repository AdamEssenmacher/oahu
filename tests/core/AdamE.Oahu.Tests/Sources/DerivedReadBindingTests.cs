using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

// The ownership generation is process-wide. Other tests that bind a state would invalidate this measurement.
[CollectionDefinition(DisableParallelization = true)]
public sealed class DerivedReadBindingCollection
{
}

[Collection<DerivedReadBindingCollection>]
public sealed class DerivedReadBindingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Binding_an_event_or_list_leaves_a_warm_graphs_ownership_check_valid(bool bindEvent)
    {
        using var host = new LoopHarness();
        var input = new StateSource<int>(1);
        using var subscription = input.Subscribe(new RecordingObserver<int>());
        var graph = OahuState.Derive(input, value => 2 * value);
        Assert.Equal(2, graph.Current);

        if (bindEvent)
            new EventSource<int>().Publish(1);
        else
            new KeyedListSource<KeyedListSourceTests.Row>()
                .Subscribe(new RecordingObserver<IReadOnlyList<ListOp<KeyedListSourceTests.Row>>>()).Dispose();

        var checks = 0;
        host.Dispatcher.CheckingThread = () => checks++;
        Assert.Equal(2, graph.Current);
        host.Dispatcher.CheckingThread = null;
        Assert.Equal(0, checks);
    }
}

using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using Vectors.Rows;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

public sealed class ScreenContractTests
{
    // From the states-of-a-record-and-a-row conformance vector, independent of the generated exporter.
    private const ulong ProviderHash = 0xb27d497f8f652532;

    [Fact]
    public void Only_the_matching_provider_receives_the_generated_exporter_and_its_replay()
    {
        using var loop = new OahuTestLoop();
        using var exporter = new ItemViewModelExporter(new ViewModel());
        var stale = new Provider(ProviderHash ^ (1UL << 63));
        var current = new Provider(ProviderHash);

        var error = Assert.Throws<InvalidOperationException>(() => exporter.CreateScreen(stale));

        Assert.Equal("Contract ItemViewModel has exporter hash b27d497f8f652532 and screen provider hash 327d497f8f652532.", error.Message);
        Assert.Equal(1, stale.HashReads);
        Assert.Equal(0, stale.Creations);
        Assert.Empty(stale.Sink.Messages);

        var handle = exporter.CreateScreen(current);

        Assert.Same(current.Sink, handle);
        Assert.Equal(1, current.HashReads);
        Assert.Equal(1, current.Creations);
        var (stream, bytes) = Assert.Single(handle.Messages);
        Assert.Equal(0, stream);
        Assert.Equal(new byte[] { 1, (byte)'A' }, bytes);
        loop.Finish();
    }

    private sealed class ViewModel : IItemViewModel
    {
        public IOahuState<Item> Item { get; } = new StateSource<Item>(new Item("A"));
        public IOahuState<ItemRow> Row { get; } = new StateSource<ItemRow>(new ItemRow("B"));
    }

    private sealed class Provider(ulong hash) : IOahuScreenProvider<RecordingSink>
    {
        public RecordingSink Sink { get; } = new();
        public int HashReads { get; private set; }
        public int Creations { get; private set; }

        public ulong ContractHash
        {
            get
            {
                HashReads++;
                return hash;
            }
        }

        RecordingSink IOahuScreenProvider<RecordingSink>.CreateScreen(OahuExporter exporter)
        {
            Creations++;
            exporter.Connect(Sink);
            exporter.Subscribe(0);
            return Sink;
        }
    }
}

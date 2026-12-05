using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

public sealed class ExporterIdentityTests
{
    [Theory]
    [InlineData("DownloadViewModel")]
    [InlineData("Item")]
    [InlineData("I")]
    [InlineData("I_Foo")]
    [InlineData("AZaz09_")]
    [InlineData("Z9")]
    public void An_exporter_exposes_the_native_name_it_was_given(string name)
    {
        using var host = new LoopHarness();

        using var exporter = new NamedExporter(name, 1);

        Assert.Equal(name, exporter.ContractName);
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(1UL)]
    [InlineData(0x8000000000000000UL)]
    [InlineData(ulong.MaxValue)]
    public void An_exporter_exposes_the_hash_it_was_given_whatever_it_is(ulong hash)
    {
        using var host = new LoopHarness();

        using var exporter = new NamedExporter("DownloadViewModel", hash);

        Assert.Equal(hash, exporter.ContractHash);
        Assert.Equal("DownloadViewModel", exporter.ContractName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("downloadViewModel")]
    [InlineData("1Download")]
    [InlineData("_Download")]
    [InlineData("Download-ViewModel")]
    [InlineData("Download ViewModel")]
    [InlineData("Download.ViewModel")]
    [InlineData("Téléchargement")]
    [InlineData("Éclair")]
    [InlineData("Download٣")]
    public void A_name_that_is_not_a_native_name_is_refused_where_the_exporter_is_built(string name)
    {
        using var host = new LoopHarness();

        var thrown = Record.Exception(() => new NamedExporter(name, 1));

        var refused = Assert.IsType<ArgumentException>(thrown);
        Assert.Equal("contractName", refused.ParamName);
        Assert.Contains($"\"{name}\"", refused.Message, StringComparison.Ordinal);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_null_name_is_refused_where_the_exporter_is_built()
    {
        using var host = new LoopHarness();

        var thrown = Record.Exception(() => new NamedExporter(null!, 1));

        var refused = Assert.IsType<ArgumentNullException>(thrown);
        Assert.Equal("contractName", refused.ParamName);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_name_is_checked_before_the_loop_is_looked_for_so_a_thread_without_one_hears_of_the_name()
    {
        var bad = OnAThreadWithoutALoop(() => new NamedExporter("downloadViewModel", 1));
        var missing = OnAThreadWithoutALoop(() => new NamedExporter(null!, 1));
        var good = OnAThreadWithoutALoop(() => new NamedExporter("DownloadViewModel", 1));

        Assert.IsType<ArgumentException>(bad);
        Assert.IsType<ArgumentNullException>(missing);
        Assert.IsType<InvalidOperationException>(good);
    }

    [Fact]
    public void The_name_and_the_hash_are_read_on_any_thread_and_after_the_exporter_is_disposed()
    {
        using var host = new LoopHarness();
        var exporter = new NamedExporter("DownloadViewModel", 0x0123456789ABCDEFUL);

        var read = (Name: string.Empty, Hash: 0UL);
        var thrown = OnAThreadWithoutALoop(() => read = (exporter.ContractName, exporter.ContractHash));
        Assert.Null(thrown);
        Assert.Equal(("DownloadViewModel", 0x0123456789ABCDEFUL), read);

        exporter.Dispose();
        thrown = OnAThreadWithoutALoop(() => read = (exporter.ContractName, exporter.ContractHash));
        Assert.Null(thrown);
        Assert.Equal(("DownloadViewModel", 0x0123456789ABCDEFUL), read);
        Assert.Equal("DownloadViewModel", exporter.ContractName);
        Assert.Equal(0x0123456789ABCDEFUL, exporter.ContractHash);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Each_exporter_keeps_its_own_name_and_hash()
    {
        using var host = new LoopHarness();

        using var first = new NamedExporter("DownloadViewModel", 1);
        using var second = new NamedExporter("Item", 2);

        Assert.Equal(("DownloadViewModel", 1UL), (first.ContractName, first.ContractHash));
        Assert.Equal(("Item", 2UL), (second.ContractName, second.ContractHash));
    }

    private static Exception? OnAThreadWithoutALoop(Action action)
    {
        Exception? thrown = null;
        var worker = new Thread(() => thrown = Record.Exception(action));
        worker.Start();
        worker.Join();
        return thrown;
    }

    private sealed class NamedExporter(string contractName, ulong contractHash)
        : OahuExporter(contractName, contractHash)
    {
        protected override IDisposable? OpenStream(int stream) => null;

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
        }
    }
}

using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

/// <summary>Exporter lookup for a contract that has no registration: the generator does not run in this project.</summary>
public sealed class ExporterLookupTests
{
    private const string Unregistered =
        "No exporter is registered for contract 'AdamE.Oahu.Tests.Hosting.ExporterLookupTests+IUnregisteredViewModel'.";

    [Fact]
    public void Lookup_names_an_unregistered_contract_on_a_loop_thread_and_on_a_thread_with_no_loop()
    {
        using var host = new LoopHarness();
        var model = new ViewModel();

        var error = Assert.Throws<InvalidOperationException>(() => OahuExporter.Create<IUnregisteredViewModel>(model));
        Assert.Equal(Unregistered, error.Message);

        Exception? withoutLoop = null;
        OtherThread.Run(() => withoutLoop = Record.Exception(() => OahuExporter.Create<IUnregisteredViewModel>(model)));
        Assert.Equal(Unregistered, Assert.IsType<InvalidOperationException>(withoutLoop).Message);
    }

    [OahuContract]
    public interface IUnregisteredViewModel
    {
        IOahuState<string> Title { get; }
    }

    private sealed class ViewModel : IUnregisteredViewModel
    {
        public IOahuState<string> Title { get; } = new StateSource<string>("");
    }
}

using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using Xunit;

[assembly: AdamE.Oahu.Tests.Hosting.ExporterLookupTests.HandWrittenRegistrationAttribute]

namespace AdamE.Oahu.Tests.Hosting;

/// <summary>
/// Exporter lookup for a contract that has no registration, and for one the project registered itself: the generator
/// does not run in this project.
/// </summary>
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

    // A registration need not record a signature: the build reads it, and the lookup does not.
    [Fact]
    public void A_registration_that_records_no_signature_registers_its_exporter_and_has_an_empty_signature()
    {
        using var host = new LoopHarness();

        using var exporter = OahuExporter.Create<IHandWrittenViewModel>(new HandWritten());

        Assert.IsType<HandWrittenExporter>(exporter);
        var registration = Assert.Single(
            typeof(ExporterLookupTests).Assembly.GetCustomAttributes(typeof(OahuExporterRegistrationAttribute<IHandWrittenViewModel>), false));
        Assert.Equal("", Assert.IsType<HandWrittenRegistrationAttribute>(registration).Signature);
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

    public interface IHandWrittenViewModel;

    internal sealed class HandWrittenRegistrationAttribute : OahuExporterRegistrationAttribute<IHandWrittenViewModel>
    {
        public override OahuExporter CreateExporter(IHandWrittenViewModel viewModel) => new HandWrittenExporter();
    }

    private sealed class HandWritten : IHandWrittenViewModel;

    private sealed class HandWrittenExporter() : OahuExporter("HandWrittenViewModel", 0x48414E4457524954UL)
    {
        protected override IDisposable? OpenStream(int stream) => null;

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
        }
    }
}

using AdamE.Oahu;
using AdamE.Oahu.Hosting;

// A contract whose assembly registers a second exporter factory beside the generated one.
[assembly: App.Twice.UserRegistrationAttribute]

namespace App.Twice;

/// <summary>A contract registered twice.</summary>
[OahuContract]
public interface ITwiceRegisteredViewModel
{
}

/// <summary>A registration the project wrote, beside the generator's.</summary>
internal sealed class UserRegistrationAttribute : OahuExporterRegistrationAttribute<ITwiceRegisteredViewModel>
{
    public override OahuExporter CreateExporter(ITwiceRegisteredViewModel viewModel) =>
        new TwiceRegisteredViewModelExporter(viewModel);
}

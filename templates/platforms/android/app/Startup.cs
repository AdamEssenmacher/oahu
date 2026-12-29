using AdamE.Oahu;

namespace @TemplateApp;

internal static class Startup
{
    internal static OahuContainer Create(AndroidX.Activity.ComponentActivity activity) =>
        OahuScreens.CreateContainer<ICounterViewModel>(activity, new CounterViewModel());
}

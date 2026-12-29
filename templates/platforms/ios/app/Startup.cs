using AdamE.Oahu;

namespace @TemplateApp;

internal static class Startup
{
    internal static OahuContainer Create() =>
        OahuScreens.CreateContainer<ICounterViewModel>(new CounterViewModel());
}

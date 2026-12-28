using AdamE.Oahu;
using Microsoft.UI.Xaml;

namespace ReferenceApp.WinUI;

public partial class App : Application
{
    private PlannerWindow? _window;

    public App() => InitializeComponent();

    internal static string BuildName =>
#if DEBUG
        "Debug";
#else
        System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ? "Release" : "Native AOT";
#endif

    partial void StartCheck(PlannerWindow window);

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        OahuScreens.Initialize();
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Oahu", "Planner");
        Directory.CreateDirectory(directory);
        string? mode = Environment.GetEnvironmentVariable("OAHU_PLANNER");
        var path = PlannerStore.PathForLaunch(directory, mode);
        _window = new PlannerWindow(path);
        StartCheck(_window);
        _window.Activate();
    }
}

internal sealed class Children(OahuScope scope) : IChildScreens
{
    public OahuMount Mount<T>(T model) where T : class => scope.Add(OahuScreens.Mount<T>(model));
}

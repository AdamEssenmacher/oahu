using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;

namespace AdamE.Oahu.WinUI.Conformance;

public partial class App : Application
{
    private MainWindow? _window;

    // A Release build run directly still uses CoreCLR. Only the published app should identify as Native AOT.
    internal static string BuildName =>
#if DEBUG
        "Debug";
#else
        RuntimeFeature.IsDynamicCodeSupported ? "Release" : "Native AOT";
#endif

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var check = WindowCheck.FromArguments();
        if (check is null)
            OahuScreens.Initialize();
        else
        {
            OahuScreens.Initialize(new OahuHostOptions { OnFault = check.OnFault, OnTrace = check.Trace });
            UnhandledException += (_, e) => check.Fail(e.Exception);
        }

        _window = new MainWindow(new CounterSession());
        check?.Start(_window);
        _window.Activate();
    }
}

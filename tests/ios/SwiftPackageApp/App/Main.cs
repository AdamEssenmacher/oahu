using AdamE.Oahu;
using Foundation;
using UIKit;

namespace SwiftPackageApp;

/// <summary>
/// Shows the counter screen of the app's Swift package, whose Swift the build generated and built. The screen calls
/// <see cref="ICounterViewModel.Appeared"/> as it appears, which prints the runner's line and exits.
/// </summary>
[Register("AppDelegate")]
public sealed class AppDelegate : UIApplicationDelegate
{
    internal const string PassLine = "PASS the Swift package's screen appeared";

    public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        OahuScreens.Initialize(new OahuHostOptions
        {
            OnFailure = failure => Exit("FAIL " + failure.ContractName + "." + failure.MemberName + ": " + failure.Exception),
            OnFault = fault => Exit("FAIL " + fault),
        });
        return true;
    }

    // Apps built with the iOS 27 SDK must adopt the scene life cycle, or they do not launch.
    public override UISceneConfiguration GetConfiguration(
        UIApplication application, UISceneSession connectingSceneSession, UISceneConnectionOptions options) =>
        new("Default", connectingSceneSession.Role) { DelegateType = typeof(SceneDelegate) };

    internal static void Exit(string line)
    {
        Console.WriteLine(line);
        Environment.Exit(line.StartsWith("PASS", StringComparison.Ordinal) ? 0 : 1);
    }
}

/// <summary>The delegate of the app's one scene, whose window shows the counter screen.</summary>
[Register("SceneDelegate")]
public sealed class SceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    [Export("window")]
    public UIWindow? Window { get; set; }

    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        try
        {
            var container = OahuScreens.CreateContainer<ICounterViewModel>(new CounterViewModel());
            Window = new UIWindow((UIWindowScene)scene) { RootViewController = container.ViewController };
            Window.MakeKeyAndVisible();
        }
        catch (Exception failure)
        {
            AppDelegate.Exit("FAIL " + failure);
        }
    }
}

/// <summary>The view model behind the screen.</summary>
internal sealed class CounterViewModel : ICounterViewModel
{
    private readonly StateSource<int> _count = new(7);

    public IOahuState<int> Count => _count;

    public void Appeared() => AppDelegate.Exit(AppDelegate.PassLine);

    public Task Refresh() => Task.CompletedTask;

    // Watches its token, as a method does that should stop when the view that awaits it goes away. The run does not
    // show that: the app exits as its screen appears, before the delay ends and before any view goes away. The method
    // is here so that the build compiles the awaited call of a method that takes a token.
    public async Task Load(CancellationToken cancellation)
    {
        await Task.Delay(TimeSpan.FromSeconds(1), cancellation);
        _count.Set(8);
    }
}

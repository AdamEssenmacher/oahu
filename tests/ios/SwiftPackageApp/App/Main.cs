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
            OnFailure = failure => Exit("FAIL " + failure),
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

    // Stops when the view that awaits it goes away: the token is cancelled then, and the cancellation the delay ends
    // with is not reported as a failure.
    public async Task Load(CancellationToken cancellation)
    {
        await Task.Delay(TimeSpan.FromSeconds(1), cancellation);
        _count.Set(8);
    }
}

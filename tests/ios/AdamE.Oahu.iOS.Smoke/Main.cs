using Foundation;
using UIKit;

namespace AdamE.Oahu.iOS.Smoke;

/// <summary>
/// Runs the host's checks once the app has launched, prints a line for each and a last line for the runner, and
/// exits.
/// </summary>
[Register("AppDelegate")]
public sealed class AppDelegate : UIApplicationDelegate
{
    internal const string PassLine = "PASS iOS host loop";

    public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        _ = RunAsync();
        return true;
    }

    // Apps built with the iOS 27 SDK must adopt the scene life cycle, or they do not launch. The scene shows nothing.
    public override UISceneConfiguration GetConfiguration(
        UIApplication application, UISceneSession connectingSceneSession, UISceneConnectionOptions options) =>
        new("Default", connectingSceneSession.Role) { DelegateType = typeof(SceneDelegate) };

    private static async Task RunAsync()
    {
        var passed = false;
        try
        {
            Console.WriteLine($"Running the host loop checks on iOS {UIDevice.CurrentDevice.SystemVersion}.");
            passed = await HostLoopChecks.RunAsync();
        }
        catch (Exception failure)
        {
            Console.WriteLine("FAIL the checks stopped: " + failure);
        }

        Console.WriteLine(passed ? PassLine : "FAIL iOS host loop");
        Environment.Exit(passed ? 0 : 1);
    }
}

/// <summary>The delegate of the app's one scene, which shows nothing.</summary>
[Register("SceneDelegate")]
public sealed class SceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    [Export("window")]
    public UIWindow? Window { get; set; }
}

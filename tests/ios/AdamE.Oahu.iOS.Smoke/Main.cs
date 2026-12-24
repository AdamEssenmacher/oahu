using Foundation;
using UIKit;

namespace AdamE.Oahu.iOS.Smoke;

/// <summary>
/// Runs the host's checks once the app has launched, prints a line for each and a last line for the runner, and
/// exits. Launched with the argument <c>disposed-port</c>, it instead calls a port after its host disposed it, and with
/// <c>rejected-batch</c> it has a keyed list send a batch Swift rejects under an app's host, and with <c>swift-stop</c>
/// it registers an object that is not a screen as a mount; each must end the process.
/// </summary>
[Register("AppDelegate")]
public sealed class AppDelegate : UIApplicationDelegate
{
    internal const string PassLine = "PASS iOS host smoke";

    public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        _ = RunAsync();
        return true;
    }

    // Apps built with the iOS 27 SDK must adopt the scene life cycle, or they do not launch. The scene
    // shows nothing of its own; the mount checks put each placement in a window on it.
    public override UISceneConfiguration GetConfiguration(
        UIApplication application, UISceneSession connectingSceneSession, UISceneConnectionOptions options) =>
        new("Default", connectingSceneSession.Role) { DelegateType = typeof(SceneDelegate) };

    private static async Task RunAsync()
    {
        var passed = false;
        try
        {
            if (NSProcessInfo.ProcessInfo.Arguments.Contains("disposed-port"))
            {
                PortChecks.CallDisposedPort();
            }
            else if (NSProcessInfo.ProcessInfo.Arguments.Contains("rejected-batch"))
            {
                PortChecks.RejectBatchInApp();
            }
            else if (NSProcessInfo.ProcessInfo.Arguments.Contains("swift-stop"))
            {
                MountChecks.RegisterForeignHandle();
            }
            else
            {
                Console.WriteLine($"Running the host checks on iOS {UIDevice.CurrentDevice.SystemVersion}.");
                // The port checks create loops of their own on the main thread, so they run before the process's loop.
                passed = await PortChecks.RunAsync();
                passed &= await HostLoopChecks.RunAsync();
            }
        }
        catch (Exception failure)
        {
            Console.WriteLine("FAIL the checks stopped: " + failure);
        }

        Console.WriteLine(passed ? PassLine : "FAIL iOS host smoke");
        Environment.Exit(passed ? 0 : 1);
    }
}

/// <summary>The delegate of the app's one scene, which shows only the mount checks' placement windows.</summary>
[Register("SceneDelegate")]
public sealed class SceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    [Export("window")]
    public UIWindow? Window { get; set; }
}

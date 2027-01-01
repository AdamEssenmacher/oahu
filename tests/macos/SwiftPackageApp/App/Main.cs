using System.Runtime.InteropServices;
using AdamE.Oahu;
using AppKit;
using CoreGraphics;
using Foundation;

namespace SwiftPackageApp;

/// <summary>
/// Shows the counter screen of the app's Swift package, whose Swift the build generated and built, in a window of the
/// app's own. The screen calls <see cref="ICounterViewModel.Appeared"/> as it appears, which prints the runner's line
/// and exits.
/// </summary>
[Register("AppDelegate")]
public sealed class AppDelegate : NSApplicationDelegate
{
    /// <summary>The line of a run that passed. It names the architecture, as a universal app runs as either.</summary>
    internal static readonly string PassLine =
        $"PASS the Swift package's screen appeared, {RuntimeInformation.ProcessArchitecture}";

    private NSWindow? _window;

    public static void Main()
    {
        NSApplication.Init();
        // As LSUIElement in Info.plist: no Dock icon, and no focus taken from whoever uses the Mac.
        NSApplication.SharedApplication.ActivationPolicy = NSApplicationActivationPolicy.Accessory;
        using var appDelegate = new AppDelegate();
        NSApplication.SharedApplication.Delegate = appDelegate;
        NSApplication.SharedApplication.Run();
    }

    public override void DidFinishLaunching(NSNotification notification)
    {
        // AppKit can catch an exception that leaves this method, and the app would then run on without its screen.
        try
        {
            Console.WriteLine($"Showing the Swift package's screen on macOS {Environment.OSVersion.Version}.");
            OahuScreens.Initialize(new OahuHostOptions
            {
                OnFailure = failure => Exit("FAIL " + failure.ContractName + "." + failure.MemberName + ": " + failure.Exception),
                OnFault = fault => Exit("FAIL " + fault),
            });
            var container = OahuScreens.CreateContainer<ICounterViewModel>(new CounterViewModel());
            _window = NSWindow.GetWindowWithContentViewController(container.ViewController);
            // A window made from a controller opens at the content's minimum size, and the host sets none.
            _window.SetContentSize(new CGSize(320, 240));
            // Ordered in without becoming key, as this app never takes the focus.
            _window.OrderFrontRegardless();
        }
        catch (Exception failure)
        {
            Exit("FAIL " + failure);
        }
    }

    internal static void Exit(string line)
    {
        Console.WriteLine(line);
        Environment.Exit(line.StartsWith("PASS", StringComparison.Ordinal) ? 0 : 1);
    }
}

/// <summary>The view model behind the screen.</summary>
internal sealed class CounterViewModel : ICounterViewModel
{
    private readonly StateSource<int> _count = new(7);

    public IOahuState<int> Count => _count;

    public void Appeared() => AppDelegate.Exit(AppDelegate.PassLine);

    public Task Refresh() => Task.CompletedTask;

    // As in the iOS app: the build compiles the awaited call of a method that takes a token, and the run exits before
    // the delay ends.
    public async Task Load(CancellationToken cancellation)
    {
        await Task.Delay(TimeSpan.FromSeconds(1), cancellation);
        _count.Set(8);
    }
}

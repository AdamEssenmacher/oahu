using System.Runtime.InteropServices;
using AppKit;
using Foundation;

namespace AdamE.Oahu.iOS.Smoke;

/// <summary>
/// Runs the host's checks once the app has launched, prints a line for each and a last line for the runner, and
/// exits. Launched with the argument <c>disposed-port</c>, it instead calls a port after its host disposed it, and with
/// <c>rejected-batch</c> it has a keyed list send a batch Swift rejects under an app's host, and with <c>swift-stop</c>
/// it registers an object that is not a screen as a mount; each must end the process.
/// </summary>
[Register("AppDelegate")]
public sealed class AppDelegate : NSApplicationDelegate
{
    private const string PassLine = "PASS macOS host smoke";

    public static void Main()
    {
        NSApplication.Init();
        // As LSUIElement in Info.plist: no Dock icon, and no focus taken from whoever uses the Mac.
        NSApplication.SharedApplication.ActivationPolicy = NSApplicationActivationPolicy.Accessory;
        using var appDelegate = new AppDelegate();
        NSApplication.SharedApplication.Delegate = appDelegate;
        NSApplication.SharedApplication.Run();
    }

    public override void DidFinishLaunching(NSNotification notification) => _ = RunAsync();

    private static async Task RunAsync()
    {
        var passed = false;
        try
        {
            var arguments = NSProcessInfo.ProcessInfo.Arguments;
            if (arguments.Contains("disposed-port"))
            {
                PortChecks.CallDisposedPort();
            }
            else if (arguments.Contains("rejected-batch"))
            {
                PortChecks.RejectBatchInApp();
            }
            else if (arguments.Contains("swift-stop"))
            {
                MountChecks.RegisterForeignHandle();
            }
            else
            {
                Console.WriteLine($"Running the host checks on macOS {Environment.OSVersion.Version}, {RuntimeInformation.ProcessArchitecture}.");
                // The port checks create loops of their own on the main thread, so they run before the process's loop.
                passed = await PortChecks.RunAsync();
                passed &= await HostLoopChecks.RunAsync();
            }
        }
        catch (Exception failure)
        {
            Console.WriteLine("FAIL the checks stopped: " + failure);
        }

        Console.WriteLine(passed ? PassLine : "FAIL macOS host smoke");
        Environment.Exit(passed ? 0 : 1);
    }
}

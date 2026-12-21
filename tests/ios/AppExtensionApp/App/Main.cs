using Foundation;
using UIKit;

namespace AppExtensionApp;

/// <summary>The app that embeds the share extension. Only built, never run.</summary>
[Register("AppDelegate")]
public sealed class AppDelegate : UIApplicationDelegate
{
    public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));
}

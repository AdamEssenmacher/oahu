using Foundation;
using UIKit;

namespace ExtensionMemorySpike;

// Throwaway spike for #878: a containing app with one button that opens the share sheet.
[Register("AppDelegate")]
public sealed class AppDelegate : UIApplicationDelegate
{
    public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));

    public override UISceneConfiguration GetConfiguration(
        UIApplication application, UISceneSession connectingSceneSession, UISceneConnectionOptions options) =>
        new("Default", connectingSceneSession.Role) { DelegateType = typeof(SceneDelegate) };
}

[Register("SceneDelegate")]
public sealed class SceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    [Export("window")]
    public UIWindow? Window { get; set; }

    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        Window = new UIWindow((UIWindowScene)scene) { RootViewController = new ShareButtonController() };
        Window.MakeKeyAndVisible();
    }
}

public sealed class ShareButtonController : UIViewController
{
    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = UIColor.SystemBackground;
        var button = UIButton.FromType(UIButtonType.System);
        button.SetTitle("Share text", UIControlState.Normal);
        button.TranslatesAutoresizingMaskIntoConstraints = false;
        button.TouchUpInside += (_, _) => Share(button);
        View.AddSubview(button);
        button.CenterXAnchor.ConstraintEqualTo(View.CenterXAnchor).Active = true;
        button.CenterYAnchor.ConstraintEqualTo(View.CenterYAnchor).Active = true;
    }

    private void Share(UIView source)
    {
        var sheet = new UIActivityViewController([new NSString("Oahu extension memory spike")], null);
        if (sheet.PopoverPresentationController is { } popover)
            popover.SourceView = source;
        PresentViewController(sheet, true, null);
    }
}

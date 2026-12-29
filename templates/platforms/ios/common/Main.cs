using AdamE.Oahu;
using Foundation;
using UIKit;

namespace @TemplateApp;

[Register("AppDelegate")]
public sealed class AppDelegate : UIApplicationDelegate
{
    public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));

    public override UISceneConfiguration GetConfiguration(
        UIApplication app, UISceneSession session, UISceneConnectionOptions options) =>
        new("Default", session.Role) { DelegateType = typeof(SceneDelegate) };
}

[Register("SceneDelegate")]
public sealed class SceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    private OahuContainer? _screen;

    [Export("window")]
    public UIWindow? Window { get; set; }

    [Export("scene:willConnectToSession:options:")]
    public void Connect(UIScene scene, UISceneSession session, UISceneConnectionOptions options)
    {
        _screen = Startup.Create();
        Window = new UIWindow((UIWindowScene)scene) { RootViewController = _screen.ViewController };
        Window.MakeKeyAndVisible();
    }

    [Export("sceneDidDisconnect:")]
    public void Disconnect(UIScene scene)
    {
        _screen?.Dispose();
        _screen = null;
        Window = null;
    }
}

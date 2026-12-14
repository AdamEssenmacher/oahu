using AdamE.Oahu;
using Foundation;
using UIKit;

namespace ReferenceApp;

[Register("AppDelegate")]
public sealed class AppDelegate : UIApplicationDelegate
{
    public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        OahuScreens.Initialize();
        return true;
    }

    public override UISceneConfiguration GetConfiguration(
        UIApplication application, UISceneSession connectingSceneSession, UISceneConnectionOptions options) =>
        new("Default", connectingSceneSession.Role) { DelegateType = typeof(SceneDelegate) };
}

[Register("SceneDelegate")]
public sealed class SceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    private OahuContainer? _container;

    [Export("window")]
    public UIWindow? Window { get; set; }

    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        var gallery = new Gallery();
        _container = OahuScreens.CreateContainer<IGalleryViewModel>(gallery, gallery);
        Window = new UIWindow((UIWindowScene)scene) { RootViewController = _container.ViewController };
        Window.MakeKeyAndVisible();
    }

    [Export("sceneDidDisconnect:")]
    public void DidDisconnect(UIScene scene)
    {
        _container?.Dispose();
        _container = null;
        Window = null;
    }
}

using AdamE.Oahu;
using Foundation;
using UIKit;

namespace ReferenceApp;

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
    private OahuContainer? _container;
    private Gallery? _gallery;

    [Export("window")]
    public UIWindow? Window { get; set; }

    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        var mode = Environment.GetEnvironmentVariable("OAHU_PLANNER");
        var directory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var plannerPath = PlannerStore.PathForLaunch(directory, mode);
        var kind = mode is null ? "absent" : Guid.TryParseExact(mode, "N", out _) ? "fixture" : "other";
        RelaunchProbe.Write($"connect mode={kind} existing={File.Exists(plannerPath)}");
        _container = OahuScreens.CreateContainer<IGalleryViewModel>(scope => _gallery = new Gallery(new Children(scope), plannerPath));
        if (connectionOptions.UrlContexts is { Count: > 0 } contexts)
            OpenUrls(scene, contexts);
        Window = new UIWindow((UIWindowScene)scene) { RootViewController = _container.ViewController };
        Window.MakeKeyAndVisible();
    }

    [Export("scene:openURLContexts:")]
    public void OpenUrls(UIScene scene, NSSet<UIOpenUrlContext> contexts)
    {
        foreach (var context in contexts)
            if (_gallery?.OpenLink(context.Url.AbsoluteString) == true)
                break;
    }

    [Export("sceneDidDisconnect:")]
    public void DidDisconnect(UIScene scene)
    {
        _container?.Dispose();
        _container = null;
        _gallery = null;
        Window = null;
    }
}

internal sealed class Children(OahuScope scope) : IChildScreens
{
    public OahuMount Mount<T>(T model) where T : class => scope.Add(OahuScreens.Mount<T>(model));
}

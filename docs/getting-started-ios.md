# Show a C# counter in SwiftUI

The [reference app](../samples/ReferenceApp) uses a SwiftUI button to complete an appointment in **Projects → Agenda**. The shared C# planner updates the workload. This walkthrough uses the same project structure to connect a counter to SwiftUI.

Use an Apple silicon Mac with .NET 11, the iOS workload (`dotnet workload install ios`), the Xcode version that workload requests and an iOS 17 or newer simulator. The first preview uses `0.1.0-preview.1` for all packages. Until the packages are on NuGet.org, [restore them from a local folder](release.md#follow-a-setup-guide-before-publication).

## Create the projects

Start in an empty directory. From the reference app, copy these individual files, keeping their relative paths. Each link contains the complete file. No other Oahu sources are needed.

- [Directory.Build.props](../samples/ReferenceApp/Directory.Build.props) sets the version, implicit usings and nullable analysis. Set the default `OahuVersion` to `0.1.0-preview.1`.
- [Shared/Shared.csproj](../samples/ReferenceApp/Shared/Shared.csproj) references Contracts. [Shared/Examples/Counter.cs](../samples/ReferenceApp/Shared/Examples/Counter.cs) implements the counter with a `StateSource<int>`.
- [Contracts/Contracts.csproj](../samples/ReferenceApp/Contracts/Contracts.csproj) references `AdamE.Oahu`. [Contracts/Counter.cs](../samples/ReferenceApp/Contracts/Counter.cs) marks the interface with `[OahuContract]`.
- [iOS/ReferenceApp.csproj](../samples/ReferenceApp/iOS/ReferenceApp.csproj) references Contracts, Shared, `AdamE.Oahu.iOS` and `AdamE.Oahu.Build`. Keep the `OahuSwiftPackage` item pointing at Screens. [iOS/Info.plist](../samples/ReferenceApp/iOS/Info.plist) disables multiple scenes. Remove the `CFBundleURLTypes` entry for the gallery’s task links. The `GetConfiguration` override below supplies the scene configuration.
- [iOS/Screens/Package.swift](../samples/ReferenceApp/iOS/Screens/Package.swift) declares the dynamic library and runtime products. [iOS/Screens/Sources/Screens/CounterViewModelScreen.swift](../samples/ReferenceApp/iOS/Screens/Sources/Screens/CounterViewModelScreen.swift) reads `model.count` and calls `model.increment()` and `model.reset()`.

## Present the screen

Create `iOS/Main.cs`. Keep the container alive with the scene and dispose it on disconnect.

```csharp
using AdamE.Oahu;
using Foundation;
using UIKit;

namespace ReferenceApp;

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
        _screen = OahuScreens.CreateContainer<ICounterViewModel>(new Counter());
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
```

## Run and publish

Boot one iPhone simulator and run these commands from your new directory.

```sh
dotnet build iOS -c Release -r iossimulator-arm64
xcrun simctl install booted iOS/bin/Release/net11.0-ios/iossimulator-arm64/ReferenceApp.app
xcrun simctl launch booted com.adamessenmacher.oahu.referenceapp
dotnet publish iOS -c Release -r ios-arm64 -p:EnableCodeSigning=false -p:BuildIpa=false
```

Increment should change 41 to 42. Reset should restore 41. The last command checks Native AOT compilation without signing. For a phone, use your own registered app identifier and signing profile and omit the signing override. Keep `PublishAot` conditional on the app's device build so it does not propagate to the contracts library.

The build generates the C# exporter, Swift model and provider, then supplies both runtime frameworks. If Swift cannot see the model, check the library reference and Screens path, then build the .NET app before opening the Swift package. Continue with [tabs and child mounts](../samples/ReferenceApp/Guides/tabs.md), [test the counter](getting-started-testing.md) or [add an app extension](app-extensions.md). For the model behind these pieces, read [How Oahu fits together](concepts.md).

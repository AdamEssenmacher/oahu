# One App, Host-native UIs, for .NET (OAHU)

**Oahu connects shared C# view models to native screens written in Swift and Kotlin.** In SwiftUI and Jetpack Compose, you read state, propose edits, and call methods through generated native models.

> **Status** Oahu is in preview, and its APIs can still change. The first preview, [0.1.0-preview.1](https://github.com/AdamEssenmacher/oahu/releases/tag/v0.1.0-preview.1), is on NuGet. The current targets are .NET 11, iOS 17+, and Android 9+ (API 28). [Follow the roadmap](https://github.com/AdamEssenmacher/oahu/blob/main/docs/roadmap.md).

On the `gnome` branch, [build a plain GTK 4 counter from local NuGet packages](https://github.com/AdamEssenmacher/oahu/blob/gnome/docs/getting-started-gtk.md)
or [run the libadwaita planner](https://github.com/AdamEssenmacher/oahu/blob/gnome/samples/ReferenceApp/README.md#run-on-gnome)
on Linux x64 or Arm64. The experimental GTK host generates Vala models from
the same C# contracts. You can also [preview the Alerts screen](https://github.com/AdamEssenmacher/oahu/blob/gnome/tests/gtk/README.md#preview-alerts-on-gnome)
from a C# fixture.

**Qt on Linux** · [Build a first Qt Quick screen](docs/getting-started-qt.md) outside
the checkout from local NuGet packages. The experimental host supports Linux Arm64
and x64 with or without KDE. [Open the KDE reference planner](samples/ReferenceApp/README.md#run-on-kde)
with `bash tests/qt/planner.sh Debug --run`. Complete a task in Agenda, restart the app and
reopen the task in its editor. The planner uses the same C# projects as the mobile apps.
For a smaller example, [run the experimental Kirigami counter](tests/qt/README.md)
with `dotnet run --project tests/qt/Counter`. Its QML works with either a native C++ model
or a generated Qt model backed by the same C# counter as the mobile apps.
[Preview the Alerts screen](tests/qt/README.md#preview-the-alerts-screen) from the reference
app's C# fixture in a native Qt process.
[Open a mounted editor](tests/qt/README.md#mounted-children-and-text-input) and try text input
in a field and in reusable list rows with `dotnet run --project tests/qt/Editing`.
[Check the runtime and generated QML bindings](tests/qt/README.md#headless-conformance)
on Linux with `bash tests/qt/conformance.sh`.

## At a glance

Keep your business rules, persistence, and view models in a shared .NET library. A view model implements a **contract**, a C# interface that says what a screen can observe, what it can edit, and which methods it can call.

This is the contract for the reference app’s alerts screen, from [Controls.cs](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/Contracts/Controls.cs).

```csharp
public enum Delivery
{
    Daily,
    Weekly
}

[OahuContract]
public interface IControlsViewModel
{
    IOahuEditable<bool> Enabled { get; }
    IOahuEditable<Delivery> Frequency { get; }
    IOahuEditable<double> Volume { get; }
    IOahuEditable<int> Repeats { get; }
    IOahuState<bool> Allowed { get; }
    IOahuState<double> Limit { get; }
    IOahuState<string> Summary { get; }

    void Grant();
    void LowerLimit();
    void Reset();
}
```

The screen can read each `IOahuEditable<T>` and propose changes to it, read each `IOahuState<T>`, and call the methods.

| | iOS | Android |
| --- | --- | --- |
| Oahu generates | Observable Swift model | Observable Kotlin model |
| You write per platform | SwiftUI views in Swift | Jetpack Compose screens in Kotlin |
| You work in | Xcode · Swift package | Android Studio · Gradle module |

The contract defines a **seam** between your C# view model and the native screen. Oahu generates a C# exporter and a Swift or Kotlin model from that contract.

[![The C# view model connects to the native screen through a generated exporter, a fixed interface, and a generated Swift or Kotlin model. State, events, and lists flow to the screen. Edits and method calls flow back to C#.](https://raw.githubusercontent.com/AdamEssenmacher/oahu/44f4e34b7b61c792b5878537b9a68aff84efc7b5/docs/images/seam.png)](https://raw.githubusercontent.com/AdamEssenmacher/oahu/44f4e34b7b61c792b5878537b9a68aff84efc7b5/docs/images/seam.png)

State, events, and lists travel to the screen. Edits and method calls travel back to C#. Across the seam, Oahu encodes contract values as bytes using a shared [wire format](https://github.com/AdamEssenmacher/oahu/blob/main/docs/wire-format.md). A small, fixed interface carries those messages between .NET and native code in the same app process. Neither your view model nor your screen handles the bytes. [How Oahu fits together](https://github.com/AdamEssenmacher/oahu/blob/main/docs/concepts.md) explains each piece.

## Keep screens in sync with C#

The generated models expose C# state as observable properties. Your SwiftUI views and Compose functions read those properties and update when the view model changes them. User actions call methods on the same model, so the application logic stays in C#.

For example, the reference app’s alerts screen has a button that lowers the maximum volume to 30%. Each screen calls `lowerLimit()` and disables the button when the limit is already 30%. The C# view model applies the limit to the current volume. The Swift and Kotlin excerpts omit accessibility modifiers.

**[C# · View model](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/Shared/Examples/Controls.cs)**

```csharp
public void LowerLimit()
{
    _limit.Set(30);
    _volume.Edit(_volume.Current);
}
```

**[Swift · SwiftUI](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/iOS/Screens/Sources/Screens/ControlsViewModelScreen.swift)**

```swift
Slider(value: $model.volume, in: 0...model.limit)
LabeledContent("Maximum", value: "\(Int(model.limit))%")
Button("Lower maximum to 30%") { model.lowerLimit() }
    .disabled(model.limit == 30)
```

**[Kotlin · Compose](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/Android/Screens/src/main/kotlin/ControlsViewModelScreen.kt)**

```kotlin
Slider(
    value = model.volume.toFloat(),
    onValueChange = { model.volume = it.toDouble() },
    valueRange = 0f..model.limit.toFloat(),
)
Text("Maximum: ${model.limit.toInt()}%")
TextButton(onClick = model::lowerLimit, enabled = model.limit > 30) {
    Text("Lower maximum to 30%")
}
```

Oahu delivers the updated values to the native model. SwiftUI and Compose then refresh the controls that read them. [Try the full controls example](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/Guides/controls.md).

## Take it for a spin

The [reference app](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/README.md) lets you create, schedule, and manage tasks with shared C# logic and native screens. Clone the repository to get started.

```sh
git clone https://github.com/AdamEssenmacher/oahu.git
cd oahu
```

### iOS

Use an Apple silicon Mac with the .NET 11 SDK, the iOS workload, the Xcode version it requires, and an iOS 17 or newer simulator runtime. Boot one iPhone in Simulator, then run the following command.

```sh
bash tests/ReferenceApp/preview.sh ios --run
```

The first run builds Oahu’s packages and Swift frameworks from source, then builds, installs, and launches the reference app. See the [iOS setup guide](https://github.com/AdamEssenmacher/oahu/blob/main/docs/getting-started-ios.md) for toolchain details.

### Android

Install the .NET 11 SDK with the Android workload, JDK 21, Android SDK platform 37, Build Tools 36.0.0, and Platform-Tools. Set `JAVA_HOME` and `ANDROID_HOME`, and put `adb` on your path. Start an arm64 or x86-64 emulator running Android 9 or later, then use its serial from `adb devices` in the following command.

```sh
bash tests/android/ReferenceApp/run.sh emulator-5554
```

Replace `emulator-5554` with your emulator’s serial. The script builds the packages from source and launches the app. The [Android setup guide](https://github.com/AdamEssenmacher/oahu/blob/main/docs/getting-started-android.md) covers the toolchain in more detail.

Open **Projects → Agenda** to schedule and complete tasks, or open **Explore** for smaller examples. For iOS, edit the app in `samples/ReferenceApp`. The Android script prints a workspace containing an editable copy under `app/`. The [reference app guide](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/README.md) covers rebuilding changes and running previews.

### Windows (experimental)

On the `windows` branch, [build your first WinUI 3 screen](docs/getting-started-winui.md) from local NuGet packages or [run the planner](samples/ReferenceApp/README.md#run-on-windows) on Windows 11. The WinUI views use compiled XAML bindings and call the shared C# contracts directly.

### Terminal (experimental)

On the `terminal` branch, [build your first terminal screen](https://github.com/AdamEssenmacher/oahu/blob/terminal/docs/getting-started-terminal.md) from local NuGet packages on Linux or macOS. Terminal.Gui draws the views, which call the C# contracts directly.

## Preview both platforms from one C# fixture

Set up a screen’s state once in C#, then use it in the native previews for both platforms. This [preview fixture](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/Previews/AlertPreviews.cs) uses the reference app’s [real alerts view model](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/Shared/Examples/Controls.cs).

```csharp
[OahuPreview]
public static IControlsViewModel WeeklyAlerts()
{
    var alerts = new Controls();
    alerts.Grant();
    alerts.Enabled.Edit(true);
    alerts.Frequency.Edit(Delivery.Weekly);
    alerts.Repeats.Edit(3);
    alerts.Volume.Edit(75);
    return alerts;
}
```

Oahu captures the values the view model sends when a screen first subscribes and generates a preview catalog for each platform. That **Weekly · 75% · 3x** summary comes straight from C#. Once captured, you can tweak the layout in either IDE without launching the app or running .NET. The preview uses captured state, so its actions don’t run the C# view model.

**[Try these previews in the reference app](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/README.md#try-the-native-previews)** · Run `bash tests/ReferenceApp/preview.sh ios` or `bash tests/ReferenceApp/preview.sh android` from the repository root.

**Xcode** runs the SwiftUI `#Preview` right beside the form. Change the SwiftUI layout and watch the iPhone preview update.

[![Xcode showing the SwiftUI preview declaration and form beside a live iPhone preview of weekly alerts](https://raw.githubusercontent.com/AdamEssenmacher/oahu/44f4e34b7b61c792b5878537b9a68aff84efc7b5/docs/images/alerts-xcode.png)](https://raw.githubusercontent.com/AdamEssenmacher/oahu/44f4e34b7b61c792b5878537b9a68aff84efc7b5/docs/images/alerts-xcode.png)

**Android Studio** renders the same fixture in light and dark mode side by side. Two `@Preview` annotations, one composable.

[![Android Studio showing the Kotlin preview code alongside light and dark Compose previews of weekly alerts](https://raw.githubusercontent.com/AdamEssenmacher/oahu/44f4e34b7b61c792b5878537b9a68aff84efc7b5/docs/images/alerts-android-studio.png)](https://raw.githubusercontent.com/AdamEssenmacher/oahu/44f4e34b7b61c792b5878537b9a68aff84efc7b5/docs/images/alerts-android-studio.png)

### Compare the four screens up close

| SwiftUI · Light | SwiftUI · Dark | Compose · Light | Compose · Dark |
| --- | --- | --- | --- |
| ![Weekly alerts in SwiftUI, light appearance](https://raw.githubusercontent.com/AdamEssenmacher/oahu/44f4e34b7b61c792b5878537b9a68aff84efc7b5/docs/images/alerts-swiftui-light.png) | ![Weekly alerts in SwiftUI, dark appearance](https://raw.githubusercontent.com/AdamEssenmacher/oahu/44f4e34b7b61c792b5878537b9a68aff84efc7b5/docs/images/alerts-swiftui-dark.png) | ![Weekly alerts in Compose, light theme](https://raw.githubusercontent.com/AdamEssenmacher/oahu/44f4e34b7b61c792b5878537b9a68aff84efc7b5/docs/images/alerts-compose-light.png) | ![Weekly alerts in Compose, dark theme](https://raw.githubusercontent.com/AdamEssenmacher/oahu/44f4e34b7b61c792b5878537b9a68aff84efc7b5/docs/images/alerts-compose-dark.png) |

These screen-only captures use the same fixture in the iOS Simulator and Robolectric’s native Android graphics renderer.

### See the preview code

Both Debug builds use the same [preview project](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/Previews/Previews.csproj). Oahu generates a `ControlsViewModelPreviews` catalog in each language. [How preview capture works](https://github.com/AdamEssenmacher/oahu/blob/main/docs/previews.md).

**Xcode** · Open the [SwiftUI screen](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/iOS/Screens/Sources/Screens/ControlsViewModelScreen.swift) and switch appearances in the canvas.

```swift
#if DEBUG && OAHU_PREVIEWS
#Preview("Weekly alerts") {
    let model = ControlsViewModelPreviews.weeklyAlerts.model()

    NavigationStack {
        ControlsViewModelScreen(model: model)
    }
}
#endif
```

**Android Studio** · Open [WeeklyAlerts.kt](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/Android/Screens/src/preview/kotlin/WeeklyAlerts.kt) and select **Split**.

```kotlin
package com.adamessenmacher.referenceapp

import android.content.res.Configuration.UI_MODE_NIGHT_YES
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.dp

@Preview(name = "Light", widthDp = 360, heightDp = 690)
@Preview(name = "Dark", widthDp = 360, heightDp = 690, uiMode = UI_MODE_NIGHT_YES)
@Composable
private fun WeeklyAlerts() {
    val model = remember { ControlsViewModelPreviews.WeeklyAlerts.model() }

    MaterialTheme(colorScheme = if (isSystemInDarkTheme()) darkColorScheme() else lightColorScheme()) {
        Surface(Modifier.fillMaxSize()) {
            Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(16.dp)) {
                Text("Dependent controls", style = MaterialTheme.typography.headlineMedium)
                ControlsViewModelScreen(model)
            }
        }
    }
}
```

## Why Oahu?

Oahu lets you share your app’s behavior in C# and build each screen with the tools and libraries of its platform. Write SwiftUI views for iOS and Compose functions for Android, backed by the same C# view models.

Use Xcode and Android Studio previews with state captured from C#, add native libraries without writing C# bindings, and let Oahu keep the screens in sync. Build your .NET app and Oahu generates the models, runs the native builds, and packages the screens with your app.

### Work in Xcode and Android Studio

Write SwiftUI in Swift and Jetpack Compose in Kotlin, using Xcode and Android Studio. You have access to each platform’s native libraries, documentation, previews, debugger, and build tools.

Your platform build uses the .NET SDK and the corresponding native toolchain. Run `dotnet build` and Oahu invokes `xcodebuild` for your [Swift package](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/iOS/Screens/Package.swift) or Gradle for your [Android library](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/Android/Screens/build.gradle.kts), then packages the result with your app. After that first build, you can open the package in Xcode or the Gradle project in Android Studio.

Your native code works with the tooling around those IDEs too, including [Figma’s MCP server](https://developers.figma.com/docs/figma-mcp-server/) and [Xcode’s Preview Snapshot MCP tool](https://developer.apple.com/documentation/xcode-release-notes/xcode-27-release-notes).

### Use native libraries directly

Want [Navigation 3](https://developer.android.com/jetpack/androidx/releases/navigation3) in your Compose app? Pull it from Google’s Maven repository and use `NavDisplay` in Kotlin. The .NET app [packages the Android libraries with `Bind="false"`](https://github.com/AdamEssenmacher/oahu/blob/main/docs/child-screens.md#getting-navigation-3-in-a-net-android-app). No binding project. No waiting for an Oahu update.

The same goes for third-party UI libraries. Add a chart with Swift Package Manager or Gradle. C# supplies the readings. Swift and Kotlin draw the chart. You never have to expose the chart’s API to C#.

### Give each screen a clear lifetime

A screen may need to stay alive while it’s hidden, then release its resources when the user is finished with it. Oahu provides a **mount** that gives your app control over that lifetime.

When you dispose a mount, Oahu closes the screen, removes its subscriptions, requests cancellation of pending calls that take a token, and disposes resources owned by the screen. In the reference app, the [task list disposes a detail screen’s mount](https://github.com/AdamEssenmacher/oahu/blob/main/samples/ReferenceApp/Shared/Planner/TaskBoard.cs) when the task is deleted.

### Start with one screen

In a .NET for iOS or .NET for Android app, you can host an Oahu screen as a `UIViewController` or `View` and [adapt an existing C# view model](https://github.com/AdamEssenmacher/oahu/blob/main/docs/adapters.md). Hosting Oahu screens inside .NET MAUI is an idea for the future.

Build a first screen with the [iOS guide](https://github.com/AdamEssenmacher/oahu/blob/main/docs/getting-started-ios.md) or the [Android guide](https://github.com/AdamEssenmacher/oahu/blob/main/docs/getting-started-android.md). Each walks through a contract, C# view model, native screen, and platform host.

## Understand the cost of the seam

Encoding values has a cost. In early on-device tests, a C# call that updates one integer took around **1.7–2.3 µs** through Oahu, compared with **0.4–0.9 µs** when C# set the value on a native model through a .NET binding. For the small updates tested, the extra time is unlikely to be noticeable on its own. A batch replacing 1,000 rows went the other way. Oahu took **0.58 ms on Android** and **1.74 ms on iOS**, and the binding, which creates and disposes a .NET peer for each row, took **1.91 ms** and **3.32 ms**.

These are early measurements from three runs of default Release builds on a Pixel 9 Pro XL and an iPhone SE (2nd generation), using .NET 11. They time a native call into C# until the native model is updated, without layout or drawing. Results depend on the workload. A 1 MB byte array was faster through the binding, and Oahu allocated more memory for several cases. Read the [benchmark and methodology](https://github.com/AdamEssenmacher/oahu/blob/3f3620bdc471ba1907fc8b753a34456067c7e013/benchmarks/seam/README.md) and the [Android](https://github.com/AdamEssenmacher/oahu/blob/3f3620bdc471ba1907fc8b753a34456067c7e013/benchmarks/seam/results/android/20261218-default-3-runs.md) and [iOS](https://github.com/AdamEssenmacher/oahu/blob/3f3620bdc471ba1907fc8b753a34456067c7e013/benchmarks/seam/results/ios/20261218-default-3-runs.md) results.

## What could be next?

Oahu’s fixed interface is independent of any one UI toolkit’s APIs. That gives me a starting point for new hosts and tools. Here are a few ideas I’d like to explore.

- **Linux desktops.** The `gnome` and `kde` branches explore GTK with libadwaita and Qt Quick with Kirigami respectively.
- **AppKit on macOS.** Build Mac apps with native windows, menus, and controls alongside shared C# application logic, independent of Mac Catalyst.
- **Views hosted in .NET MAUI.** Add SwiftUI and Compose screens to an existing MAUI app while keeping the rest of its UI in MAUI.
- **Project templates and a CLI.** Create a project with contracts, native screens, and previews, and diagnose toolchain setup from the command line.
- **Wire recording and replay.** Record calls and state changes from a session, then replay them while investigating a bug or developing a screen.

These are ideas to explore. The [roadmap](https://github.com/AdamEssenmacher/oahu/blob/main/docs/roadmap.md) tracks what’s scheduled and what’s already landed.

[Documentation](https://github.com/AdamEssenmacher/oahu/blob/main/docs/index.md) · [Architecture](https://github.com/AdamEssenmacher/oahu/blob/main/docs/architecture.md) · [Roadmap](https://github.com/AdamEssenmacher/oahu/blob/main/docs/roadmap.md) · [Contributing](https://github.com/AdamEssenmacher/oahu/blob/main/CONTRIBUTING.md) · [MIT license](https://github.com/AdamEssenmacher/oahu/blob/main/LICENSE)

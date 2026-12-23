# Show a C# counter in Compose

The [reference app](../samples/ReferenceApp) uses a Compose checkbox to complete an appointment in **Projects → Agenda**. The shared C# planner updates the workload. This walkthrough uses the same project structure to connect a counter to Compose.

Use .NET 11, the Android workload (`dotnet workload install android`), JDK 21, Android SDK platform 37.0, Build Tools 36.0.0 and an API 28 or newer emulator. The Gradle module needs Kotlin 2.2 or newer and a JVM target of 1.8 or newer. Its build's wrapper needs Gradle 9.9.2 or newer, the version that this repository's own builds and checks run: nothing older is tested. Set `ANDROID_HOME` and `JAVA_HOME`. Use .NET SDK 11.0.101 or later. In Visual Studio, use version 18.11 or later, the oldest that the 11.0.101 SDK accepts. Its editor runs Oahu's analyzer and generator, as inferred from .NET SDK bands, which pair MSBuild 18.N with Roslyn 5.N. Until the packages are on NuGet.org, [restore them from a local folder](release.md#follow-a-setup-guide-before-publication).

## Create the projects

In an empty folder, copy these files from the reference app using their relative paths. This produces an independent .NET app, two C# libraries and a Gradle module.

- [Directory.Build.props](../samples/ReferenceApp/Directory.Build.props) sets nullable analysis and implicit usings. Change the default `OahuVersion` to `0.1.0-preview.1`.
- [Shared/Shared.csproj](../samples/ReferenceApp/Shared/Shared.csproj) references Contracts. [Shared/Examples/Counter.cs](../samples/ReferenceApp/Shared/Examples/Counter.cs) implements the counter with a `StateSource<int>`.
- [Contracts/Contracts.csproj](../samples/ReferenceApp/Contracts/Contracts.csproj) references `AdamE.Oahu`. [Contracts/Counter.cs](../samples/ReferenceApp/Contracts/Counter.cs) supplies a contract with observable Count, Increment and Reset.
- [Android/ReferenceApp.csproj](../samples/ReferenceApp/Android/ReferenceApp.csproj) references Contracts, Shared, `AdamE.Oahu.Android`, `AdamE.Oahu.Build` and the AndroidX packages for the screen. Keep [Android/Resources/values/styles.xml](../samples/ReferenceApp/Android/Resources/values/styles.xml) for the theme.
- For the Gradle build, copy [Android/settings.gradle.kts](../samples/ReferenceApp/Android/settings.gradle.kts), [Android/build.gradle.kts](../samples/ReferenceApp/Android/build.gradle.kts), [Android/gradle.properties](../samples/ReferenceApp/Android/gradle.properties), [Android/gradlew](../samples/ReferenceApp/Android/gradlew), [Android/gradlew.bat](../samples/ReferenceApp/Android/gradlew.bat) and the entire [Android/gradle](../samples/ReferenceApp/Android/gradle) directory, including the wrapper JAR and version catalog. Preserve the executable bit on gradlew.
- [Android/Screens/build.gradle.kts](../samples/ReferenceApp/Android/Screens/build.gradle.kts) configures the Compose module. [Android/Screens/src/main/kotlin/CounterViewModelScreen.kt](../samples/ReferenceApp/Android/Screens/src/main/kotlin/CounterViewModelScreen.kt) displays `model.count` and calls the generated methods.

## Host the screen

Create `Android/MainActivity.cs`. A ComponentActivity supplies the lifecycle owners Compose needs. Dispose the container when that activity closes.

```csharp
using AdamE.Oahu;
using AndroidX.Activity;

namespace ReferenceApp;

[Activity(Label = "Counter", MainLauncher = true, Exported = true, Theme = "@style/OahuTheme")]
public sealed class MainActivity : ComponentActivity
{
    private OahuContainer? _screen;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        _screen = OahuScreens.CreateContainer<ICounterViewModel>(this, new Counter());
        SetContentView(_screen.View);
    }

    protected override void OnDestroy()
    {
        _screen?.Dispose();
        _screen = null;
        base.OnDestroy();
    }
}
```

## Build and install

Start one emulator. Use `android-x64` in place of `android-arm64` on an x86-64 emulator.

```sh
dotnet publish Android -c Release -r android-arm64
adb install -r Android/bin/Release/net11.0-android/android-arm64/publish/com.adamessenmacher.referenceapp-Signed.apk
```

Open Counter. Increment changes 41 to 42. Reset restores 41. Release uses the standard trimmed .NET 11 CoreCLR and ReadyToRun configuration. Publish also produces an app bundle. Use your own package identifier and signing key for distribution.

The `OahuGradleModule` item names Screens and its Kotlin package. MSBuild generates the Kotlin model, provider and `oahu.local.properties` before invoking Gradle. If the latter file is missing, start with the .NET build. Each .NET build of the app runs Gradle, which decides what is up to date; with nothing changed that costs about half a second while a Gradle daemon runs. Gradle's configuration cache, `org.gradle.configuration-cache=true` in `Android/gradle.properties`, makes it shorter still. Two layouts of plugin builds share one task history: a `buildSrc` beside an included build of a single project recompiles both on every build, and two included builds that each compile in their root project fail every other build with `Could not find implementation class '…' for plugin '…'` or a `NoSuchFileException` in their `jar` task. Give no two builds a task of the same path: keep only one build that compiles in its root project, or put an included build's plugins in a subproject of it, as `build-logic/convention`, with a different subproject name in each build that has one; [Gradle's shared project cache](architecture.md#gradles-shared-project-cache) says why. The settings script uses the embedded Maven repository exclusively for Oahu. Keep AndroidX versions aligned between the library and .NET references to avoid duplicate or missing classes. Continue with [navigation](../samples/ReferenceApp/Guides/tabs.md) or [test the counter](getting-started-testing.md). For the model behind these pieces, read [How Oahu fits together](concepts.md).

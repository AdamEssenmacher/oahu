# TemplateApp

Run `dotnet test --project TemplateApp.Tests` with the .NET 11 SDK. The counter starts at 41. Increment takes it to 42 and Reset returns to 41. The preview shows the counter after one increment.

<!--#if (platform == "ios") -->
## iOS

On an Apple silicon Mac with the iOS workload and matching Xcode, boot an iPhone simulator (iOS 17 or newer).

```sh
dotnet build TemplateApp.iOS -t:Run -r iossimulator-arm64
```

Open `TemplateApp.iOS/Screens/Package.swift` in Xcode after building. Open CounterViewModelScreen.swift and show the preview canvas.
<!--#endif -->

<!--#if (platform == "android") -->
## Android

Install the Android workload, JDK 21, Android SDK 37 and Build Tools 36.0.0. Set JAVA_HOME and ANDROID_HOME. Start an API 28 or newer emulator. For x86-64 replace android-arm64 with android-x64.

```sh
dotnet build TemplateApp.Android -t:Run -r android-arm64
```

Open `TemplateApp.Android` in Android Studio after building. Sync Gradle and open CounterPreview.kt under Screens/src/preview/kotlin.
<!--#endif -->

## Next steps

To add another platform later, run `dotnet new oahu-host -n TemplateApp --platform <platform>` here. Choose a platform you haven't already created. Follow the new host's README to write its screens and choose its first view model.

Build the host in Debug after changing the shared contract or preview fixture. The build owns the generated model files. Edit the screens beside them. Set your own application identifiers and signing settings before distribution.

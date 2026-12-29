# Create an Oahu app with dotnet new

The `templates` branch contains a local preview of `AdamE.Oahu.Templates`. It installs two commands. Use `oahu-app` for a working counter or `oahu-host` to add a native UI to a solution you already have. The generated projects use ordinary .NET builds. No separate Oahu CLI is required.

## Install the local preview

Use the .NET 11 SDK (11.0.101 or newer). See the [Android](getting-started-android.md) or [iOS](getting-started-ios.md) setup guide for the workloads, native tools and devices your selected hosts need.

Use a locally packed template and matching Oahu packages. The [template checks](../tests/templates/README.md) explain how to build them. Set `TEMPLATE` to the absolute path of the template nupkg. In a new directory outside the repository, set up a [local NuGet feed](release.md#follow-a-setup-guide-before-publication) in the parent of the new solution. Include `AdamE.Oahu.Testing` even for a single host.

```sh
dotnet new install "$TEMPLATE"
dotnet new oahu-app --help
dotnet new oahu-host --help
```

## Start a new app

Choose one command. The platform option is required. Use a short app name like MyApp. The template converts spaces, dots and dashes in project names to underscores and derives a sample application ID. Choose your own ID before distributing the app.

```sh
dotnet new oahu-app -n MyApp --platform android
dotnet new oahu-app -n MyApp --platform ios
dotnet new oahu-app -n MyApp --platform ios android
```

Open `MyApp/MyApp.slnx`. You can run the shared tests without either mobile workload.

```sh
cd MyApp
dotnet test --project MyApp.Tests
```

The contract in `MyApp.Contracts` exposes the count, Increment and Reset. The implementation lives in `MyApp.Shared`. The tests open the view model as a screen and check what the native UI would receive.

Start a device for your platform. Run the corresponding command from the solution directory. Use `android-x64` for an x86-64 emulator.

```sh
dotnet build MyApp.Android -r android-arm64 -t:Run
dotnet build MyApp.iOS -r iossimulator-arm64 -t:Run
```

The app starts at 41. Tap **Increment** to see 42 and **Reset** to return to 41. For a second way to see 42, open the preview after a Debug build. Android Studio opens the Gradle build in `MyApp.Android`. Xcode opens `MyApp.iOS/Screens/Package.swift`. Both previews use the same [C# fixture](previews.md) in `MyApp.Previews`.

## Add a platform later

For an Android app called MyApp, run the following commands beside `MyApp.slnx`. For the reverse direction, choose `android` and build `MyApp.Android`.

```sh
dotnet new oahu-host -n MyApp --platform ios
dotnet build MyApp.iOS -t:OahuGenerateNative
```

Use the original app name and select one platform. The command writes the new host and its native project. It looks for sibling projects named `MyApp.Contracts`, `MyApp.Shared` and optionally `MyApp.Previews`. It uses the solution's existing `OahuVersion` property. In a custom layout set it in a `Directory.Build.props` inherited by the host. It must match the Oahu packages used by your shared projects.

**Implement the screens before a full build.** The generation target creates models and providers for your contracts. For example, `IOrdersViewModel` needs a SwiftUI `OrdersViewModelScreen` initialized with `model:` or a Compose `OrdersViewModelScreen(model: OrdersViewModel)`. Look at the generated provider for the exact signature. Add the screen beside the generated folder, then replace the exception in `Startup.cs` with the call that creates your first screen. Choose and construct the view model there. Build and run the new host.

### Projects in other folders

Pass only the overrides you need. Each path starts at the **new host project directory**. In this example `-o src` puts the host in `src/MyApp.iOS`, so `../Domain/Domain.csproj` points to `src/Domain/Domain.csproj`.

```sh
dotnet new oahu-host -n MyApp --platform ios -o src \
    --contracts ../Domain/Domain.csproj \
    --shared ../Models/Models.csproj \
    --previews ../../tests/Fixtures/Fixtures.csproj
```

The template engine adds the host to the solution it finds. If multiple solutions are present, it can report a failed post-action after creating the files. Add the project to the intended solution yourself. For the example above, run `dotnet sln MyApp.slnx add src/MyApp.iOS/MyApp.iOS.csproj`. Inspect existing files before retrying. The SDK's `--force` option can overwrite local work.

### Troubleshooting

- **Restore cannot find Oahu.** Check the feed and the version in `Directory.Build.props`. A custom project path must name a project file.
- **The IDE cannot find the native runtime.** Build the .NET host in Debug first. It supplies SwiftPM's local runtime and Android Studio's `oahu.local.properties`.
- **The native build reports an unknown screen.** Open the named provider. Each generated provider references a screen the app supplies. Changing the C# contract may change its required name.
- **A Preview is missing.** Check the preview project reference, build in Debug with previews enabled, then reload the native project.

To remove these commands, run `dotnet new uninstall AdamE.Oahu.Templates`. Existing apps continue to build.

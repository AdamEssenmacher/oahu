# Try the integrated OAHU CLI

This local evaluation build includes the CLI, templates, runtime, testing and build packages at `@VERSION@`. It combines project setup, dependency checks, native generation and preview rendering. Nothing in this bundle publishes packages. Use a fresh folder outside other repositories. The included NuGet configuration directs AdamE.Oahu packages to the local feed. Third-party dependencies still need NuGet or Gradle access.

Use .NET SDK 11.0.101 or later in the 11.0 series with the workloads for the platforms you select. Android needs JDK 21 and Android SDK 37.0. iOS needs a Mac, Xcode and a compatible simulator runtime. Use trusted projects because MSBuild evaluates project imports and preview generation can execute fixture code.

## Install in the extracted directory

Run these shell commands in order. The tool manifest and template store stay under this folder.

```sh
dotnet new tool-manifest
dotnet tool install AdamE.Oahu.Cli --version @VERSION@ --source ./feed
dotnet tool run oahu -- --help
dotnet new install "$PWD/AdamE.Oahu.Templates.@VERSION@.nupkg" --debug:custom-hive "$PWD/hive"
```

## Start a new application

The following example uses Android. For iOS use `--platform ios`, `Shop/Shop.iOS` and the iOS workload. For a dual-platform solution choose `--platform ios android` and repeat the host commands with each project.

```sh
dotnet new oahu-app --debug:custom-hive "$PWD/hive" --no-update-check -n Shop --platform android
dotnet tool run oahu inspect --project Shop --json
dotnet tool run oahu generate --project Shop/Shop.Android --json
dotnet tool run oahu generate --project Shop/Shop.Android --check --no-restore
dotnet tool run oahu doctor --project Shop/Shop.Android
dotnet build Shop/Shop.Android
dotnet tool run oahu versions --project Shop/Shop.Android --check
dotnet tool run oahu versions --project Shop/Shop.Android --why AdamE.Oahu.Build
dotnet tool run oahu preview list --project Shop
dotnet tool run oahu preview gallery --project Shop --out ./gallery
```

Open `gallery/index.html`. Add `--shutdown` to an iOS or dual-platform render to stop simulators booted by the command. Android rendering uses Robolectric. For Android dependency conflicts, review `dotnet tool run oahu versions --project Shop/Shop.Android --align-android --dry-run` before making changes.

You can also generate directly from the contracts built above. Use dedicated directories.

```sh
dotnet tool run oahu generate native --assembly Shop/Shop.Contracts/bin/Debug/net11.0/Shop.Contracts.dll --swift-out Generated/Swift --kotlin-out Generated/Kotlin --kotlin-package example.shop --json
```

## Adopt OAHU in an existing application

These examples use disposable SDK apps in the extracted folder. For your own application, make the local feed available in its NuGet configuration first. The CLI does not rewrite package sources. Review the plan before applying. The examples explicitly accept the deployment minimum for each new SDK app.

### Android

```sh
dotnet new android -n Existing.Android --no-update-check
dotnet tool run oahu init --project Existing.Android --platform android --version @VERSION@ --dry-run --json
dotnet tool run oahu init --project Existing.Android --platform android --version @VERSION@ --raise-minimum
```

### iOS

```sh
dotnet new ios -n Existing.iOS --no-update-check
dotnet tool run oahu init --project Existing.iOS --platform ios --version @VERSION@ --dry-run --json
dotnet tool run oahu init --project Existing.iOS --platform ios --version @VERSION@ --raise-minimum
```

The SDK apps start without contracts or screens. Supply `--contracts`, `--shared` and `--previews` for projects outside the sibling naming convention. Add `--agent-instructions` to both the plan and apply commands to opt into a managed guide. Use `--no-agent-instructions` to remove it. Startup and screen implementations remain application-owned.

See the [CLI reference](docs/cli.md), [SwiftUI walkthrough](docs/cli-init-ios.md) and [Compose walkthrough](docs/cli-init-android.md). Check the extracted files on macOS with `shasum -a 256 -c SHA256SUMS`.

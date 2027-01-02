# Set up Oahu in an existing app

The `oahu` command-line tool sets up Oahu in an iOS or Android app you already have. `oahu init` adds the Oahu packages and your contract projects to the app's project file, and gives the app a starter Swift package or Gradle module for its screens. The app then has what an app written by hand from the [iOS](getting-started-ios.md) or [Android](getting-started-android.md) guide has. The tool is optional: nothing it writes needs the tool afterwards.

Use the tool only in projects you trust. It evaluates the project with MSBuild, which loads the project's SDK and everything the project imports.

## Get the tool

No release includes the tool yet. Until one does, pack it from a checkout of this repository, with the version of the Oahu packages your app will use:

```sh
dotnet pack src/cli/AdamE.Oahu.Cli -c Release -p:IsPackable=true -p:Version=0.1.0-preview.1 -o artifacts/cli
```

Then install it as a local tool in your app's solution folder. Replace the path with your checkout's.

```sh
dotnet new tool-manifest
dotnet tool install AdamE.Oahu.Cli --version 0.1.0-preview.1 --add-source /path/to/oahu/artifacts/cli
dotnet tool run oahu -- --help
```

The `--` hands `--help` to the tool. Without it, `dotnet tool run` prints its own help, whether or not the tool is installed.

**The tool's version is the Oahu version it sets up.** There is no option to choose another. The starter files it writes are the ones tested with that version, so use the tool of the version your app uses. A tool packed from a checkout carries that checkout's starter files, whatever version you give it.

## Set up an iOS app

Run these from the solution folder. The first command lists the files that would change and writes nothing.

```sh
dotnet tool run oahu init --project Shop.iOS --platform ios --dry-run
dotnet tool run oahu init --project Shop.iOS --platform ios
```

The second command appends one item group to `Shop.iOS.csproj` and leaves the rest of the file as it is:

```xml
<ItemGroup>
    <ProjectReference Include="../Shop.Contracts/Shop.Contracts.csproj" />
    <ProjectReference Include="../Shop.Shared/Shop.Shared.csproj" />
    <ProjectReference Include="../Shop.Previews/Shop.Previews.csproj" OahuPreview="true" ReferenceOutputAssembly="false" Condition="'$(Configuration)' == 'Debug'" />
    <PackageReference Include="AdamE.Oahu.iOS" Version="0.1.0-preview.1" />
    <PackageReference Include="AdamE.Oahu.Build" Version="0.1.0-preview.1" PrivateAssets="all" />
    <OahuSwiftPackage Include="Screens" />
</ItemGroup>
```

It also writes a Swift package in `Shop.iOS/Screens`: a `Package.swift`, one source file and a `.gitignore`. Commit all of it. The files are yours from then on, and the tool never writes over them.

## Set up an Android app

```sh
dotnet tool run oahu init --project Shop.Android --platform android --dry-run
dotnet tool run oahu init --project Shop.Android --platform android
```

The item group has `AdamE.Oahu.Android` in place of the iOS package, and the module:

```xml
<OahuGradleModule Include="OahuAndroid/Screens" Package="com.example.shop" />
```

It also has `Xamarin.AndroidX.Activity.Compose` and `Xamarin.AndroidX.Compose.Material3`, the binding packages that the starter module's Compose libraries need, at the versions the reference app builds with. A package the app already references keeps its version.

The tool writes a Gradle build of its own in `Shop.Android/OahuAndroid`, apart from any Gradle files the app has: the wrapper, the settings, a version catalog and a module named `Screens`. The wrapper, the settings and the version catalog are the [reference app](../samples/ReferenceApp/README.md)'s, which CI builds. The module's build script is the tool's own, modelled on the reference app's module. Commit the folder.

The Kotlin package of the screens is the app's application ID as it is in Debug. Name another with `--kotlin-package org.example.screens`, which you will want if the ID has a suffix in Debug. Choose it on the first run: changing it later means moving the module's Kotlin yourself.

## What init reads

- **One app.** `--project` names the app's project, or a solution or folder that holds it. Without it, the current folder is read. If more than one app or target framework matches `--platform`, narrow it with `--project` and `--framework`.
- **Your other projects.** For `Shop.iOS` or `Shop.Android`, the tool looks for `Shop.Contracts`, `Shop.Shared` and `Shop.Previews` beside the app, and references the ones that are there. Name projects that follow another convention with `--contracts`, `--shared` and `--previews`.
- **Central package versions.** If the app uses a `Directory.Packages.props`, the references are written without a version and the missing versions are added to that file. That includes the version of any other Oahu package the app references without one.
- **An `OahuVersion` property.** If the app sets one, the package references use `$(OahuVersion)`. With central package versions the references have no version to write it in, and the versions added to `Directory.Packages.props` are written out.
- **A native module you already have.** If the project declares an `OahuSwiftPackage` or an `OahuGradleModule`, the tool keeps it and writes no starter. It checks nothing about a module you declare: the build does, and reports what is missing.
- **A project for both platforms.** If the project has several target frameworks, the item group gets a condition that limits it to the platform you named. Run `init` once for each platform. If another of the project's frameworks is for the same platform, the condition names the one target framework instead, so that the other does not get the group. The starter files are in the project's folder all the same: a second Android framework takes the Gradle wrapper in `OahuAndroid`, a `.jar`, for a library, so remove it there with `<AndroidLibrary Remove="OahuAndroid/**" />`. With `--framework`, the tool reads that target framework alone and the condition names it. Use it when two frameworks are for the same platform, or when MSBuild cannot evaluate one of the others on your machine.

The tool does not restore or build, and it does not change your startup code or your NuGet sources.

**The tool reads the project once**, as MSBuild evaluates it in Debug for the one target framework, which is how `dotnet add package` reads a project. It does not see what your project keeps under a condition that this evaluation does not meet: a reference for Release alone, a central version for another target framework, or a list of target frameworks that changes with the configuration or with the machine, as one that adds iOS on a Mac alone does. If your project has Oahu settings of that kind, bring them in line yourself after `init`. Restore reports a package that is then referenced or versioned twice.

What the tool adds is read by your build like anything else in the project. If a `Directory.Build.targets` changes package references with `Update` or `Remove`, that applies to the new references too, and the tool learns of it only on its next run.

MSBuild does that reading, and it applies a `Directory.Build.rsp` as it does for a build. If yours names a logger, such as `-bl`, MSBuild writes that log also during a dry run.

## What init refuses

The tool plans the whole change first. If anything below is in the way, it writes no file and exits with code 1.

- **A .NET version that is too old.** The Oahu packages are built for .NET 11, so an app that targets `net10.0-ios` cannot restore them. Move the app to .NET 11 or later first.
- **A deployment target that is too old.** Oahu needs iOS 17.0 or Android 9 (API 28). The tool names the setting to change, `SupportedOSPlatformVersion`, and leaves the decision to you. A new `dotnet new ios` app starts at iOS 15.0 and a new `dotnet new android` app at API 24, so expect this on a stock app.
- **Another Oahu version.** If the app's `OahuVersion`, a reference to any Oahu package or a central version of one names a version other than the tool's, use the tool of that version or move the app first. A package referenced twice, or given two central versions, is checked for each. That includes `AdamE.Oahu` itself, which the platform package brings in.
- **A file of yours where a starter file or one of its folders goes, a starter folder spelled in another letter case, a `Package@swift-*.swift` in `Screens`, or any file of yours in `OahuAndroid`.** Gradle reads its whole folder, so the Android starter goes into a folder with nothing else in it. Declare your own native module in the project, as the message shows, and run `init` again.
- **A build setting that shapes the native module, with no module declared.** The starter is written for the build's defaults. If the app sets `OahuSwiftModule`, `OahuSwiftGeneratedFolder`, `OahuKotlinGeneratedFolder` or `OahuKotlinPreviewsFolder`, remove the setting or declare your own module.
- **A project file it cannot edit safely.** The tool writes in front of the closing `</Project>` tag. A file that is not UTF-8, or that has no such tag or more than one, is left alone. Add the item group above by hand. A file that is read-only or a symbolic link is left alone too.

A failure while the files are being written is different. If the disk fills or a folder cannot be written to, the tool exits with code 1 and `OAHUCLI001`. The files it wrote before the failure stay, and the report lists them. The project file is written last, so it is as it was. Fix the cause and run `init` again to finish. On Android, finish or delete `OahuAndroid` before you build: until the project declares the module, the Android SDK takes the Gradle wrapper in that folder, a `.jar`, for a library of the app.

## After init

1. If the tool found no contracts project, name yours: run `init` again with `--contracts <project>`.
2. Write a screen for each contract. On iOS it is a SwiftUI view in `Screens/Sources/Screens`, and on Android a composable in `OahuAndroid/Screens/src/main/kotlin`. The [iOS](getting-started-ios.md) and [Android](getting-started-android.md) guides show a first screen and how your startup code shows it.
3. Build the app with `dotnet build`. The build restores the Oahu packages, generates the native models from your contracts, and builds the native module.

Run `init` again whenever you like. It reads what the project already has and adds only what is missing, so a second run with nothing new changes nothing. If a run stops part-way, the next one finishes it.

## Use in scripts

Add `--json` to get one JSON document on standard output, also when the command fails. It has `schemaVersion` (1), `command`, `project`, `outcome` (`ok`, `warning` or `failed`), `data` and `diagnostics`. For `init`, `data.init` holds `dryRun`, `version`, `changes` (each with an absolute `path` and `create` or `update`) and `nextSteps`.

| Exit code | Meaning |
| --- | --- |
| 0 | The command succeeded, possibly with warnings. |
| 1 | The command failed. `init` wrote nothing, unless the diagnostic is `OAHUCLI001`: a failure while writing leaves the files written before it, and `data.init.changes` lists those. |
| 2 | The command line is wrong, or it selects no app or more than one. |

## Diagnostics

| ID | What it reports |
| --- | --- |
| OAHUCLI001 | The tool failed in a way no other ID covers, such as a file it could not write. Files written before the failure stay. |
| OAHUCLI002 | MSBuild could not evaluate a project, or one of its target frameworks. The message holds MSBuild's own. A project that came from a solution gives a warning, and the solution's other projects and that project's other target frameworks are still read. |
| OAHUCLI003 | The command line is wrong, or it selects no app or more than one. |
| OAHUCLI004 | The app supports an operating system version older than Oahu does. |
| OAHUCLI005 | The app already uses another Oahu version than the tool's. |
| OAHUCLI006 | A file or a setting the app already has is in the way of what `init` would write. |
| OAHUCLI007 | The app targets a .NET version older than the one the Oahu packages are built for. |

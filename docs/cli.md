# Check an OAHU project from the command line

The optional `AdamE.Oahu.Cli` tool helps you prepare a machine, see how a host is configured and refresh its native models. The application still builds with the .NET SDK on its own. Use the tool only in trusted projects. MSBuild evaluation loads the project's SDK and imports. Generation builds project references and can execute preview fixtures.

## Install a local build

Use .NET SDK 11.0.101 or later in the 11.0 series. The tool is packaged independently of the runtime. To build it, run the following from the CLI worktree.

```sh
dotnet pack src/cli/AdamE.Oahu.Cli -c Release -o artifacts/cli -p:Version=0.1.0-cli.7
CLI_FEED="$PWD/artifacts/cli"
```

In the consuming solution, use your existing local tool manifest or create one with `dotnet new tool-manifest`. Set `CLI_FEED` to the absolute path of the directory containing the tool package. If NuGet source mapping restricts `AdamE.Oahu*` to a local feed, put the tool in that feed and use it as `CLI_FEED`.

```sh
dotnet tool install AdamE.Oahu.Cli --version 0.1.0-cli.7 --source "$CLI_FEED"
dotnet tool run oahu -- --help
```

After checking out a solution with a committed manifest, use `dotnet tool restore` with access to the same package source. For a tool installed on PATH, replace `dotnet tool run oahu` with `oahu` in the examples.

## Check the machine or host

In a directory without a project or solution, use `doctor --platform ios` or `doctor --platform android` to check prerequisites before creating an app. In a solution, use these commands to include project checks.

```sh
dotnet tool run oahu doctor
dotnet tool run oahu doctor --project MyApp.Android
dotnet tool run oahu doctor --platform ios --json
```

The tool checks the SDK, workloads, referenced projects, host packages, generator and native runtime locations. It checks the [Android](getting-started-android.md) SDK, JDK, Gradle scripts and wrapper, or the [iOS](getting-started-ios.md) deployment target, Swift package, selected Xcode and SDK. Use the project’s normal build to verify the complete toolchain.

Each host has separate build, run and preview results. For instance, a missing simulator or disconnected Android device is a run warning. The device checks use `xcrun simctl list` or `adb devices`. No device boots and no application launches. Preview checks look for configured fixtures and captures. They do not render the UI.

## Inspect a solution

```sh
dotnet tool run oahu inspect
dotnet tool run oahu inspect --project MyApp.slnx --configuration Release --json
dotnet tool run oahu inspect --project MyApp.iOS --framework net11.0-ios
```

By default, the tool selects the single solution in the current directory, or a single C# project if there is no solution. Use `--project` with a directory, a project, a `.sln` or a `.slnx` to disambiguate. Solution inspection considers iOS and Android projects that reference the OAHU build package or declare an OAHU native module. Filter by platform or target framework. The default configuration is Debug.

Inspection uses MSBuild evaluation and reads existing files. It never runs restore, compilation or generation. It reports evaluated references and module settings, expected output paths, resolved OAHU packages, preview captures and native build evidence for the selected configuration and runtime identifier.

Restore evidence can be missing, unreadable, stale or present. A mismatched framework or project, Directory.Build.props or Directory.Packages.props file newer than the assets file suggests stale evidence. Presence alone cannot establish freshness. A native log or AAR only shows that the file exists. Run the generation check to compare generated sources.

## Generate native code

Choose one host. Generation restores by default, builds the contract and preview inputs, then calls the project's own `OahuGenerateNative` target. This works before you implement the new host's screens.

```sh
dotnet tool run oahu generate --platform ios
dotnet tool run oahu generate --project MyApp.Android
dotnet tool run oahu generate --project MyApp.Android --check --no-restore --json
```

`--no-restore` requires prepared assets for the host and its references. `--check` invokes `OahuCheckNative`. It leaves the generated source directories untouched. It can still restore dependencies, compile inputs and refresh intermediate preview captures. A missing, changed or obsolete file produces `OAHU217` and exit code 1. Generate first if your checkout ignores the generated folders.

### Generate directly from assemblies

Use the generator bundled in the tool when you already have compiled contracts. This skips project discovery, restore, compilation and fixture execution. Choose a CLI built from the same OAHU revision as your packages. Project-based generation continues to run the project's own build package.

```sh
dotnet tool run oahu generate native --assembly MyApp.Contracts.dll --swift-out Generated/Swift
dotnet tool run oahu generate native --assembly MyApp.Contracts.dll --kotlin-out Generated/Kotlin --kotlin-package com.example.screens
```

You can request both outputs in one run. Give each a dedicated folder owned by the generator. Swift defaults to module `Screens`. Pass `--swift-module` to match your target. Repeat `--assembly`, `--reference` and `--previews` for additional assemblies, references and existing capture files. Kotlin captures need a separate `--kotlin-previews-out` folder.

Use `@args.rsp` for generator arguments, with paths relative to the working directory. Supply `--json` on the command line. The result includes absolute input and output paths under `data.generation`. Use `--check` to compare without writing. Drift returns exit 1 and OAHU217.

## Discover previews

Run `dotnet tool run oahu preview list --json` in the solution directory, or select a host with `--project` or `--platform`. The command reads the existing [preview captures](previews.md) and generated Swift or Kotlin catalogs without building or starting devices. Each entry in `data.previews` includes its ID, title, C# source and contract, platform, host project, native model and catalog location. The same ID can appear on both platforms.

If a capture or catalog is missing, run `dotnet tool run oahu generate --platform ios` or the corresponding Android command. Run generation again after editing fixtures. Disabled previews and hosts without a preview reference have no entries. OAHUCLI023 identifies missing or malformed preview data.

## Render a preview

```sh
dotnet tool run oahu preview run CounterViewModel.Incremented --platform ios --out counter.png
dotnet tool run oahu preview run CounterViewModel.Incremented --appearance dark --json
```

On Android the command runs a temporary Compose unit test under Robolectric with native graphics. It uses a 411 × 914 dp viewport at 3× density, Material 3 and a vertical layout for screens that emit multiple controls. The screen composable must be in the generated model's Kotlin package. The first run may download test dependencies and the API 35 Robolectric runtime. This choice is independent of the app's compile SDK. No emulator is required.

Use an ID from `preview list`. The command refreshes Debug captures and native sources, prepares the native dependencies and renders the corresponding screen by convention. For example, the model CounterViewModel uses CounterViewModelScreen. A render executes your project, fixtures, native build tools and screen code. Run only in trusted workspaces. Use `--no-restore` when .NET dependencies are already restored. Native build tools may still download dependencies.

Select a single matching host for `--out`. The command replaces the requested PNG after a successful render. Otherwise every matching host writes to its intermediate `oahu/preview-run/<platform>/renders/<appearance>` directory. Each entry of `data.renders` includes the fixture, device, light or dark appearance, pixel dimensions, scale, logical size, screenshot path and log. A failed render reports a diagnostic and returns 1. Missing IDs use OAHUCLI024, native failures OAHUCLI025, missing screens OAHUCLI026 and apparently blank images OAHUCLI027 (warning).

### Render all fixtures

```sh
dotnet tool run oahu preview run --all --platform android
dotnet tool run oahu preview run --all --platform ios android --appearance both --out artifacts/previews --shutdown --json
```

Use `--all` in place of an ID. Omit `--platform` for all selected hosts. If you list multiple platforms, each must match a host. The default appearance is light. Use `--appearance dark` for dark only or `--appearance both` to compare them. The command prepares each host once and runs native tests sequentially. On iOS, `--shutdown` waits until the batch finishes.

With `--all`, `--out` names a directory. The tool writes distinct PNGs for each host, framework, fixture and appearance, plus `previews.json` with relative image filenames. Without `--out`, images stay under each host's intermediate directory. Move or share the directory using the manifest to identify the current batch. Older images and unrelated files are left in place.

The tool continues after individual failures and returns 1 for errors or an empty selection. Check `complete` in the manifest before using results. The CLI's `--json` report includes a separate log path for each successful render, diagnostics for failures and `data.summary` counts for the renders planned after host preparation. Preparation errors appear in diagnostics even when no renders could be planned for that host.

### SwiftUI on iOS

On macOS, the tool runs a generated SwiftPM test on a simulator. The screen is a SwiftUI view named after the generated model with a `Screen` suffix and a `model:` initializer. It can be internal. The harness imports the module with `@testable`, places the screen in a NavigationStack and renders the simulator window at its native scale.

By default the CLI creates or reuses an **OAHU Preview** simulator. It records the UDID and runtime under `~/Library/Application Support/AdamE.Oahu/PreviewSimulators`. Only matching, available devices with the expected name are eligible for automatic reuse. Unavailable and untracked devices are left intact. To reuse a simulator from an older CLI, select it explicitly with `--device` and an available UDID or unique name from `xcrun simctl list devices available`. Explicit selection never creates or claims a device.

An iOS preview session holds a per-user lock from selection through batch cleanup. Another session waits up to four minutes. `--shutdown` only shuts down devices successfully booted by this run, including on a render failure. Previously booted and booting devices stay running. Each iOS render reports `device.owned`, `device.created` and whether the device was already `booted`.

## Review a preview gallery

```sh
dotnet tool run oahu preview gallery --appearance both --out artifacts/review --shutdown
dotnet tool run oahu preview gallery --platform android --out android.html
```

Open the resulting HTML file in a browser. Each fixture groups its platform and appearance variants. Search by name, ID, contract, source or host. Select a screenshot to enlarge it, click the image to toggle native size and use the arrow keys to move between visible renders. Escape closes the viewer. The HTML embeds its PNGs and needs no server or internet connection. Check fixture data and screenshots before sharing the file.

A fresh gallery uses the same Debug build and native tests as `preview run --all`. The default location is `artifacts/oahu/previews/index.html` under the working directory. A directory passed to `--out` contains `index.html`, `previews.json` and the PNGs. With `--out android.html`, the PNGs and manifest go in `android.previews` beside the page. Choose a dedicated output directory. Existing unrelated HTML pages are preserved.

### Review a saved batch

```sh
dotnet tool run oahu preview run --all --appearance both --out artifacts/screens --shutdown
dotnet tool run oahu preview gallery --from artifacts/screens --out review.html --json
```

Pass a batch directory or its `previews.json` to `--from`. Keep the PNG files next to the manifest. This mode skips project evaluation and native tools, so you can copy a batch from CI. Only `--out` and `--json` apply in this mode. Omitting `--out` writes `index.html` beside the manifest. The report gives the page path in `data.gallery`. An incomplete batch, missing screenshot or mismatched dimensions fail the command and leave a previously generated page unchanged.

## Use in automation

With `--json`, stdout contains a single JSON document even for a failed command. Schema version 1 includes `command`, `project`, `outcome`, `data` and `diagnostics`. Diagnostics have a code, severity, message and, where available, path, framework, suggested fix and documentation link. Review suggested commands before running them.

- Exit 0 means success, including warnings.
- Exit 1 indicates a failed check, evaluation or build.
- Exit 2 indicates invalid arguments or an ambiguous or missing selection.

Inspection and doctor return `data.targets`. Generation returns `data.generation`. Its `current` value is null if the build could not establish freshness. Both `generate` and `generate native` list operations in `files`. Each entry contains an absolute `path` and a `change` of `create`, `update` or `remove`. A check describes proposed changes. A successful write reports actual changes, including owned markers and preview catalogs. An empty array means no changes. A null value means no reliable report, including writes with older build packages. Project generation uses the installed AdamE.Oahu.Build package and never substitutes the CLI generator.

| Diagnostic | What to check |
| --- | --- |
| OAHUCLI001–003 | Tool execution, MSBuild evaluation, SDK and workload |
| OAHUCLI004–008 | Host configuration, restore, packages, versions and previews |
| OAHUCLI010–013 | JDK, Android SDK, device and Gradle |
| OAHUCLI014–016 | Swift project, Xcode and simulator |
| OAHUCLI017 | Generation failed without a coded build error |
| OAHUCLI022 | Arguments, project or target selection |
| OAHUCLI023–024 | Preview capture, catalog or fixture selection |
| OAHUCLI025–027 | Native render, missing screen or blank image |
| OAHUCLI028 | Gallery manifest, screenshots or output |

For a misspelled preview ID the CLI suggests a unique nearby fixture and a command scoped to the selected project. An ambiguous or distant match suggests listing previews. Neither case renders a substitute. Restore errors preserve the NuGet code and include guidance for missing sources, downgrades and conflicts. Review the dependency paths and source mapping before retrying. Suggested commands use shell quoting on Unix and PowerShell quoting on Windows.

The tool forwards coded build diagnostics. See the [OAHU diagnostic reference](diagnostics.md) for generator errors.

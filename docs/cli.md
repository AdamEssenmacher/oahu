# Check an OAHU project from the command line

The optional `AdamE.Oahu.Cli` tool helps you prepare a machine, see how a host is configured and refresh its native models. The application still builds with the .NET SDK on its own. Use the tool only in trusted projects. MSBuild evaluation loads the project's SDK and imports. Generation builds project references and can execute preview fixtures.

## Evaluate the full distribution

Extract `OAHU-0.1.0-cli.8.zip` in a fresh folder. Start with the included README for installation, a new dual-platform or single-platform app, and adoption of existing iOS and Android projects. Use the included local feed for matching packages. A tool-only install is sufficient for existing solutions with their own package sources.

## Install a local build

Use .NET SDK 11.0.101 or later in the 11.0 series. The tool is packaged independently of the runtime. To build it, run the following from the CLI worktree.

```sh
dotnet pack src/cli/AdamE.Oahu.Cli -c Release -o artifacts/cli -p:Version=0.1.0-cli.8
CLI_FEED="$PWD/artifacts/cli"
```

In the consuming solution, use your existing local tool manifest or create one with `dotnet new tool-manifest`. Set `CLI_FEED` to the absolute path of the directory containing the tool package. If NuGet source mapping restricts `AdamE.Oahu*` to a local feed, put the tool in that feed and use it as `CLI_FEED`.

```sh
dotnet tool install AdamE.Oahu.Cli --version 0.1.0-cli.8 --source "$CLI_FEED"
dotnet tool run oahu -- --help
```

After checking out a solution with a committed manifest, use `dotnet tool restore` with access to the same package source. For a tool installed on PATH, replace `dotnet tool run oahu` with `oahu` in the examples.

Run \`dotnet tool run oahu help <command>\` for options, platform restrictions and an example. Both \`help preview run\` and \`preview run --help\` describe the same command. For assembly generation use \`help generate native\`.

## Plan adoption in an existing application

```sh
dotnet tool run oahu init --project Shop.iOS --platform ios --version "$OAHU_VERSION" --dry-run --json
```

Select one existing application and an explicit platform. Provide the exact OAHU package version via `--version`, an existing `OahuVersion` property or a build package pin. The CLI package can have a different version. The plan uses evaluated project settings and the existing NuGet configuration. It does not restore or build.

For Shop.iOS and Shop.Android the conventions are sibling Shop.Contracts, Shop.Shared and Shop.Previews projects. Override them with `--contracts`, `--shared` and `--previews` using project files or directories relative to the current directory. Missing optional siblings are skipped. Review `data.init.state`, `changes` and `nextSteps`. A dry run writes no files.

### Apply the plan

Remove `--dry-run` to apply. If the deployment floor is below iOS 17 or Android API 28, review the warning and add `--raise-minimum` to accept that change. The tool preserves the original project contents and appends a framework-specific import. The imported file references the platform and build packages, ordinary project dependencies and Debug-only preview inputs. With central package management, missing pins go into the existing Directory.Packages.props. Resolve conflicting application-owned pins before proceeding.

Commit the project, any central package changes and `.oahu/<project>/<platform>/` beside the project. The folder contains setup.json and generated Oahu.props. Rerun the same command after changing inputs. The CLI checks for local edits to its generated settings before writing. OAHUCLI038 identifies conflicting or unreadable setup files. Restore and build separately after review.

See [SwiftUI integration](cli-init-ios.md) and [Compose integration](cli-init-android.md) for platform setup and first-screen instructions. The CLI leaves entry points and screen implementations in your hands. Android alignment is a separate explicit operation after restore.

### Optional coding agent guidance

```sh
dotnet tool run oahu init --project Shop.iOS --platform ios --agent-instructions --dry-run
dotnet tool run oahu init --project Shop.iOS --platform ios --agent-instructions
dotnet tool run oahu init --project Shop.iOS --platform ios --no-agent-instructions
```

Opt in to generate a project-specific AGENTS.md beside setup.json. The guide covers the selected framework, native module, references, screen conventions, generation and verification commands. The CLI adds a marked link to the existing root AGENTS.md and CLAUDE.md files. A CLAUDE.md importing @AGENTS.md already receives the link through that import. If neither exists, the tool creates AGENTS.md. The root is the nearest ancestor containing .git, falling back to the project directory.

Setup remembers the choice. Use `--no-agent-instructions` to remove managed guidance and its links. Keep your own guidance outside the generated file. The tool refuses unrecognized files at the guide path and changes to managed guide content. Review the dry run before applying changes to a shared repository.

## Check the machine or host

In a directory without a project or solution, use `doctor --platform ios` or `doctor --platform android` to check prerequisites before creating an app. In a solution, use these commands to include project checks.

```sh
dotnet tool run oahu doctor
dotnet tool run oahu doctor --project MyApp.Android
dotnet tool run oahu doctor --platform ios --json
```

The tool checks the SDK, workloads, referenced projects, host packages, generator and native runtime locations. It checks the [Android](getting-started-android.md) SDK, JDK, Gradle scripts and wrapper, or the [iOS](getting-started-ios.md) deployment target, Swift package, selected Xcode and SDK. Use the project’s normal build to verify the complete toolchain.

Each host has separate build, run and preview results. For instance, a missing simulator or disconnected Android device is a run warning. The device checks use `xcrun simctl list` or `adb devices`. No device boots and no application launches. Preview checks look for configured fixtures and captures. They do not render the UI.

When a selected application lacks a module and build package, doctor suggests an `init --dry-run` command. Set `OAHU_VERSION` to an exact runtime package version if the application has no pin. Use `versions --check` to investigate inconsistent packages and `versions --why` for a dependency path. If current Gradle evidence disagrees with an unambiguous binding version, review the suggested `--align-android --dry-run` plan. These checks never apply a plan or invoke Gradle.

## Inspect a solution

```sh
dotnet tool run oahu inspect
dotnet tool run oahu inspect --project MyApp.slnx --configuration Release --json
dotnet tool run oahu inspect --project MyApp.iOS --framework net11.0-ios
```

By default, the tool selects the single solution in the current directory, or a single C# project if there is no solution. Use `--project` with a directory, a project, a `.sln` or a `.slnx` to disambiguate. Solution inspection considers iOS and Android projects that reference the OAHU build package or declare an OAHU native module. Filter by platform or target framework. The default configuration is Debug.

Inspection uses MSBuild evaluation and reads existing files. It never runs restore, compilation or generation. It reports evaluated references and module settings, expected output paths, resolved OAHU packages, preview captures and native build evidence for the selected configuration and runtime identifier.

Restore evidence can be missing, unreadable, ambiguous, stale or present. The CLI checks the project path, framework, selected runtime identifier, direct package requests, restore errors and timestamps of the project and version settings. It includes each matching restore target. Android inspection also reads the screen module's direct dependencies from the selected build's `module.pom`, when available. Changes to common Gradle inputs can mark this evidence stale. Presence alone cannot establish freshness. A native log or AAR only shows that the file exists. Run the generation check to compare generated sources.

## Report versions

```sh
dotnet tool run oahu versions
dotnet tool run oahu versions --platform android --configuration Release --json
```

The command reads the selected hosts without restoring, building or running Gradle. Each entry in `data.targets` includes the evaluated host and its requested packages, restore evidence, resolved OAHU packages with their target names and native runtime provenance. The Swift version comes from the restored iOS package only when the configured XCFramework folder matches it. A custom folder can have an unknown version. Android lists direct Maven dependencies from the last matching build. A warning flags incomplete evidence.

### Check consistency after a build

```sh
dotnet tool run oahu versions --check --json
```

Run after building the selected configuration. This read-only check exits 1 for unusable restore evidence, missing or inconsistent OAHU packages across hosts or runtime identifiers, unverifiable native runtimes and unsupported deployment targets. It also requires current Gradle evidence for enabled Android screen modules. It compares direct Maven versions in the POM with the runtime and exact `artifact_versioned` tags on restored Xamarin binding packages. Unmapped third-party artifacts are outside the comparison. Use `data.consistent` and diagnostics for automation. OAHUCLI030 covers Gradle evidence, OAHUCLI031 deployment targets and OAHUCLI032 Android binding metadata or version conflicts.

### Trace a NuGet dependency

```sh
dotnet tool run oahu versions --why AdamE.Oahu --json
```

A package ID matches case-insensitively. For each matching restore target, `data.paths` contains one shortest path from the host's direct packages or project references. Each step includes the requested range, resolved version and library type. Missing paths and stale assets produce warnings. The trace never restores packages.

### Trace Android dependencies

```sh
dotnet tool run oahu versions --why androidx.compose.ui:ui --platform android
dotnet tool run oahu versions --why Xamarin.AndroidX.Compose.UI --json
```

For a Maven coordinate or a mapped Android binding, the CLI runs the project's Gradle wrapper with `dependencyInsight --offline` against the debug or release runtime classpath. Use trusted projects only. This executes Gradle build scripts and may update caches. The wrapper itself may download a missing Gradle distribution. Build first to prepare local dependencies.

`data.android` includes exact binding metadata, possible matches inferred from packaged AAR names, the direct version in the last POM and each module's live Gradle report. Selection reasons and constraints appear in Gradle's own output. Missing paths (OAHUCLI033) or unavailable Gradle insight (OAHUCLI034) leave partial results with warnings.

### Align Android screen modules

Restore after changing project dependencies. Preview the plan before writing files.

```sh
dotnet restore MyApp.Android
dotnet tool run oahu versions --project MyApp.Android --align-android --dry-run --json
dotnet tool run oahu versions --project MyApp.Android --align-android
dotnet build MyApp.Android
dotnet tool run oahu versions --project MyApp.Android --check
```

The command reads restored Xamarin package metadata for all selected Android targets. It never runs Gradle or restore. `data.alignment.modules` lists the Maven constraints and their source packages. `data.alignment.changes` lists the planned file changes. A dry run leaves the files untouched.

Alignment writes `oahu-host-versions.gradle` next to each module's Kotlin or Groovy build script. It appends one apply statement to the build script when needed. Commit both files. The constraints set minimum versions for dependencies already present. Gradle can still select a higher version. Run `versions --why group:artifact` to investigate a difference. For an intentionally managed binding, use `<OahuIgnoreAndroidDependencyVersion Include="Xamarin.Example" />` in a project item group. This excludes the package from alignment and Maven comparison.

Resolve stale assets, conflicting versions and local edits to generated scripts before rerunning. The CLI checks all selected modules before writing and replaces files individually. Review the diff if an I/O failure interrupts a write. Dependency lock files are left untouched. After a lock warning, review the affected version and refresh the appropriate Gradle locks. A successful build can leave an unchanged POM's timestamp intact, so the CLI also checks the corresponding Gradle log for a successful handback.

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
| OAHUCLI030–032 | Gradle evidence, deployment targets and binding versions |
| OAHUCLI033–034 | Missing dependency path or unavailable Gradle insight |
| OAHUCLI035–037 | Conflicting constraints, file ownership or dependency locks |
| OAHUCLI038 | Existing project or managed initialization files |

For a misspelled preview ID the CLI suggests a unique nearby fixture and a command scoped to the selected project. An ambiguous or distant match suggests listing previews. Neither case renders a substitute. Restore errors preserve the NuGet code and include guidance for missing sources, downgrades and conflicts. Review the dependency paths and source mapping before retrying. Suggested commands use shell quoting on Unix and PowerShell quoting on Windows.

The tool forwards coded build diagnostics. See the [OAHU diagnostic reference](diagnostics.md) for generator errors.

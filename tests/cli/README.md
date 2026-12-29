# Exercise the installed CLI

From the CLI worktree, run `python3 tests/cli/check.py` with Python 3.9 or later and the .NET 11 SDK. It packs and installs the tool to a temporary path with spaces, uses hand-written projects, checks machine-readable output and exit codes, and exercises missing prerequisites. It also builds a gallery from a saved batch and checks escaping, missing images, malformed manifests and preservation of existing pages. It leaves your local manifest and global tool collection alone.

The suite also runs `initialization.py`. It checks project discovery, dry runs, package pins, native file collisions, safe reruns and opt-in guidance. The native tests adopt stock .NET applications and check generation using the selected workloads.

The suite includes `versions.py` for restore evidence, version checks, dependency paths, Android mappings, Kotlin and Groovy script edits, conflicts and lock warnings. To run just these tests against a built CLI, pass the absolute executable path to `python3 -B tests/cli/versions.py`.

To test real native generation, use the separately packed template nupkg and matching local runtime feed. Set `TEMPLATE` and `FEED` to their absolute paths. Use one or both platform names depending on the installed workloads. Set JAVA_HOME and ANDROID_HOME for Android. Use a Mac with Xcode for iOS.

```sh
python3 tests/cli/check.py --template "$TEMPLATE" --feed "$FEED" --native ios android
```

The test generates a solution outside the checkout, inspects it before restore, checks missing output, generates sources, edits a generated model, checks drift, then renames the contract to exercise stale files. It verifies both generation and the non-writing check via the host's own build package. Use a matching AdamE.Oahu.Build package to compare checks with actual writes, or pass `--legacy-build` to check compatibility with a package that predates write reports. The test also emits both languages directly from the compiled contract assembly. No emulator or simulator needs to be running for the generation checks.

Add `--render` to exercise the selected native renderers. Install their prerequisites first. The simulator lifecycle test uses a fake inventory and a temporary lock directory. The iOS render test uses the managed OAHU Preview simulator (or an explicit `--device <UDID>`) and requests shutdown after each command. The Android test runs under Robolectric. Each test checks a single dark render and a batch of two light fixtures, including metrics, separate logs, the portable manifest and the resulting gallery. It also verifies that an unknown ID leaves an existing PNG untouched and a close typo suggests a scoped command. The basic suite exercises restore diagnostics through an MSBuild fixture without contacting a failing feed. Use only the platforms implemented on the branch under test.

## Build the evaluation ZIP

On macOS with the build prerequisites for both native platforms, run `python3 src/cli/pack-preview.py`. The script builds Swift XCFrameworks, both hosts, core, testing, build, the CLI and the separate templates. The default template commit is pinned to the separate templates branch. Fetch that branch if needed, or pass `--templates-ref` with a trusted local revision. No checkout is changed. The output is `artifacts/cli/OAHU-0.1.0-cli.8.zip`. This is separate from runtime release automation.

Use `--version 0.1.0-cli.9` for a subsequent local preview. To package already tested files without rebuilding, use `--packages PATH` with the template nupkg at the root and the six tool and runtime nupkgs under `feed/`. The script checks package identities and versions, the app template pin and the tool contents. It only includes the selected packages and guides. Extract the archive and check `SHA256SUMS` before testing.

## Verify a distribution

Run `python3 tests/cli/distribution.py artifacts/cli/OAHU-0.1.0-cli.8.zip` to check the manifest, package selection and preservation of an existing ZIP when an input has the wrong identity.

Pass `--tool-package /absolute/path/AdamE.Oahu.Cli.VERSION.nupkg` to install the exact package under test from an isolated source. Run with the template and feed from the same distribution. Add `--native-only` to repeat just the mobile portion. For compatibility testing, use an older template and its matching feed with the new CLI and `--legacy-build`.

With `--render` the test builds each template host and verifies its resolved dependencies. Selecting both platforms also renders the two fixtures on each platform into one gallery and checks the four entries and embedded images. For each adopted stock application the test copies a counter screen from the template, builds the host, checks versions, renders a fixture and removes the optional guidance. It verifies that the original C# startup files remain unchanged. The iOS workflow requires simulator builds and the Android workflow requires the local SDK, Gradle and Robolectric dependencies.

The CLI project and package are separate from the runtime solution and preview release inventory. See the [command guide](../../docs/cli.md).

# Exercise the installed CLI

From the CLI worktree, run `python3 tests/cli/check.py` with Python 3.9 or later and the .NET 11 SDK. It packs and installs the tool to a temporary path with spaces, uses hand-written projects, checks machine-readable output and exit codes, and exercises missing prerequisites. It leaves your local manifest and global tool collection alone.

To test real native generation, use the separately packed template nupkg and matching local runtime feed. Set `TEMPLATE` and `FEED` to their absolute paths. Use one or both platform names depending on the installed workloads. Set JAVA_HOME and ANDROID_HOME for Android. Use a Mac with Xcode for iOS.

```sh
python3 tests/cli/check.py --template "$TEMPLATE" --feed "$FEED" --native ios android
```

The test generates a solution outside the checkout, inspects it before restore, checks missing output, generates sources, edits a generated model, checks drift, then renames the contract to exercise stale files. It verifies both generation and the non-writing check via the host's own build package. No emulator or simulator needs to be running for the generation checks.

Add `--render` to exercise the selected native renderers. Install their prerequisites first. The iOS test uses the OAHU Preview simulator and requests shutdown after each render. The Android test runs under Robolectric. Each test checks the output file, metrics, light and dark appearances, and verifies that an unknown ID leaves an existing PNG untouched. Use only the platforms implemented on the branch under test.

The CLI project and package are separate from the runtime solution and preview release inventory. See the [command guide](../../docs/cli.md).

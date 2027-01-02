# The hosts branch

This branch carries every host Oahu has, so that one app can pin a single commit and build for each of them. It is an integration branch: no work starts here, and it is not proposed for `main`. Each host still lands on its own branch, and this one is made again from them when they move. Two hosts are not on their branches yet: each is a stack of open pull requests, and the top of the stack is merged here.

## What it merges

The branches are merged in this order, each into the result of the ones before it.

| Branch | Commit | What it brings |
| --- | --- | --- |
| `main` | `c06c8c83d5ff7f835c8a01e2d8716b1115efd234` | The core, the generator, and the iOS and Android hosts |
| `macos` | `65003a411a0c4d7c67581e3beb93307aca716a81` | The macOS host, and the source it shares with the iOS host in `src/hosts/apple` |
| `gnome` | `760ef2b9265cff09980f4a8d7b7af22833e18e39` | The GTK host and the Vala emitter |
| `kde` | `923ae678a1fff21e20778cdee7c1e421a3d1b97c` | The Qt host and the Qt emitter |
| `windows` | `f26bad8ab49cce8fff3f6ae3aafd267d556dc3f0` | The WinUI host |
| `agent/terminal-sample` | `c37e39c65d94f39fd30133d7a0b5d4684bb0b29d` | The Terminal.Gui host, its tests and the first terminal sample |
| `agent/react-bindings` | `78c59e301e3dcddfcfc04646cdfc703baae16b01` | The TypeScript runtime and emitter, the web host for .NET on WebAssembly, the React bindings and the FirstReact sample |

`agent/terminal-sample` is the top of pull requests 1184, 1185 and 1186, which are proposed for the `terminal` branch. `agent/react-bindings` is the top of pull requests 1181, 1188, 1194 and 1195, which are proposed for the `react` branch. None of the seven is merged or has a human review, and the `terminal` and `react` branches hold nothing of their hosts yet. When a stack changes or lands, this branch is merged again from it.

The `blazor-host` branch is not merged. `main` has moved on by two commits, to `213d3669`, which change the iOS reference app and its test; they are not merged here.

## What differs from the branches

Each merge commit lists the files that conflicted and how each was resolved. In short:

- **Scripts from `macos`.** Three scripts keep the form `macos` gave them. `oahu-swift-build.sh` takes the platform as its third argument, where `main` takes xcodebuild's destination, and the Swift targets that call it come from `macos` with it. `build-xcframeworks.sh` takes `macos` as an optional third argument and `tests/ios/select-xcode.sh` an optional platform, so what `main` passes to those two still works.
- **One generator for five languages.** `gnome`, `kde` and the React stack each added a language to the native code generator. Here it has all of them: `kotlin`, `qt`, `swift`, `typescript` and `vala`. The Qt emitter keeps the IDs `OAHU500` to `OAHU549`, the Vala emitter `OAHU550` to `OAHU599` and the TypeScript emitter `OAHU600` to `OAHU649`. The web host's build check is `OAHU268`, which no other branch merged here uses. TypeScript is asked for by its folder alone, and the other four by a folder and a name.
- **One package check for three feeds.** `tests/release/check_packages.py` takes `--gtk`, from `gnome`, for the GTK host's own feed, or `--release`, from the terminal stack, for a release candidate's feed, and not both. With neither, the feed is what the solution packs, and must hold the Terminal.Gui host. `tests/release/test_check_packages.py` has one test more than the terminal stack's, of a GTK feed.
- **Two roadmap sections with the same numbers.** The terminal stack numbers its milestones 55 to 60 and the React stack 55 to 59, because each was written without the other. Both sections are here as written. A source comment that names milestone 56 means the TypeScript emitter.
- **One commit that is no merge.** The test that reads `docs/child-screens.md` fails on `gnome` and on `kde` as they are: each page has a second block that names `OahuScreens`, and the `kde` page has a block of QML. The commit after the merges makes the page show the Linux call once and the test expect it.

The documents are merged, not rewritten. A page that says "on the `gnome` branch", "on the `windows` branch", "on the `terminal` branch" or "on the `react` branch" describes the host that branch brought here, and each roadmap section still says on which branch its work lands. The README's link to the terminal guide is to the `terminal` branch, where the page is not yet; here it is [docs/getting-started-terminal.md](docs/getting-started-terminal.md).

## What was checked

On an Apple silicon Mac with Xcode 27.3, the .NET SDK 11.0.101, Node 20.20 and Google Chrome 159.

At the merge of the React stack, the commit before this file last changed:

- The solution builds with no warning and the format check passes. Its 12,554 tests pass or are skipped, 63 of them skipped: the portable WinUI tests, the Terminal.Gui host's 51 unit and 21 conformance tests and the web host's 45 among them. The solution packs, and `tests/release/check_packages.py` accepts the packages. The release scripts' 38 tests pass.
- The Terminal.Gui host's fault driver passes its three faults in a pseudo-terminal, and `tests/terminal/run-guide.sh` builds the first terminal sample from the packed packages, in Debug and with Native AOT, and uses both.
- The TypeScript runtime's `npm run check` passes, with 761 tests. The emitter's conformance package passes its format check, compiles the generated TypeScript alone and passes 136 tests. The React bindings pass their format check, lint, build and 46 tests.
- `tests/web/host-conformance/run-conformance.sh` publishes the web host's conformance app and passes its 9 tests in headless Chrome. `samples/FirstReact/run-check.sh` builds the sample, passes its 4 tests in headless Chrome, and sees a build with WebAssembly threads refused with `OAHU268`.
- In a Linux arm64 container, under Xvfb, every step of the GTK workflow passes: the packages, the standalone counter, the loop, conformance, the planner in Debug and Native AOT, editing and previews.
- In a Linux arm64 container, offscreen, every step of the Qt workflow's first job passes: conformance, editing, previews, the packaged counter, and the planner in Debug and Native AOT.

At the commit before the two stacks were merged, and not again since, because the two merges change nothing under `src/swift`, `src/hosts`, `src/macos`, `src/ios` or `src/android`, and in `src/core` only a comment:

- The macOS XCFrameworks build and pass their checks. The macOS host smoke app builds for Apple silicon and passes, with its three launches that must end the process.
- The iOS XCFrameworks build and pass their checks. The iOS host smoke app builds with warnings as errors and passes on a simulator.
- The Android host smoke app builds for `android-arm64`.

Not checked: anything on Windows beyond the portable tests, so no XAML, no window, no Native AOT and no console window there; the Terminal.Gui host and the web pieces on Linux from this tree, which their own stacks checked; a real terminal emulator; any browser other than Chrome; the Android apps on an emulator; the Intel macOS app; Linux on x64; a Plasma or GNOME desktop session. The workflows in `.github/workflows` do not run on a push to this branch.

# The hosts branch

This branch carries every host Oahu has, so that one app can pin a single commit and build for each of them. It is an integration branch: no work starts here, and it is not proposed for `main`. Each host still lands on its own branch, and this one is made again from them when they move.

## What it merges

The branches are merged in this order, each into the result of the ones before it.

| Branch | Commit | What it brings |
| --- | --- | --- |
| `main` | `c06c8c83d5ff7f835c8a01e2d8716b1115efd234` | The core, the generator, and the iOS and Android hosts |
| `macos` | `65003a411a0c4d7c67581e3beb93307aca716a81` | The macOS host, and the source it shares with the iOS host in `src/hosts/apple` |
| `gnome` | `760ef2b9265cff09980f4a8d7b7af22833e18e39` | The GTK host and the Vala emitter |
| `kde` | `923ae678a1fff21e20778cdee7c1e421a3d1b97c` | The Qt host and the Qt emitter |
| `windows` | `f26bad8ab49cce8fff3f6ae3aafd267d556dc3f0` | The WinUI host |

The `blazor-host` branch is not merged.

## What differs from the branches

Each merge commit lists the files that conflicted and how each was resolved. In short:

- **Scripts from `macos`.** Three scripts keep the form `macos` gave them. `oahu-swift-build.sh` takes the platform as its third argument, where `main` takes xcodebuild's destination, and the Swift targets that call it come from `macos` with it. `build-xcframeworks.sh` takes `macos` as an optional third argument and `tests/ios/select-xcode.sh` an optional platform, so what `main` passes to those two still works.
- **One generator for four languages.** `gnome` and `kde` each added a language to the native code generator. Here it has both: `kotlin`, `qt`, `swift` and `vala`. The Qt emitter keeps the IDs `OAHU500` to `OAHU549`, and the Vala emitter `OAHU550` to `OAHU599`.
- **One commit that is no merge.** The test that reads `docs/child-screens.md` fails on `gnome` and on `kde` as they are: each page has a second block that names `OahuScreens`, and the `kde` page has a block of QML. The commit after the merges makes the page show the Linux call once and the test expect it.

The documents are merged, not rewritten. A page that says "on the `gnome` branch" or "on the `windows` branch" describes the host that branch brought here, and each roadmap section still says on which branch its work lands.

## What was checked

On an Apple silicon Mac with Xcode 27.3 and the .NET SDK 11.0.101, at the commit before this file:

- The solution builds and the format check passes. Its tests pass, the portable WinUI tests among them. The solution packs, and `tests/release/check_packages.py` accepts the packages.
- The macOS XCFrameworks build and pass their checks. The macOS host smoke app builds for Apple silicon and passes, with its three launches that must end the process.
- The iOS XCFrameworks build and pass their checks. The iOS host smoke app builds with warnings as errors and passes on a simulator.
- The Android host smoke app builds for `android-arm64`.
- In a Linux arm64 container, under Xvfb, every step of the GTK workflow passes: the packages, the standalone counter, the loop, conformance, the planner in Debug and Native AOT, editing and previews.
- In a Linux arm64 container, offscreen, every step of the Qt workflow's first job passes: conformance, editing, previews, the packaged counter, and the planner in Debug and Native AOT.

Not checked: anything on Windows beyond the portable tests, so no XAML, no window and no Native AOT there; the Android apps on an emulator; the Intel macOS app; Linux on x64; a Plasma or GNOME desktop session. The workflows in `.github/workflows` do not run on a push to this branch.

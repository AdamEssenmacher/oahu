# Build your first GTK screen on Linux

The experimental `gnome` branch connects C# view models to GTK 4 through
generated Vala classes. Start with the [counter](../samples/GtkCounter).
It uses plain GTK. The [reference planner](../samples/ReferenceApp/GNOME)
adds libadwaita, child screens and local storage.

## Install the tools

Use a Linux x64 or Arm64 desktop and the matching .NET SDK selected by
[global.json](../global.json). The examples here use .NET 11.0.101. Build on
the target architecture. The host checks the SDK and runtime identifier before
generating the native library.

On Ubuntu 24.04, install the GTK development files, Vala compiler, Meson,
Ninja, C compiler and Native AOT prerequisites.

```sh
sudo apt-get update
sudo apt-get install build-essential clang zlib1g-dev pkg-config valac meson ninja-build libgtk-4-dev
```

On Fedora 45, use the following packages.

```sh
sudo dnf install gcc clang zlib-ng-compat-devel pkgconf-pkg-config vala meson ninja-build gtk4-devel
```

Check that `dotnet --version`, `valac --version`, `meson --version`,
`ninja --version` and `pkg-config --modversion gtk4` all work.
Meson 1.1 or newer reads the starter's `meson.options`.

## Build outside the checkout

Run these commands in Bash from the repository root. The local feed contains
three matching NuGet packages. The copied app needs no repository targets
or project references back into Oahu.

```sh
work=$(mktemp -d)
bash tests/gtk/pack.sh "$work/feed"
cp global.json samples/GtkCounter/{Directory.Packages.props,NuGet.config} "$work/"
cp -R samples/GtkCounter/{App,Shared} "$work/"
cd "$work"
dotnet build App -c Debug
./App/bin/Debug/net11.0/App
```

The window starts at **41**. Choose **Increment** to see **42**, then
**Reset** to return to **41**. Close the window to exit.

| Package | Where it goes | What it supplies |
| --- | --- | --- |
| `AdamE.Oahu` | Shared library | Contract types, analyzer and generated C# exporter |
| `AdamE.Oahu.Gtk` | Linux app | Managed GLib host, GTK targets and Vala runtime sources |
| `AdamE.Oahu.Build` | Linux app, direct reference with `PrivateAssets="all"` | Model generator and preview capture tool |

The [NuGet configuration](../samples/GtkCounter/NuGet.config) resolves
`AdamE.Oahu*` only from `feed/`. Other packages come from NuGet.org.
[Directory.Packages.props](../samples/GtkCounter/Directory.Packages.props)
pins all three Oahu packages to the same version. The default is
`0.0.0-local`. When testing another build, give it a new version or start
with a fresh directory so NuGet cannot reuse an older copy.

## Follow a click

1. [Counter.cs](../samples/GtkCounter/Shared/Counter.cs) defines an
   `[OahuContract]` with a count state and two commands. The C# implementation
   owns the count.
2. [Program.cs](../samples/GtkCounter/App/Program.cs) calls
   `OahuScreens.Run` on the Linux main thread and opens the contract with
   `OahuScreens.Open<ICounterViewModel>(new Counter())`.
3. [counter.vala](../samples/GtkCounter/App/counter.vala) exports
   `oahu_gtk_lookup`. It matches the generated contract name, returns the
   generated hash and supplies a model factory and window presenter.
   The host checks the hash and replays the current state before presentation.
4. The window binds the model's `count` property to the label and connects
   `clicked` to `model.increment`. The C# command updates the state and
   the generated model notifies GTK. Closing the last window requests exit.

## How the build works

The [app project](../samples/GtkCounter/App/App.csproj) sets
`OahuGtkProject` to the Meson source directory and `OahuGtkNamespace`
to `FirstScreen`. Use an uppercase initial for each part of a Vala namespace.
The GTK package imports its [targets](../src/gtk/AdamE.Oahu.Gtk/buildTransitive/AdamE.Oahu.Gtk.targets)
automatically. No manual import or installed Oahu command is needed.

The generator writes `CounterViewModel.vala` under
`App/obj/Debug/net11.0/gtk/generated`. The targets pass the directory containing
`models.txt` and `previews.txt` through the `oahu` Meson option.
[meson.build](../samples/GtkCounter/App/meson.build) reads the model list
and compiles those sources and the window into `liboahu-gtk.so`. The
package supplies the runtime as source for the system's GTK installation.
MSBuild copies the resulting library beside the app.

Use `dotnet msbuild App/App.csproj -t:OahuCheckNative` to check the generated
output. For text editing, opt in with `<OahuGtkEditing>true</OahuGtkEditing>`.
The [GTK notes](../tests/gtk/README.md) cover child mounts, keyed rows, awaited
calls and the separate native preview executable.

## Publish and deploy

From the copied starter, publish on the target Linux architecture.

```sh
dotnet publish App -c Release -o publish
ldd publish/liboahu-gtk.so
./publish/App
```

Release enables Native AOT. Deploy `App` and `liboahu-gtk.so` together.
Keep debug symbols for diagnostics. The destination needs compatible GTK 4,
GLib and other system libraries shown by `ldd`. It can run the published app
without the .NET SDK, Vala, Meson or Ninja. Debug needs the .NET runtime.

If Meson cannot find GTK, check `pkg-config --modversion gtk4` on the build
machine. If a VM lacks graphics acceleration, try `GSK_RENDERER=cairo`.
For a stale provider, clean and rebuild the managed and native parts together.
Use a package cache path without spaces for the Native AOT linker.

## Run the GNOME planner

Install `libadwaita-1-dev` on Ubuntu or `libadwaita-devel` on Fedora.
The [planner](../samples/ReferenceApp/README.md#run-on-gnome) declares
GTK 4.12 and libadwaita 1.5 as its build requirements. From the original
checkout, run the following command.

```sh
bash tests/gtk/planner.sh Debug --run
```

The script builds a versioned local feed and restores the same three packages
for the planner and its shared projects. Open **Studio → Agenda** and complete
**Check the proof**. Wait for **Changes saved**, close the app and run it
again. Reopen the task to restore the total from 120 to 180 minutes.

## Verify a local build

From the checkout, `bash tests/gtk/package.sh` copies the starter to a
temporary directory, checks the restored package bytes and Vala source paths,
runs the Debug app and runs the Native AOT executable with only its native
library beside it. To check an existing feed, pass its directory and version
as the two arguments. The [planner checks](../tests/gtk/README.md#verify-the-gnome-planner)
use separate test files for restart and recovery.

## Tested versions

The oldest versions we tested were GTK 4.14.5 for the starter and GTK 4.14.5
with libadwaita 1.5.0 for the planner. Earlier versions remain unverified.
All builds below used .NET SDK 11.0.101 and ran with the Cairo renderer.

| Linux environment | GTK / GLib | libadwaita | Vala / Meson / Ninja |
| --- | --- | --- | --- |
| Ubuntu 24.04 on [native x64](https://github.com/AdamEssenmacher/oahu/actions/runs/52628016457/job/162858971759) and [native Arm64](https://github.com/AdamEssenmacher/oahu/actions/runs/52628016457/job/162858971243), Xvfb | 4.14.5 / 2.80.0 | 1.5.0 | 0.56.16 / 1.3.2 / 1.11.1 |
| Fedora 45 Arm64 in UTM, GNOME 51 on Wayland | 4.24.2 / 2.90.1 | 1.10.0 | 0.56.19 / 1.12.1 / 1.13.2 |

The Ubuntu jobs built and ran the counter before installing libadwaita.
Both the counter and the planner ran in Debug and Native AOT on each
architecture. The starter also ran on Fedora and Ubuntu Arm64 from the same
three packages built on macOS. On Fedora, the six planner screenshots matched
byte for byte across Debug and Native AOT.

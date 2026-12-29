# A first Qt Quick screen on Linux

Build a desktop counter with a C# view model and a Qt Quick window. **Increment**
changes 41 to 42. **Reset** restores 41. The sample uses the Qt Quick Controls supplied
by Qt. You can add Kirigami when you want KDE integration.

The `kde` branch packs an experimental host locally. Use one matching set of
`AdamE.Oahu`, `AdamE.Oahu.Build` and `AdamE.Oahu.Qt`. The Qt host has no public
NuGet release yet.

## Install the tools

Use a Linux Arm64 or x64 machine with the matching .NET 11 SDK (11.0.101 in
[this checkout](../global.json)). Build on the target architecture. Use a shared Qt
installation with its development files, QML tools and import modules, CMake 3.24
or later, Ninja and a C++20 compiler. Native AOT also needs Clang and zlib headers.

For example, with the SDK already installed on Fedora 45, install the build dependencies.

```sh
sudo dnf install cmake ninja-build gcc-c++ clang zlib-ng-compat-devel \
    qt6-qtbase-devel qt6-qtdeclarative-devel google-noto-sans-fonts
```

## Run outside the checkout

From the root of the `kde` checkout, create a fresh folder and a private package feed.
The destination needs only the starter files and the packages. You can also copy that
folder to another Linux machine before building.

```sh
demo=$(mktemp -d /tmp/oahu.XXXXXXXX)
bash tests/qt/pack.sh "$demo/feed"
cp -R samples/QtCounter/App samples/QtCounter/Shared \
    samples/QtCounter/Directory.Packages.props samples/QtCounter/NuGet.config "$demo/"
cd "$demo"
dotnet run --project App
```

The [NuGet configuration](../samples/QtCounter/NuGet.config) resolves the Oahu
packages from `feed/` and uses a local package cache under `obj/`. Other packages,
including the Native AOT toolchain, can come from NuGet.org. Start with a fresh
directory when repacking the same version.

SDK 11.0.101 split library paths at spaces in the NuGet cache during Native AOT
linking. If your sample directory contains spaces or you have an existing
`NUGET_PACKAGES` override, select a fresh cache before building.

```sh
export NUGET_PACKAGES="$(mktemp -d /tmp/oahu-packages.XXXXXXXX)"
```

If you received the prepared starter archive, extract it, change to the folder with
`App`, `Shared` and `feed`, and run `dotnet run --project App`.

## Follow the click

1. [Shared](../samples/QtCounter/Shared/Shared.csproj) references `AdamE.Oahu`.
   Its [contract and implementation](../samples/QtCounter/Shared/Counter.cs) expose
   `Count` as an `IOahuState<int>`. Enable nullable annotations in this project.
   The core package supplies the analyzer and the C# exporter.
2. [App](../samples/QtCounter/App/App.csproj) references Shared, `AdamE.Oahu.Qt`
   and `AdamE.Oahu.Build` directly. Mark the build package `PrivateAssets="all"`.
   The generator reads the referenced contract assembly before the app compiles.
   Keep the contract in the library so that assembly is available.
3. [Program.cs](../samples/QtCounter/App/Program.cs) starts the Qt event loop on the main
   thread with `OahuScreens.Run` and opens the counter through `OahuScreens.Open<ICounterViewModel>`.
   The [provider](../samples/QtCounter/App/screens.cpp) matches the contract, opens
   `Main` and passes the generated model as the window's required `counter` property.
4. [Main.qml](../samples/QtCounter/App/Main.qml) calls `window.counter.increment()`.
   The C# method updates the state. Qt reevaluates the label's binding to
   `window.counter.count` when the generated model reports the change.

### Connect CMake

`OahuQtProject` names the directory containing [CMakeLists.txt](../samples/QtCounter/App/CMakeLists.txt).
`OahuQtModule` must match the URI in `qt_add_qml_module`. The example uses
`.` for the project directory and `FirstScreen` for the module.
The package supplies two paths to CMake.

| CMake variable | How the app uses it |
| --- | --- |
| `OAHU_QT_RUNTIME` | `add_subdirectory("${OAHU_QT_RUNTIME}" runtime)` compiles the packaged C++ sources with your Qt installation. Link `oahu-qt-runtime` to the app library. |
| `GENERATED` | Include this directory and list `"${GENERATED}/CounterViewModel.h"` in the module sources so Qt registers the model for QML. |

Keep the shared library target named `oahu-qt` in the top-level build directory.
The build copies `liboahu-qt.so` next to the executable. The generated headers and
Ninja tree live in the project's intermediate directory, separate for each configuration
and runtime identifier. If you change the Qt installation, start with a fresh build tree.

## Publish and test

Run these commands from the starter directory on Linux.

```sh
dotnet publish App -c Release -o "$PWD/publish"
./publish/App
```

The starter enables Native AOT in Release. On a machine without a graphical session,
run the button check in each configuration.

```sh
export QT_QPA_PLATFORM=offscreen QT_QUICK_BACKEND=software QT_LOGGING_RULES="qml.info=true"
dotnet run --project App -- --check
./publish/App --check
```

Both commands print `Counter 41 42 41` and exit successfully. Return to a normal
desktop shell before launching the app interactively.

### What to deploy

- **Debug** uses the .NET 11 runtime. Keep the entire managed output directory together.
- **Native AOT** runs with `App` and `liboahu-qt.so` together. No .NET installation is
  required. Keep the system Qt libraries, QML modules, platform plugin, fonts and native
  dependencies available. The package contains the C++ sources and the host assembly.
  The application build compiles the bridge and embeds the app's QML.
- **Qt libraries** include Core, Gui, Widgets, Qml and Quick. The host uses
  `QApplication`. Install Quick Controls 2 and the QML imports `QtQuick`,
  `QtQuick.Controls` and `QtQuick.Layouts`, including their dependencies and the selected
  control style. On distributions that split QML modules, check for Templates, Window
  and Qml WorkerScript. Use the Wayland or XCB platform plugin for your session.
- **KDE** adds `org.kde.kirigami`, the `org.kde.desktop` controls style and Breeze icons.
  The [reference planner](../samples/ReferenceApp/README.md#run-on-kde) also uses Qt Test
  for its built-in checks. Fedora 45 supplies the desktop modules in `kf6-kirigami`,
  `kf6-qqc2-desktop-style` and `breeze-icon-theme`.

Build against compatible system libraries for the distribution you deploy to. Check
`ldd ./publish/liboahu-qt.so` for unresolved libraries. For missing QML modules, run with
`QML_IMPORT_TRACE=1`. For platform plugin errors, use `QT_DEBUG_PLUGINS=1`.

## Tested configurations

| System | Qt and Kirigami | Checks |
| --- | --- | --- |
| Fedora 45 Arm64 in UTM | Qt 6.12.1 | Qt Quick counter in a clean container without Kirigami, Debug and Native AOT |
| Fedora KDE 45 Arm64 in UTM | Qt 6.12.1, Kirigami 6.33 | KDE planner on Plasma Wayland, Debug and Native AOT |
| Fedora 45 on native x64 and Arm64 GitHub runners | Qt 6.12.1, Kirigami 6.33 | Qt Quick counter and KDE planner offscreen, Debug and Native AOT |
| Debian 13 on [native x64](https://github.com/AdamEssenmacher/oahu/actions/runs/52593184732/job/162739693323) and Arm64 | Qt 6.8.2, Kirigami 6.13 | Qt Quick counter offscreen and KDE planner on Plasma 6.3.6 with virtual X11, Debug and Native AOT |
| Ubuntu 26.04 x64 under Docker emulation on Arm64 | Qt 6.10.2, Kirigami 6.24 | Qt Quick counter and KDE planner offscreen, Debug and Native AOT |

The CMake minimum is Qt 6.8. The oldest patch tested is 6.8.2.
The [Linux workflow](../.github/workflows/qt.yml) runs the Debian desktop with
Plasma Shell, KWin and software rendering on Xvfb.

From the checkout, `bash tests/qt/package.sh` builds the starter in a temporary
directory and checks the restored package bytes, generated header, runtime path,
QML lint and both executables. Pass a feed and version to test an existing candidate.
For the [planner](../samples/ReferenceApp/KDE), run `bash tests/qt/planner.sh Debug`
and `bash tests/qt/planner.sh Release`. Set `QT_QPA_PLATFORM=wayland` inside a
Plasma session to see the planner checks. See the [Qt tests and API notes](../tests/qt/README.md)
for model types, mounted screens, input methods and previews.

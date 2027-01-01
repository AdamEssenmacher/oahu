# Oahu Qt Quick counter

This starter builds on Linux Arm64 and x64. It uses Qt Quick Controls and the
experimental Oahu Qt host. The prepared archive contains a local NuGet feed
with matching versions of AdamE.Oahu, AdamE.Oahu.Build and AdamE.Oahu.Qt.

Install the .NET 11 SDK, a C++20 compiler, CMake 3.24 or newer, Ninja and the
Qt 6 development files for Widgets, QML, Quick and Quick Controls. The package
checks ran with SDK 11.0.101 and Qt 6.10.2 and 6.12.1. Native AOT also needs
Clang and zlib development files. Allow NuGet.org for the SDK's publishing tools.

If you have a source checkout, start with `docs/getting-started-qt.md`
to pack the feed. If you have the starter archive, extract it into a new directory
and open a terminal in the folder containing `App`, `Shared` and `feed`.

```sh
dotnet run --project App
```

Click **Increment** to see 42. Click **Reset** to see 41 again.
Read [Shared/Counter.cs](Shared/Counter.cs) and [App/Main.qml](App/Main.qml) side
by side. [App/screens.cpp](App/screens.cpp) supplies the generated model to the window.

To publish a native executable, use a package cache with no spaces in its path.
The included NuGet configuration puts the cache in `obj/packages` unless you set
`NUGET_PACKAGES`. Use a fresh cache if you replace the local packages.

```sh
dotnet publish App -c Release -o "$PWD/publish"
./publish/App
```

Keep `App` and `liboahu-qt.so` together. The machine running them needs the system Qt
libraries, platform plugin and QML modules. For a quick check without a desktop, run

```sh
QT_QPA_PLATFORM=offscreen QT_QUICK_BACKEND=software ./publish/App --check
```

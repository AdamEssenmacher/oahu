# A first GTK screen

This is a standalone GTK 4 app for Linux x64 and Arm64. [Shared](Shared/Counter.cs)
declares the C# contract and implements the counter. [App](App/counter.vala)
uses a generated GObject model and GTK controls. It needs no libadwaita.

From the `gnome` checkout, install the [build prerequisites](../../docs/getting-started-gtk.md#install-the-tools)
and copy the starter into a fresh directory with a matching local feed.

```sh
work=$(mktemp -d)
bash tests/gtk/pack.sh "$work/feed"
cp global.json samples/GtkCounter/{Directory.Packages.props,NuGet.config} "$work/"
cp -R samples/GtkCounter/{App,Shared} "$work/"
cd "$work"
dotnet build App
./App/bin/Debug/net11.0/App
```

Choose **Increment** to change 41 to 42. **Reset** returns to 41.
Close the window, then try Native AOT.

```sh
dotnet publish App -c Release -o publish
./publish/App
```

Keep `App` and `liboahu-gtk.so` together. The target machine needs the GTK 4
runtime. Build on the same Linux architecture you will run on.

[NuGet.config](NuGet.config) maps Oahu packages to `feed/` and keeps the
package cache in `obj/packages`. For another local build, use a fresh directory
or choose a new version with `bash tests/gtk/pack.sh "$work/feed" VERSION`
and set `OahuVersion` in [Directory.Packages.props](Directory.Packages.props)
to match. The [full guide](../../docs/getting-started-gtk.md) covers the build,
the provider, deployment and the GNOME planner.

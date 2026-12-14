# Oahu reference app for iOS

[How do I show my first screen?](Guides/counter.md) Start with a counter whose value lives in C# and whose buttons and label are SwiftUI views.

[How do I put Oahu screens in tabs?](Guides/tabs.md) Share one task across two navigation stacks while preserving each tab's history.

[How do I settle typed text?](Guides/editing.md) Accept, transform and refuse proposals in title, multiline and search fields.

[How do I validate two secure fields?](Guides/password.md) Derive submit availability from two editables and keep focus and visibility native.

[How do I add a flyout or sidebar?](Guides/workspaces.md) Use a menu on iPhone, a sidebar on iPad and a custom drawer in Explore.

[How do I schedule a task?](Guides/schedule.md) Bind optional dates, clock times and elapsed durations across a daylight-saving change.

[How do I guard a draft in a sheet?](Guides/sheets.md) Compare a managed editor with a local filter sheet.

[How do I bind dependent controls?](Guides/controls.md) Refuse a toggle, round slider edits and reset a form from C#.

[How do I search and reorder a list?](Guides/collections.md) Share keyed rows with a favorites grid, drag to reorder, delete a selection and undo the deletion.

[How do I stop work when a view disappears?](Guides/cancellation.md) Cancel one awaited call while another finishes on the same screen.

[How do I refresh, cancel and report errors?](Guides/refresh.md) Await a specific refresh, handle late replies and count successful events independently.

[How do I reuse an existing view model?](Guides/adapters.md) Bind .NET properties, command availability and a replaceable observable collection to a settings form.

[How do I open a task from a link?](Guides/links.md) Open a workspace by key, guard a dirty edit and handle a missing task.

[How do I combine these pieces?](Guides/journey.md) Schedule a task, recover from a failed save, edit it from Favorites and delete it from Projects.

## Run the example

Use an Apple silicon Mac with the .NET 11 SDK, its iOS workload and the matching Xcode and simulator runtime. From the repository root, run

```sh
bash tests/ios/ReferenceApp/check.sh
```

This packs three local NuGet packages, builds an independent copy of the sample, publishes an unsigned Native AOT device build and runs the UI tests on a temporary simulator. The first line names the workspace containing the editable copy under `app/`. The script removes its simulator on exit and keeps the copy for you.

To interact with the app, start one iPhone in Simulator and run these commands from that workspace. They install the app on the booted simulator, replacing any previous installation of this sample.

```sh
xcrun simctl install booted app/iOS/bin/Release/net11.0-ios/iossimulator-arm64/ReferenceApp.app
xcrun simctl launch booted com.adamessenmacher.oahu.referenceapp
```

To try a change, edit the copy in `app/`, rebuild from the workspace with the command below and install again. The copy has its own NuGet configuration. Keep the adjacent candidate feed and package cache with it.

```sh
NUGET_PACKAGES="$PWD/packages" dotnet build app/iOS -c Release -r iossimulator-arm64
```

The [test instructions](../../tests/ios/README.md#reference-app) explain how to supply existing packages.

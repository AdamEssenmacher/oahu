# Oahu documentation

## Start with the planner

In the [reference app](../samples/ReferenceApp/README.md), complete a task in **Projects → Agenda** and reopen it from task detail. Both screens reflect the same change. The SwiftUI and Compose apps use the same C# rules for scheduling, completion and local storage.

- [Compare the SwiftUI button and Compose checkbox](../samples/ReferenceApp/README.md#one-action-in-two-native-screens) and follow the task key into C#.
- [See how the planner works](../samples/ReferenceApp/Guides/architecture.md) and run its tests without a mobile SDK.
- [Try the full planner journey](../samples/ReferenceApp/Guides/journey.md) across Projects and Favorites, including a failed save and retry.

## Build a first screen

The counter isolates the connection between a native control and C# state. Build it on [iOS](getting-started-ios.md), [Android](getting-started-android.md), [WinUI 3 (experimental)](getting-started-winui.md) or [in a terminal (experimental)](getting-started-terminal.md), then [test it without a device](getting-started-testing.md). On the `react` branch, which is experimental, [build it in React](getting-started-react.md), with the C# running as WebAssembly in the browser. For editing, validation and cancellation, [pick an example in Explore](../samples/ReferenceApp/README.md#explore-one-technique).

On Linux, [build the standalone GTK 4 counter](getting-started-gtk.md) from local
NuGet packages. The [GNOME planner](../samples/ReferenceApp/README.md#run-on-gnome)
uses libadwaita and the same C# task models as the mobile apps.

For Qt, [build a Qt Quick counter from local packages](getting-started-qt.md).
Then [run the planner on KDE](../samples/ReferenceApp/README.md#run-on-kde) or compare
the [same QML backed by a native C++ model and by Oahu](../tests/qt/README.md#try-the-kde-counter).

## Understand how it fits together

[How Oahu fits together](concepts.md) explains the six pieces of a screen, how a change travels between them and the words the reference pages use. Read it before the reference.

## Go deeper on one topic

- [Adapters](adapters.md): mapping an existing view model, or a store of one's own, to a contract, and testing the adapter.
- [A stack of child screens](child-screens.md): an example of a view model that pushes screens, drawn by the app's own navigation control.
- [App extensions](app-extensions.md): showing an Oahu screen in an iOS app extension, which kinds are tested, and the limits.
- [Previews](previews.md): preview fixtures written in C#, and the capture of what each one's screen first receives.

## Reference

- [Architecture](architecture.md): the design, the path of one change, the wire format and the fixed interface, the layers in build order, package boundaries and invariants.
- [Contracts](contracts.md): the vocabulary a contract is written in, the values it carries and the rules they follow.
- [The loop](loop.md): delivery turns, when they run and in what order, faults, and one loop per thread.
- [Wire format](wire-format.md): the bytes that carry values between C# and native code.
- [The contract model](contract-model.md): a contract as the generators read it, its native name and numbering, its canonical signature and the contract hash.
- [Diagnostics](diagnostics.md): every `OAHU` ID, what it reports, and the section that explains it.

## Project

- [Roadmap](roadmap.md): the order in which Oahu is being built, and what is done.
- [0.1.0-preview.1](https://github.com/AdamEssenmacher/oahu/releases/tag/v0.1.0-preview.1): the first preview, on NuGet as the five `AdamE.Oahu` packages. Its [notes](releases/0.1.0-preview.1.md) list what it supports and its known limitations.
- [Qualify and publish a preview](release.md) covers the installation checks, phone checklist and promotion workflow.
- [Milestone 12A plan](ios-reference-app.md) covers the iOS reference app, its acceptance tests and the how-to guides that ship with each example.

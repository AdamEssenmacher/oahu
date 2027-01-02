# Roadmap

Oahu is built in a planned order, so that each part lands on top of the parts it depends on. The [architecture](architecture.md) describes the design this order builds.

When considering new work, choose an interaction the change would affect and [compare it with the same interaction in a native app](architecture.md#evaluating-a-change). Identify the difficulty the seam adds and how the change would reduce it.

## How work lands

- Work lands in small pull requests. Each adds one discrete, named capability, with its tests and documentation, and `main` builds and passes its tests after every one.
- A milestone below is a grouping of related pull requests, not a pull request. Its pull requests are planned when the milestone starts, and the order within a milestone may shift.
- The first preview, [0.1.0-preview.1](https://github.com/AdamEssenmacher/oahu/releases/tag/v0.1.0-preview.1), was published on December 31, 2026, at the iOS and Android release gates (milestones 13 and 18).

A checked box means the work is merged to `main`.

## Repository

- [x] Build skeleton: solution, central package management, warnings as errors, public API tracking, trim and AOT analyzers
- [x] Continuous integration: build and test on Linux, Windows and macOS; format check; pack
- [x] Contribution and security guidance, and issue and pull request templates
- [x] Dependabot updates for GitHub Actions and NuGet
- [x] Architecture overview and roadmap

## The core

The core is the `AdamE.Oahu` package. Its milestones are the first seven [layers](architecture.md#layers), in the same order. None of them needs a device. The property-change adapter, also in `AdamE.Oahu`, is milestone 12, listed with the iOS milestones below.

- [x] **1. Wire format.** The reader and writer for every value kind: booleans, `int`, `long`, `double`, strings, instants, durations, enums, records, unions, nullable values and lists, and the limit on nesting depth. The format's test vectors, which every later implementation must pass. The first test project.
- [x] **2. Contract vocabulary.** `[OahuContract]`; the four stream interfaces, including the editable stream `IOahuEditable<T>`; keyed rows and list operations, and the encoding of a keyed-list batch; the no-value type `OahuUnit`; the list type `OahuList<T>` and structural equality for contract values; methods, what one may return and take and what calling one means; and the written rules a contract follows, for the interface, its members and their names, and its values, which the analyzer enforces.
- [x] **Color value.** Added to milestones 1 and 2 after they closed: the color type `OahuColor`, its four-byte encoding, `WriteColor` and `ReadColor`, and its test vectors.
- [x] **Day and time-of-day values.** Added to milestones 1, 2, 5, 6, 8 and 9 after they closed, and to the Kotlin runtime and emitter of milestones 15 and 16: `DateOnly` and `TimeOnly` as contract values, written `day` and `time` in a contract's signature, whose version went to 3; their encodings, `WriteDay`, `ReadDay`, `WriteTime` and `ReadTime`, and their test vectors; the Swift types `OahuDay` and `OahuTime`, and `java.time.LocalDate` and `java.time.LocalTime` in Kotlin. [Days and times of day](contracts.md#days-and-times-of-day) describes them.
- [x] **Bytes value.** Added to milestones 1, 2, 5, 6, 8 and 9 after they closed, to the Kotlin runtime and emitter of milestones 15 and 16, and to the test screen, with preview captures and catalogs tested to carry it: the type `OahuBytes` for binary data such as an image or a file's content, written `bytes` in a contract's signature, whose version went to 4; its encoding, `WriteBytes` and `ReadBytes`, and its test vectors; the analyzer's hint to declare `OahuBytes` for a `byte[]`, a `Memory<byte>`, a `ReadOnlyMemory<byte>` or an `OahuList<byte>`; Foundation's `Data` in Swift and the runtime's `OahuBytes` in Kotlin. [Bytes](contracts.md#bytes) describes it.
- [x] **3. Loop and sources.** `OahuLoop` and delivery turns; the state, editable, event and keyed-list sources; the option for an event source to hold what is published before its first observer, up to its capacity, dropping the oldest, and deliver it to that observer after a release in a later pass of the run loop; derived state; delivery order and what each stream kind delivers in a turn; the rule against changes off the UI thread; the test loop.
- [x] **4. Exporter.** Subscription and replay; forwarding to a sink; member dispatch; the delivery turn before an outermost native call returns; edit settlement; method failures and faults; cancellation when a screen closes.
- [x] **5. Contract model.** The model of a contract read from C# symbols; the canonical signature and the contract hash, with test vectors shared by everything that computes it.
- [x] **6. Analyzer and C# generator.** Diagnostics for contracts that cannot cross the seam; the generated exporter and its registration; the analyzer and generator packed into `AdamE.Oahu`. The package includes the analyzer, which reports the contract rules that [Diagnostics](contract-model.md#diagnostics) lists. The generator writes [each contract's exporter and registers its factory](contracts.md#the-generated-exporter) in the declaring assembly.
- [x] **7. Hosting.** The public surface a host builds on, in the `AdamE.Oahu.Hosting` namespace, except the app-facing `OahuMount` and `OahuMountState`, which are in `AdamE.Oahu`: exporter lookup; connecting a view model to a native screen, the contract check, containers and mounts, the teardown order, and reporting failures and faults; the test loop's stand-in mounts and native calls.

  A host can construct a [generated exporter](contracts.md#the-generated-exporter) directly from a view model, or select a contract interface and look up its registered exporter with `OahuExporter.Create<TContract>`, which creates a fresh exporter for that view model on the calling thread's loop. Selecting the interface lets the same model be shown through either of two contracts. Lookup refuses a contract with no registration, or with more than one, with an error that names it, on any thread, and otherwise throws `InvalidOperationException` on a thread with no Oahu loop. The caller owns the exporter until `CreateOwnedScreen` succeeds. The exporter's [`CreateScreen` method](architecture.md#the-wire-format-and-the-fixed-interface) checks the screen provider's contract hash before handing it the exporter, and refuses a mismatch with an error that names the contract and both hashes.

  `CreateOwnedScreen` makes the same check and returns an `OahuScreen<TScreen>`, which owns the native screen, its exporter and an optional host-owned resource. Disposing the owner, the exporter or the mount requests the same close, which runs each step once, in [teardown order](architecture.md#other-operations), even if one throws: a mount's removal, the native screen, the exporter, then the host's resource. On the owner, `CreateContainer` gives the host a platform controller. Alternatively, `RegisterMount` returns a platform-neutral `OahuMount` with the native registry's `Id`, a `State` and `Dispose`, and calls the host's `unregister` once: when the close is requested, or, if the close was requested before `register` returned, when the close runs. A close requested inside a native call, once registration has returned, calls `unregister` at once, so that once it has removed the registry entry the ID stops resolving, and runs the rest of the teardown in a later pass of the UI thread's run loop, or, if shutdown leaves no pass to run it, when the host calls `Dispose()` again on the UI thread, as [Teardown](architecture.md#other-operations) says.

  In the testing package, the test loop's `Mount<TContract>`, of a view model or of a factory that builds one with a scope, gives a view model that composes child screens a real `OahuMount` with no native screen, and `RunAsNativeCall` runs code inside a native call, as [Child screens in a test](loop.md#child-screens-in-a-test) says. The analyzer's `OAHU100` warns where `OahuExporter.Create`, the test loop's `Mount`, or any method that marks its type parameter `[OahuContractLookup]`, as a host's own lookup methods do, infers a view-model class that has no exporter registration.

  The [generated-exporter integration tests](../tests/analyzers/AdamE.Oahu.Generated.Tests/ScreenContractTests.cs) exercise lookup through real generated registration: a container's controller receives the checked handle, and dismissal ends delivery; disposing a mount calls `unregister` once, and its ID is removed before native close; a stale provider hash starts no native creation, leaves the exporter with the caller and refuses it for good, and a new exporter with the matching provider passes itself to the owner; each selected contract gets its own exporter name and hash. The [lookup tests](../tests/core/AdamE.Oahu.Tests/Hosting/ExporterLookupTests.cs) check that an unregistered contract is refused with an error that names it, on a loop thread and on a thread with no loop. In continuous integration, the [registration probe](../tests/analyzers/RegistrationProbe) checks that lookup survives full trimming and Native AOT on Linux, full trimming in an Android app run on an emulator, and full trimming in an iOS app run on a simulator, with its NativeAOT device build compiled; see [iOS simulator checks](../tests/ios/README.md).

## iOS

These milestones add the Swift side and the iOS host. The first preview packages shipped at the release gate, for iOS 17 and later. They are planned in small pull requests the same way.

- [x] **8. Swift runtime.** The Swift reader and writer, passing the format's test vectors; the fixed interface; the connection; events and keyed lists; the preview port; the SwiftUI container; the mount registry, which issues each mount a positive `long` ID that it never issues again within the process, and the mount view, whose new placement of an ID that is not registered, never or no longer, draws nothing, while a placement that already resolved its ID keeps what it resolved, so an outgoing destination can finish its exit; text editing; the runtime and the SwiftUI library, each built as an XCFramework for device and simulator. A keyed-list conformance test sends a valid first operation and an invalid second operation. It checks that the screen sees no change and the port receives one fault report before Swift stops. The report identifies the second operation and gives the list size after checking the first, as [Batches](contracts.md#batches) requires. Adds Swift package tests to continuous integration, on the build machine first and on a simulator when the SwiftUI parts land.

  The [Swift package](../src/swift/OahuRuntime) reads and writes every part of the wire format: variable-length integers, counts, booleans, signed integers, doubles, strings, instants, durations, colors, nullable values, lists, enums, records, unions, keyed-list batches and the nesting depth limit. Its tests run on macOS against every [shared wire vector](../tests/conformance/wire-format) that a Swift string can hold. It also declares the [port and sink protocols](architecture.md#the-swift-fixed-interface) of the fixed interface. Its [connection](architecture.md#the-swift-connection) routes, decodes and applies each stream's messages, runs members and reports faults. Its typed openers give a state's replayed value and later changes, an `AsyncSequence` of events that follows Kotlin's buffering rules, and a keyed list's rows as immutable snapshots that apply each batch whole or, when it breaks a rule, report it and apply none of it, with the atomic-rejection check above. Its preview port plays the C# side for a SwiftUI preview or a test: it replays the values a preview gives on each subscribe, delivers later values, occurrences and batches through the sink, checks batches with the same rules, records the members the screen runs and answers them, and is kept alive by the screen's connection alone. Its [SwiftUI library](architecture.md#the-swift-connection), tested on an iOS simulator in continuous integration, has the screen handle, its container, the mount registry, the mount view and the helper that turns a `List` reorder into the contract's moves. Its text editing keeps a text field's edits through the settled value the view model returns, tested by typing on iOS simulators in continuous integration. [build-xcframeworks.sh](../src/swift/build-xcframeworks.sh) builds the runtime and the SwiftUI library as XCFrameworks for devices and for the simulator on arm64 and x86_64, with library evolution, module interfaces and dSYMs, and checks that the SwiftUI framework loads the runtime framework and holds no copy of it and that a client compiles from the interfaces alone; the iOS job runs it and main keeps the XCFrameworks.

- [x] **9. Swift emitter.** The generated Swift for a contract: value types and their codecs, the model, and the screen provider. A conformance package that compiles generated Swift and passes vectors written by the C# side. Its tests check generated type names in the scopes where Swift declares and uses them. They compile an escaped union case name and check that references to runtime, platform and generated types resolve to the intended declarations, including through module qualifiers. They verify diagnostics for reserved names and for clashes that remain with the spellings the emitter uses, as [Names](contracts.md#names) specifies.

  The emitter's name-lookup test compiles a module named `Results` with a type named `Results`, a record named `Error`, and a union `Result` with an `Error` case. A client constructs the union's `Failed` case with the outer record, as [Case names](contracts.md#rules-for-values) requires.

  The emitter checks the [source filename length](contracts.md#names) before writing sources. A test of the build tool runs the emitter on a type at the limit and checks that the next length produces a diagnostic for the originating contract type; the filename workflow compiles that output outside the repository, because a file name that long would not check out on Windows.

- [x] **10. Build integration.** The native code generator, with one command line that writes its output or checks that it is current; the build targets that run it, build the app's Swift package into an XCFramework and package it with each build; the `AdamE.Oahu.Build` package. Tests for a cold build, an incremental build, a renamed contract that leaves no stale output, and a generation error that stops the native build.
- [x] **11. iOS host.** The binding of the fixed interface; the port; screen lookup; showing a container or a mount in a .NET iOS app; the `AdamE.Oahu.iOS` package, which carries both XCFrameworks and the Swift sources of both packages. The port records the current C# stack when it reports a rejected batch: the batch is still being delivered then, so the stack shows the delivery that sent it. A small sample app, built and run on a simulator in continuous integration. The same job builds and runs the iOS variant of the [registration probe](../tests/analyzers/RegistrationProbe), which checks that exporter lookup survives the iOS linker.
- [x] **12. Property-change adapter.** The public seam adapters build on; sources over an existing `INotifyPropertyChanged` view model, its commands and its collections. Forwarding state adapters can already implement `IOahuStateAdapter<T>` to use the depth, version and change notifications of their backing state in [derived graphs](loop.md#derived-state). An adapter with its own state supplies only its change notifications, through [`OahuState.FromNotification`](loop.md#writing-an-adapter), which keeps the version and depth itself. The milestone's keyed lists over rows another system holds are built on Oahu's own source, which checks every batch; for a keyed list an author writes without it, the testing package gains a conformance check: it applies each batch the list delivers to a copy it keeps and fails the test at the first operation that breaks a rule of [Batches](contracts.md#batches). The author of an adapter then finds a faulty batch in a test, with its C# stack, before a screen does. The check also fails a null row and a row whose key is null: the exporter's writer refuses those with an exception that names no value, as **Absence** in [Rules for values](contracts.md#rules-for-values) says.

  The seam for adapters that hear of a change without its value exists: [`OahuState.FromNotification`](loop.md#writing-an-adapter) makes a state of Oahu's own over a value another system holds, and [`KeyedListSource<T>.FromConnection`](loop.md#writing-an-adapter) a keyed-list source over rows another system holds, which the system changes through the `KeyedListSource<T>.Connection` it is given, live only while the source is connected. A [test project](../tests/core/AdamE.Oahu.AdapterSeam.Tests) builds an Rx-style state adapter and a change-set keyed-list adapter with the public API alone. The conformance check exists too: [`OahuKeyedListCheck<T>`](loop.md#checking-a-keyed-list), in the testing package, fails a test at the first operation of a keyed list's batch that breaks a rule, by the rules `KeyedListSource<T>` applies. The sources over an existing view model exist: [`OahuState.FromProperty`](loop.md#writing-an-adapter) makes a state over a property that raises `PropertyChanged`, [`OahuState.FromCanExecute`](loop.md#writing-an-adapter) one over whether a command can run, [`OahuEditable.FromProperty`](loop.md#writing-an-adapter) an editable over a property, which an edit sets through its setter, and [`OahuKeyedList.FromCollection`](loop.md#writing-an-adapter) a keyed list over a collection that raises `CollectionChanged`, or over a collection property the view model replaces whole. [Adapters](adapters.md) maps a view model to a contract with them, and tests the result.

- [x] **Awaiting a method.** An `async` form of each `Task` method in the generated Swift model, beside the form that returns at once, with which a screen awaits one call: it returns when that call's `Task` has ended, or when the screen closes. It returns no value and does not throw. Cancelling the Swift task that awaits a call cancels the token of a method that takes one, and does not end the wait. A contract's signature says which methods return `Task`. [Awaiting a call](contracts.md#awaiting-a-call) describes it.
- [x] **Scopes in the hosts.** Added to milestone 11 after it closed: a form of each iOS host method that shows a screen that takes a factory, which builds the view model with a scope through `OahuScopeOwner.Build`, and passes the owner as the screen's owned resource. The Android host of milestone 17 takes the same forms.
- [x] **iOS app extensions.** An Oahu screen in an app extension whose principal class is a view controller. The reference app has a share extension, which the iOS job builds and a UI test runs on a simulator. [App extensions](app-extensions.md) says which kinds are tested and what the limits are. Widgets, keyboards and notification service extensions are not part of it.
- [x] **12A. iOS reference app and how-to guides.** Build [a clean consumer](ios-reference-app.md) from the four packed packages. Exercise the public APIs through native SwiftUI navigation, input, presentation and collections in a working app. Each example includes a guide and an acceptance check. Run the fully trimmed app on a simulator and publish it for a device with Native AOT in CI. The [reference app](../samples/ReferenceApp/README.md) is on `main`, with an example, a guide and an [acceptance case](../tests/ios/ReferenceApp/acceptance.md) for each row of the plan, and an Android app beside the iOS one. The plan's [handoff list](ios-reference-app.md#handoff-to-milestone-13) is complete, and the first preview is published.
- [x] **13. iOS release gate.** Inspect the release packages, verify them with the 12A app, and check the guide to setting up an iOS app by hand against its first example. Run the release workflow and publish the first previews of `AdamE.Oahu`, `AdamE.Oahu.Build`, `AdamE.Oahu.Testing` and `AdamE.Oahu.iOS` together with milestone 18. Verify both reference apps on physical phones before publication. The [phone record](releases/0.1.0-preview.1.json) of the first preview says what was checked on each phone and which steps were not run.
- [ ] **14. iOS 16.** Support for apps that opt in to iOS 16, in a later preview: a second form of the generated model, and the runtime's fallbacks for it.

## Android

The Kotlin runtime, the Kotlin emitter and the Android host build on the shared hosting and build work. The runtime's wire tests run on the JVM against the same vectors as C#.

- [x] **15. Kotlin runtime.** The Kotlin reader and writer, passing the format's test vectors; the fixed interface over JNI; the connection; events and keyed lists; the preview port; the Compose container and mount, with a mount registry that issues each mount a positive `long` ID that it never issues again within the process, and a mount view. A new placement of an ID that is not registered, never or no longer, draws nothing; a placement that already resolved its ID keeps what it resolved, so an outgoing destination can finish its exit. Checks the same atomic rejection and fault report for an invalid keyed-list batch as the Swift runtime. Adds Gradle builds to continuous integration.

  The [Kotlin reader and writer](../src/android/oahu-runtime) cover every value kind and keyed-list batch. CI runs the [shared wire vectors](../tests/conformance/wire-format/README.md) on the JVM. See [Build and test](../CONTRIBUTING.md#build-and-test) to run them locally.

  The [Kotlin connection](architecture.md#the-kotlin-connection) routes messages by stream number and calls members through a port. JVM tests cover synchronous state and list replay, edits, nested calls, close and atomic rejection of a keyed-list batch. [Native event flows](architecture.md#collecting-events-in-kotlin) support late and concurrent collectors. The [preview port](architecture.md#previewing-a-kotlin-screen-without-net) exercises the same connection and codecs with no managed host. The [Compose container and mount](architecture.md#presenting-a-screen-in-compose) support presentation in an Android view or a parent composition. The Compose library's [text-field binding](architecture.md#text-fields-in-compose) shows the settled value as the user types and keeps the caret in place, tested through the input connection a keyboard uses on the JVM. The [Android JNI smoke test](../tests/android/README.md) runs the port and sink against a managed exporter on an emulator.

- [x] **16. Kotlin emitter.** The generated Kotlin for a contract, and its conformance suite. The suite checks [generated type names](contracts.md#names) in their Kotlin scopes. It verifies that references to runtime, platform and generated types resolve to the intended declarations, including through package qualifiers, and checks diagnostics for reserved names and unresolved clashes.

  The emitter checks the [source filename length](contracts.md#names) before writing sources. Where the build writes loose class files, check the class filename lengths too, including a long union and case whose combined class filename is too long even though the union's source filename fits. The conformance suite checks both the longest accepted filenames and diagnostics at the first rejected lengths.

  Generated types for every name covered by the [source filename suffix rule](contracts.md#names) were built through the Android build on both supported Windows build platforms. The Android build compiled and loaded all 115 declarations on Windows Server 2025. On Server 2022 the compiler stopped at its first write (`AUX.class`), so the load check never ran. A Kotlin class keeps its declaration's name, so the emitter refuses, on every system, a type or a model whose class file would be named for a Windows device, as `OAHU402`. The conformance suite checks the refusal for all 23 names in every declaration kind. The [Windows experiment](../tests/conformance/kotlin/windows-device-name/README.md) records the results.

  The emitter's own output at the [longest names it accepts](../tests/conformance/kotlin/longest-names/README.md) is compiled to loose class files and each class is loaded and used from them, on Linux and on each supported Windows build platform, where the sources are checked out at paths of at least 260 characters: a record, an enum and a union whose source file stems are 200 characters, two union cases whose class files have names of 255 characters, and a model of 186 characters, the longest its screen provider's source file stem allows. The fixture neither writes nor compiles the provider's file at its 200-character stem: `KotlinLongestNamesFixture` checks only the length of its name, and its longest class file, of 221 characters, is under the limit of 255.

- [x] **17. Android host.** The binding, the port, screen lookup, and showing a container or a mount in a .NET Android app; the build targets for the app's Gradle module; the `AdamE.Oahu.Android` package. A small sample app, built from the packed packages and run on an emulator in continuous integration. The same job builds and runs the Android variant of the [registration probe](../tests/analyzers/RegistrationProbe), which checks that exporter lookup survives trimming.
- [x] **Awaiting a method in Kotlin.** A `suspend` form `awaitX` of each `Task` method beside the form that returns at once; cancelling its coroutine cancels the token of a method that takes one, and does not end the wait. [Awaiting a call](contracts.md#awaiting-a-call) describes it.
- [x] **18. Android release gate.** The consumer and release checks of milestones 12A and 13 for Android, and the first preview package of `AdamE.Oahu.Android`.

## macOS

These milestones add a macOS host. A .NET app for macOS, built with AppKit and not Mac Catalyst, shows SwiftUI screens in windows that the app owns. They build on the Swift runtime, the Swift emitter and the build integration of the iOS milestones, for macOS 14 and later, on Apple silicon and Intel. They are planned in small pull requests the same way.

The work lands on the `macos` branch, which follows `main`. Until that branch merges to `main`, a checked box in this section means the work is merged to `macos`.

- [ ] **19. Swift for macOS.** The SwiftUI library's container on macOS: an `NSViewController` over a screen's content, which a host can close from inside the window's close notification. The runtime and the SwiftUI library, each built as an XCFramework for macOS with one slice for both architectures, and the checks the iOS frameworks have.
- [ ] **20. macOS host.** The host code that iOS and macOS share, moved out of the iOS host under names of neither platform; the binding of the fixed interface; the port; screen lookup; showing a container or a mount in a .NET macOS app. The app makes and owns each window, and disposes the container when the window closes; nothing about the order of that is left to the app. A fault ends the process on macOS as it does on iOS, including where AppKit would catch the exception. The `AdamE.Oahu.macOS` project. A small sample app, built and run in continuous integration on the build machine itself, with no simulator, on Apple silicon and on Intel.
- [ ] **21. Build integration for macOS.** The build targets accept a macOS app: they run the generator, build the app's Swift package into a framework for the app's architectures and package it with each build. An app that targets a macOS earlier than 14, or a runtime identifier the build has no framework for, is an error rather than an app without its screens. The tests of milestone 10, for macOS.
- [ ] **22. macOS package.** The `AdamE.Oahu.macOS` package, which carries the macOS XCFrameworks and the Swift sources of both packages. A macOS framework holds symbolic links and a NuGet package cannot, so the package carries each XCFramework as an archive. Checks of the package and of an app built from the packed packages: its signature, its architectures, its minimum system version and one copy of each resource bundle. The same app built with the App Sandbox and the hardened runtime, and run.
- [ ] **23. Text editing on macOS.** `OahuSettled` and the settled text of a field for AppKit, where a text field edits through its window's field editor: the wait for an input method's composition, the caret kept through the settled value, and holds measured on macOS, tested by typing in continuous integration. Until this lands, a text field on macOS has none of these.
- [ ] **24. macOS reference app and guide.** A macOS app beside the iOS and Android ones in the reference app, with its windows and its menus, among them the Edit menu through which AppKit sends the text editing shortcuts. A guide to a first screen on macOS. The macOS host in the concepts, the architecture and the diagnostics. The package in the release candidate's checks.

App extensions on macOS, notarization and Mac Catalyst are not part of these milestones.

## GNOME on Linux

The `gnome` branch follows `main` independently of `kde`. A check in this section means
the work has landed on `gnome`. Milestones 19–47 cover macOS, Blazor, Windows and KDE
on their own branches.

The experimental `AdamE.Oahu.Gtk` host runs the [Oahu loop](loop.md#for-hosts) on GLib.
Oahu generates typed GObject models in Vala. The [starter](getting-started-gtk.md)
uses plain GTK 4. The GNOME planner adds libadwaita.
The model runtime uses GLib, GObject and GIO. GTK text bindings are optional.

- [x] **48. GLib event loop.** Run on the Linux main thread. Queue posts from the UI
  thread and workers in order, resume C# on the UI thread after `await` and finish
  accepted callbacks at shutdown. Exercise worker faults during and after the run,
  startup failure and an exception inside a GLib callback. The
  [headless tests](../tests/gtk/README.md) passed in Debug and Native AOT on Ubuntu
  26.04 Arm64 and emulated x64 with GLib 2.88.0.
- [x] **49. GTK counter.** Compare a native Vala counter with a generated GObject model
  over the [shared C# counter](../samples/ReferenceApp/Shared/Examples/Counter.cs).
  On Fedora GNOME, check 41 → 42 → 41, reject a stale provider and verify that closing
  one window leaves the second connected. Check Debug and Native AOT.

  The [counter tests](../tests/gtk/README.md#run-the-counter) passed in both builds
  on Fedora 45 Arm64 under GNOME 51 on Wayland with GTK 4.24.2 and libadwaita 1.10.
  The native and hosted windows used the same Vala controls and produced identical
  captures at 41 and 42. The tests also covered all 27 integer wire vectors, a
  failed open and retry, repeated disposal and exit with a window still open.

- [x] **50. Contracts and conformance.** Pass the shared [wire vectors](../tests/conformance/wire-format)
  and [sessions](../tests/conformance/sessions). Cover edits, events, awaited calls,
  cancellation and nested values. Publish a valid keyed batch in one update and reject
  invalid batches without changing rows or notifying observers.

  The [GTK conformance checks](../tests/gtk/README.md#run-the-conformance-checks)
  passed all 562 vectors and both recorded sessions on Fedora 45 Arm64. The live
  exporter passed in Debug and Native AOT, including cancellation by the screen
  and cancellation on close. The model exposes keyed rows as a `GListModel` and
  commits each validated batch with one `GListStore.splice`.

- [x] **51. Build and preview.** Run Vala generation, Meson and Ninja from `dotnet build`
  and `dotnet publish`. Check incremental builds and open a native preview from a
  [C# fixture](previews.md) without starting .NET.

  On Fedora 45 Arm64, the [standalone GTK viewer](../tests/gtk/README.md#preview-alerts-on-gnome)
  displayed the reference app's WeeklyAlerts fixture. The [build checks](../tests/gtk/build-preview.sh)
  verified unchanged outputs on repeat builds and publishes, isolated edits,
  regeneration after fixture, Vala and contract changes, and preview cleanup.

- [x] **52. Child screens and editing.** Exercise mount lifetimes, navigation during a
  callback, transformed and refused edits, selection, input method composition and
  moving and recycling a row during editing.

  The [editor checks](../tests/gtk/README.md#open-a-child-editor) passed in Debug and
  Native AOT on Fedora 45 Arm64 under GNOME 51 on Wayland. A pop retired the mount
  ID inside the callback and deferred teardown. GTK kept the selection direction
  across a Unicode change and the focused editor across a move. The input method
  committed on the moved row and a recycled entry edited only its new key.

- [x] **53. GNOME reference app.** Run the [planner](../samples/ReferenceApp/README.md)
  with the shared contracts and view models unchanged. Complete **Check the proof**,
  verify 180 → 120 minutes across a restart, reopen it and verify 180 after another
  restart. Cover editing, undo and recovery with a backup.

  The [GTK planner](../tests/gtk/README.md#verify-the-gnome-planner) passed seven
  launches each in Debug and Native AOT on Fedora 45 Arm64 under GNOME 51 on
  Wayland. Agenda kept the 180 → 120 → 180 minute totals across restarts. The
  checks also exercised search, reordering, favorites, draft discard and save,
  delete and undo with a fresh mount, Inbox, task creation and switching workspaces.
  Recovery preserved the original bytes in one backup and reopened the saved examples.

- [x] **54. Package and guide.** Build a plain GTK starter from local packages outside
  the checkout. Verify the libadwaita planner on GNOME, exercise native Arm64 and x64
  runners and record the tested minimum versions before proposing a preview.

  The [GTK starter](getting-started-gtk.md) restored the core, generator and host
  from a local feed and ran 41 → 42 → 41 without libadwaita. The [native Ubuntu
  jobs](https://github.com/AdamEssenmacher/oahu/actions/runs/52628016457) ran the starter and the packaged planner in
  Debug and Native AOT on both architectures. The same checks passed on Fedora 45
  Arm64 under GNOME 51 on Wayland. The [tested versions](getting-started-gtk.md#tested-versions)
  start at GTK 4.14.5 and, for the planner, libadwaita 1.5.0.

## KDE on Linux

The experimental `AdamE.Oahu.Qt` host uses Qt 6 on Linux. The .NET app owns the C# view models.
Oahu generates C++ models that expose properties, signals and methods to QML. You write the
windows, screens and navigation in Qt Quick. The KDE counter adds Kirigami and
KDE's desktop style. A plain Qt Quick app can use the same host without KDE libraries.

The `kde` branch follows `main`. Until it merges, a check in this section means the work has
landed on `kde`. Milestones 19–40 cover macOS, Blazor and Windows on their own branches.

- [x] **41. Qt event loop.** Run the [Oahu loop](loop.md#for-hosts) on the Qt application
  thread. Check that posts from the UI thread and workers run in order, a post never runs
  inline, and C# resumes on the UI thread after `await`. Exercise shutdown with work pending
  and a fault in a separate process.
- [x] **42. Kirigami counter.** Start with a native `QObject` counter, then use the same
  QML with the [shared C# counter](../samples/ReferenceApp/Shared/Examples/Counter.cs).
  Generate just enough of the model and screen provider to exercise the
  [fixed interface](architecture.md#the-wire-format-and-the-fixed-interface) through a small
  C ABI. Reject a stale provider before creating a screen. On a Fedora KDE desktop under
  Wayland, check that the initial value is 41, a click shows 42, and Reset restores 41.
  Open a second window on the same C# counter. Close the first and check that only the
  second receives the next change.

  The [counter checks](../tests/qt/README.md) passed on Fedora KDE 45 Arm64 under Wayland
  in Debug and from a clean Native AOT publish. They cover both forms of the same QML,
  a failed open with a pending change, and faults on a worker before and after shutdown.
  The Release checks also passed offscreen. The build runs CMake and copies the native library
  beside the app. An unchanged build reuses it.

- [x] **43. Qt runtime and generator.** Check the C++ codec against the shared
  [wire vectors](../tests/conformance/wire-format) and play the [recorded sessions](../tests/conformance/sessions)
  through generated models. Cover edits, events, awaited calls, cancellation and fault reporting.
  Keep 64-bit IDs exact through QML. Verify that a `QAbstractListModel` preserves row identity
  on moves and rejects an invalid batch before changing any rows. Compile the generated types
  and check their use from QML with `qmllint`. Run these checks in Linux CI without a desktop.

  The [Qt checks](../tests/qt/README.md#headless-conformance) passed on Fedora 45 Arm64
  in Debug and Native AOT. They run all 562 wire vectors, both sessions and a live Qt Quick
  screen backed by the session contract. The [Linux job](../.github/workflows/qt.yml) runs
  the Debug checks with the offscreen platform plugin.

- [x] **44. Building and previewing screens.** Run generation and the app's CMake build from
  `dotnet build` and `dotnet publish`. Check clean and incremental builds. Use the same
  [C# fixtures](previews.md) to preview a QML screen in a native process without .NET.

  The [Alerts preview](../tests/qt/README.md#preview-the-alerts-screen) uses the reference app's
  `WeeklyAlerts` fixture. Debug builds a separate native executable that opens the app's QML
  with the captured values. [Build checks](../tests/qt/build-preview.sh) cover a clean build,
  unchanged outputs, fixture, QML and contract changes, turning previews off and back on,
  cleaning and rebuilding, and repeated Native AOT publishes.

- [x] **45. Child screens and editing.** Open a [mounted child](child-screens.md) from QML.
  Pop it during a callback and check that the ID stops resolving and subscriptions end before
  its scope closes. Type into a field and a recycled list row. Check transformed and refused
  edits, selection, input method composition and a row move during editing.

  The [mounted editor](../tests/qt/README.md#mounted-children-and-text-input) passed on
  Fedora KDE 45 Arm64 with Qt 6.12.1 in Debug and Native AOT. The [checks](../tests/qt/editing.sh)
  drive Qt key and input method events through the live screen. They also close the parent
  with a child still mounted and verify that its scope releases the child.

- [x] **46. KDE reference app.** Run the [reference planner](../samples/ReferenceApp/README.md#run-on-kde)
  with its contracts and shared project unchanged. Complete **Check the proof** in Agenda.
  Check that the row moves, the remaining work falls from 180 to 120 minutes and the saved
  total survives a restart. Reopen the task in its editor and verify the return to 180.

  The [planner checks](../tests/qt/planner.sh) passed on Fedora KDE 45 Arm64 under
  Wayland with Qt 6.12.1 in Debug and Native AOT. They check the same keyed row after
  the move and the saved total on two relaunches. They also exercise editing, deletion
  and undo, the inbox and recovery with a backup of the damaged file.

- [x] **47. Package and guide.** Build a first screen outside the checkout from the packed
  packages. Run it with Qt Quick alone and run the Kirigami app on Plasma. Check Debug and
  Native AOT on Linux Arm64 and x64. Document the tested Qt versions, QML imports and
  deployment dependencies before proposing a preview release.

  The [first screen guide](getting-started-qt.md) uses the local core, build and Qt
  packages. The [isolated counter check](../tests/qt/package.sh) and the
  [Kirigami planner](../samples/ReferenceApp/README.md#run-on-kde) passed in Debug
  and Native AOT on Fedora 45 Arm64 with Qt 6.12.1 and Ubuntu 26.04 x64 with Qt 6.10.2.
  The Arm64 planner ran on Plasma Wayland. The Ubuntu tests ran under Docker
  emulation. Both [native GitHub runners](https://github.com/AdamEssenmacher/oahu/actions/runs/52591175610)
  passed the Fedora 45 checks offscreen. The [Qt workflow](../.github/workflows/qt.yml)
  also tests Debian 13 on x64 with Qt 6.8 and a virtual Plasma X11 desktop.

  **Preview proposal.** Keep the first Qt preview opt-in for Linux Arm64 and x64.
  Ship the C++ runtime sources with the host so apps build against their system Qt.
  Keep Qt 6.8 as the minimum series. The oldest [tested version](getting-started-qt.md#tested-configurations)
  is 6.8.2. The existing mobile release feed is unchanged.

## Windows

These milestones add a WinUI 3 host for .NET 11 desktop apps. As in Blazor, a screen reads the C# contract directly. It reads `Current` and `Items`, proposes edits with `Edit` and calls methods on the view model. No generated Windows model, exporter or wire format sits between them. The app owns its windows, XAML and navigation. Its shared view models need no Windows references or XAML change notifications.

The work lands on the `windows` branch, which follows `main`. Until it merges, a checked box here means the work is merged to `windows`. Milestones 19–24 cover macOS and 25–29 cover Blazor on their respective branches.

- [x] **30. WinUI loop host.** Start `AdamE.Oahu.WinUI` with `OahuScreens.Initialize` and options for failures, faults and tracing. Run the [loop](loop.md#for-hosts) on the UI thread with `DispatcherQueue`. Test ordered posts from that thread and from workers, deferred delivery, resumption on the UI thread after `await` and refusal of work at shutdown. An ordinary C# call that throws leaves the exception with its caller. A loop fault must end the process even if the dispatcher has stopped.

  The [host](../src/windows/AdamE.Oahu.WinUI) builds in the solution. The [portable tests and Windows dispatcher probe](../tests/windows/README.md) exercise the loop without a window. The probe passed in Debug and Release on Windows 11 Arm64 in UTM. Milestone 31 adds a XAML window and checks the published app.

- [x] **31. WinUI conformance app.** Show the [shared counter](../samples/ReferenceApp/Shared/Examples/Counter.cs) in an unpackaged app with a direct subscription. Run it on the interactive desktop of the Windows 11 Arm64 VM in UTM, in Debug and from a clean Native AOT publish. Check that the window loads its XAML resources. On the first click, `Count.Current` goes from 41 to 42 immediately and the observer updates the label after the handler returns. Closing the window stops observation. Exercise a fault in a separate process. Give the Windows test script a timeout and a recorded result so it can run in continuous integration as well as in UTM.

  The [counter app](../tests/windows/AdamE.Oahu.WinUI.Conformance) passed the [Windows conformance checks](../tests/windows/README.md#run-the-winui-conformance-app) in Debug and from a clean Native AOT publish on Windows 11 Arm64 in UTM. In both builds, only the remaining window received the next count after the first closed. The separate fault process reported the expected exception and terminated.

- [x] **32. Observing a view model.** Use the counter and a list to find what WinUI can do with ordinary bindings and where a helper saves repeated subscription code. Observe states and editables, apply keyed changes to a list without losing selection on a move, and handle each event once. Give a view a cancellation token for async calls. Unsubscribe before cleanup. Test replacing a model, unloading and reloading a control, and closing one of two windows on the same UI thread.

  The [counter and history view](../tests/windows/AdamE.Oahu.WinUI.Conformance/CounterView.xaml) passed in Debug and from a clean Native AOT publish on Windows 11 Arm64 in UTM. [Compiled bindings](../tests/windows/README.md#what-ordinary-winui-bindings-cover) read the values and render the rows. The view owns the subscriptions, restores selection by key and cancels pending work after unsubscribing. Keep those decisions local until another screen shows which parts repeat.

- [x] **33. Child screens.** Support `OahuScreens.Mount`, including the factory that receives an `OahuScope`. Resolve an ID by its contract and let the app choose the view. When a mount closes, new lookups must fail and the scope must live until the last outgoing view has unsubscribed. Check mismatched contracts, tracing, the list of open screens and cleanup on window close with the shared [stack of child screens](child-screens.md).

  The [WinUI library](../tests/windows/AdamE.Oahu.WinUI.Conformance/LibraryWindow.xaml.cs) uses the same [stack](../tests/analyzers/AdamE.Oahu.Generated.Tests/Library.cs) as the documentation tests. The [two-window check](../tests/windows/README.md#child-screens) passed in Debug and from a Native AOT publish on Windows 11 Arm64 in UTM. Both popped IDs stopped resolving immediately. The last book view unsubscribed before its scope closed.

- [x] **34. Text editing.** Type into a WinUI `TextBox` and a field in a recycled list row. Read `Current` when `Edit` returns, since a refused edit can leave the value unchanged and send no notification. Check accepted, transformed and refused input, caret and selection, input method composition and an external update. A correction must neither submit a second edit nor reach a different row after a move.

  The [WinUI editor](../tests/windows/README.md#text-editing) passed in Debug and from a clean Native AOT publish on Windows 11 Arm64 in UTM. It uses the reference app's [editing model](../samples/ReferenceApp/Shared/Examples/Editing.cs) unchanged. The [check](../tests/windows/AdamE.Oahu.WinUI.Conformance/EditingCheck.cs) drives Windows Text Services through a composition and verifies that an edit stays with its draft when WinUI reuses a text box and the draft moves.

- [x] **35. Windows reference app.** Add a WinUI frontend to the [reference app](../samples/ReferenceApp/README.md) using its existing contracts and shared project unchanged. On a fresh planner, complete **Check the proof** in Agenda. Verify that the row moves below the open tasks and the remaining work falls from 180 to 120 minutes. Wait for **Changes saved**, restart and check the total again. Open and close a mounted task editor and check that the view's subscriptions end.

  The [WinUI planner](../samples/ReferenceApp/README.md#run-on-windows) passed the [two-process check](../tests/windows/README.md#run-the-winui-reference-app) in Debug and from a clean Native AOT publish on Windows 11 Arm64 in UTM. Both reopened at 120 minutes. The dialog used the existing task mount and stopped receiving edits after it closed. Ordinary WinUI bindings and events also covered search, favorites and retrying a failed draft save. The contracts and shared app are unchanged.

- [x] **36. Package, guide and release checks.** Pack `AdamE.Oahu.WinUI`. Build a first-screen guide app from the packed packages outside the checkout. Run the Windows checks on both Arm64 and x64 in Debug and from a Native AOT publish with warnings as errors. Document the tested Windows, Windows App SDK and build tools versions, the host lifetime and diagnostics. Keep support experimental until both architectures pass and the guide and package are checked. Publish in a separate preview after the iOS and Android release gates.

  The [first-screen guide](getting-started-winui.md) uses a local WinUI package with a transitive core dependency. The [Windows checks](../tests/windows/README.md#qualify-a-windows-build) cover the dispatcher, the standalone counter, conformance and the reference planner. Windows 11 Arm64 in UTM ran the Arm64 builds natively and the x64 builds under Windows emulation in Debug and Native AOT. The same suite [passed on native x64 Windows Server 2025](https://github.com/AdamEssenmacher/oahu/actions/runs/52333823463) in an interactive GitHub Actions session, including the UI Automation and text composition checks. The package remains experimental pending the [separate Windows preview](release.md#windows-preview).

### Optional WinUI helpers

Keep ordinary compiled bindings, direct C# calls and the existing contracts. Keep the first screen
and conformance counter as examples that work without helpers. Run each change through the
[Windows checks](../tests/windows/README.md#qualify-a-windows-build) in Debug and published Native AOT
on both native Arm64 and native x64.

- [x] **37. Observation and view lifetime.** Give one view attachment its own subscriptions with
  [OahuObservations](../tests/windows/README.md#group-observations-for-a-view). Refresh once on
  attachment and once after related changes in a host turn. Deliver each event separately. Check
  disposal during delivery, replacement, setup failures and independent views. Use the helper in the
  planner and task editor, and skip the row join when only the storage label changes.
- [x] **38. Text editing.** Share [OahuTextBox](../tests/windows/README.md#text-editing)
  between the conformance fields and the planner title. Attach a WinUI text box to an
  `IOahuEditable<string>` and expose composition status so the dialog can decide when to enable Save.
  Check refusal, transformation, selection, external changes during composition and recycled controls.
- [x] **39. Keyed list presentation.** [Compare a direct adapter](../tests/windows/README.md#keyed-list-presentation)
  with history, recycled draft editors and the planner. Keep the adapter in conformance tests.
  Only history consumes one list directly. The planner owns its joins, order, filtering and refresh timing.
- [x] **40. Reference app and guide review.** [Compare planner refreshes](../tests/windows/README.md#compare-planner-refreshes)
  with the direct subscriptions from milestone 36. Check the row join through save and editor
  cleanup in both directions. Keep the counter on ordinary bindings and show how to
  [adopt a helper in one view](getting-started-winui.md#adopt-a-helper-in-one-view).
## Terminal

These milestones add a host for terminal apps built with [Terminal.Gui](https://github.com/gui-cs/Terminal.Gui) 2 on .NET 11. As in the other .NET hosts, a view reads the C# contract directly. It reads `Current` and `Items`, proposes edits with `Edit` and calls methods on the view model. No generated model, exporter call or wire format sits between them. The app owns its Terminal.Gui application, views and navigation. Its view models need no reference to Terminal.Gui.

The work lands on the `terminal` branch, which follows `main`. Until it merges, a checked box here means the work is merged to `terminal`. Milestones 19–24 cover macOS, 25–29 Blazor, 30–40 Windows, 41–47 KDE and 48–54 GNOME on their respective branches.

- [x] **55. Terminal.Gui loop host.** Start `AdamE.Oahu.TerminalGui` with `OahuScreens.Run` and options for failures, faults and tracing. Run the [loop](loop.md#for-hosts) on the UI thread from a queue of the host's own, run in passes at the start of each iteration of Terminal.Gui's main loop, because the library's `Invoke` and the `Post` of its synchronization context run a callback at once on the UI thread. Test ordered posts from that thread and from workers, deferred delivery, resumption on the UI thread after `await`, a dialog's nested session and refusal of work after the run. A loop fault ends the process after the host has stopped the UI thread's drawing and left the alternate screen.

  The [host](../src/terminal/AdamE.Oahu.TerminalGui) builds in the solution, and its [portable tests](../tests/terminal/AdamE.Oahu.TerminalGui.Tests) run the queue's passes by hand.

- [x] **56. Screens and view helpers.** Support `OahuScreens.Mount`, including the factory that receives an `OahuScope`, and leases resolved by contract, as the [stack of child screens](child-screens.md) uses them. Group a view's observations into one refresh for each turn, and run an event's handler when the turn has returned, so that it can show a dialog. Show a keyed list in a `ListView` through a data source that checks a whole batch before it changes a row, raises one change for it, and keeps the selection and the marks with their rows. Attach a `TextField` to a string editable: one proposal for each change, the settled text shown without a second edit, and the insertion point kept after a refusal.

- [x] **57. Conformance without a terminal.** Run a real Terminal.Gui application on its ansi driver with no terminal attached, inject keys and read the screen as text. Check the order of a key, its state change and the delivery, posts from workers to an idle loop, list batches against the library's own list source, typing with accepted, corrected and refused keys, the order in which a run closes its screens, and each kind of fault in a separate process.

  The [conformance tests](../tests/terminal/AdamE.Oahu.TerminalGui.Conformance) and their [fault probe](../tests/terminal/AdamE.Oahu.TerminalGui.FaultProbe) run with the solution's tests.

- [x] **58. Package, sample and guide.** Pack `AdamE.Oahu.TerminalGui`. Build the [first-screen sample](../samples/FirstTerminal), a counter and a task list, from the packed packages outside the checkout, in Debug and from a Native AOT publish with warnings as errors, and use both in a pseudo-terminal on Linux. Fault the probe app in a pseudo-terminal, and check that the host gave the screen back and that nothing was drawn after it. Document the host's lifetime and diagnostics in the [guide](getting-started-terminal.md).

- [ ] **59. Terminal reference app.** Add a Terminal.Gui frontend to the [reference app](../samples/ReferenceApp/README.md) using its existing contracts and shared project unchanged, with the checks the other frontends pass: complete a task in Agenda, restart, and open and close a mounted editor.

- [ ] **60. Release checks.** Check the host in a Windows console window and in the common Linux and macOS terminals. Restore the terminal's input mode when a fault ends the process: today the host leaves the alternate screen, and the shell may need `stty sane`. Keep support experimental until these pass, and publish in a separate preview.

## Web with React

A web app whose .NET code runs as WebAssembly in the browser and whose screens are written in JavaScript. The .NET app owns the C# view models. Oahu generates TypeScript models, and you write the screens, with React or without. The host calls JavaScript directly from .NET and JavaScript calls it back, with no Blazor component between them.

The `react` branch follows `main`. Until it merges, a check in this section means the work has landed on `react`. Milestones 19–54 cover macOS, Blazor, Windows, KDE and GNOME on their own branches.

- [x] **55. TypeScript runtime.** The npm package [`@oahu/runtime`](../src/web/runtime): the reader and writer for every value kind, the port and the sink, the connection with awaited calls, the state, editable, events and keyed-list stores, and a preview port, as [the architecture](architecture.md#the-typescript-runtime) describes. It passes every [wire vector](../tests/conformance/wire-format/README.md) and plays every [recorded session](../tests/conformance/sessions/README.md) under Node, with no browser.
- [ ] **56. TypeScript emitter.** The generated TypeScript model, codecs, screen provider and preview for each contract, checked against the emitter conformance contracts and the recorded sessions. Landed so far: the [emitter](../src/build/AdamE.Oahu.Build/Emitters/TypeScript) writes each type with its codec, each contract's model, which is its screen provider and carries the contract hash, and the list of a run's screens, as [the architecture](architecture.md#the-generated-typescript) describes, from `--typescript-out` or an `OahuNativeLanguage` item. A [conformance package](../tests/web/emitter-conformance) compiles its checked-in output against the runtime, runs the wire vectors through the generated codecs, and plays the recorded sessions through the generated model. Still to do: the generated preview and the preview catalog.
- [x] **57. WebAssembly host.** The package [`AdamE.Oahu.Web`](../src/web/AdamE.Oahu.Web) and `OahuWebHost` in the runtime, as [the architecture](architecture.md#the-web-host) describes: the fixed interface bound directly between .NET on WebAssembly and the page, the loop on the browser's one thread, screen lookup with the contract check, and mounts with a root. A build with WebAssembly threads is refused. The [host conformance app](../tests/web/host-conformance) runs in headless Chrome and plays the recorded sessions through the real interop. The host shows mounts only: it has no container, because the page owns its elements.
- [x] **58. React bindings.** The npm package [`@oahu/react`](../src/web/react), as [the architecture](architecture.md#the-react-bindings) describes: hooks over a state, a keyed list, an editable, a text editable with the caret kept in place, events and awaited calls, and a component that draws a mount. They hold under `StrictMode`, and are tested under Node over the preview port.
- [ ] **59. Counter and reference planner.** The shared C# counter, then the reference planner, with React screens, run in a headless browser in CI. Landed so far: [samples/FirstReact](../samples/FirstReact), a counter with a label and a keyed list, built with Vite, which CI publishes and works in headless Chrome, and [the guide](getting-started-react.md) that walks through it. Still to do: the reference planner's React screens, and a check of the guide's app against packed packages.

## Building and diagnosing an app's screens

These need no new platform. Each starts in C# and covers iOS and Android together.

- [x] **Previews from C# fixtures.** A preview's state written once, in C#, as a method that returns a view model, or a [fixed model](previews.md#set-values-by-hand) of values given by hand. A build runs it through the generated exporter, captures what its screen would first receive, and generates a catalog of named previews for SwiftUI and for Compose, in every configuration; by default only a Debug build compiles the catalogs. An app declares its fixtures' project, and its build [captures them and generates the catalogs](previews.md#in-an-apps-build).
- [x] **A test screen.** A stand-in for the native side of a contract in a C# test: it shows what crossed the seam, in the contract's own types, and edits and calls through the exporter.
- [x] **Failures and faults that say where they came from.** The contract and the member or stream of each, and why a screen could not show.
- [x] **Tracing.** Events for a screen's opening and closing, and a list of the screens that are open.
- [x] **Builds at scale.** Generation and the native builds measured with the contracts of a large app, and a check that a change rebuilds only what it must.
- [x] **Text fields in keyed-list rows.** A text field in a row of a keyed list, on SwiftUI and Compose, bound to the row's text. The edit is an ordinary method of the contract, in which the view model replaces the row, in C# with `KeyedListSource<T>.Update(key, change)`. SwiftUI's `Binding.row(...)` and the row form of Compose's `rememberOahuTextFieldState` bind a field to the row by its key, so the field shows the settled text as the user types. [Text fields in rows](architecture.md#text-fields-in-rows) and [Text fields in Compose rows](architecture.md#text-fields-in-compose-rows) describe the two bindings.

## Not scheduled

These are expected to follow, with no commitment and no place in the order yet. Each needs a decision before it is scheduled.

- Adapters for Rx and DynamicData view models, as packages of their own over the adapter seam
- Services, by which C# calls native code that the app writes
- Recording and playing back sessions
- Localization and culture
- An `oahu` command for setting up and diagnosing a project, and a project template
- Hosts for other platforms
- Larger sample applications
- A fault that the app raises with no source at hand
- Exporter lookup by a `Type` rather than a type argument

# Roadmap

Oahu is built in a planned order, so that each part lands on top of the parts it depends on. The [architecture](architecture.md) describes the design this order builds.

## How work lands

- Work lands in small pull requests. Each adds one discrete, named capability, with its tests and documentation, and `main` builds and passes its tests after every one.
- A milestone below is a grouping of related pull requests, not a pull request. Its pull requests are planned when the milestone starts, and the order within a milestone may shift.
- No package is published until the iOS release gate (milestone 13).

A checked box means the work is merged to `main`.

## Repository

- [x] Build skeleton: solution, central package management, warnings as errors, public API tracking, trim and AOT analyzers
- [x] Continuous integration: build and test on Linux, Windows and macOS; format check; pack
- [x] Contribution and security guidance, and issue and pull request templates
- [x] Dependabot updates for GitHub Actions and NuGet
- [x] Architecture overview and roadmap

## The core

The core is the `AdamE.Oahu` package. Its milestones are the first seven [layers](architecture.md#layers), in the same order. None of them needs a device. The property-change adapter, also in `AdamE.Oahu`, comes after the iOS host (milestone 12).

- [x] **1. Wire format.** The reader and writer for every value kind: booleans, `int`, `long`, `double`, strings, instants, durations, enums, records, unions, nullable values and lists, and the limit on nesting depth. The format's test vectors, which every later implementation must pass. The first test project.
- [x] **2. Contract vocabulary.** `[OahuContract]`; the four stream interfaces, including the editable stream `IOahuEditable<T>`; keyed rows and list operations, and the encoding of a keyed-list batch; the no-value type `OahuUnit`; the list type `OahuList<T>` and structural equality for contract values; methods, what one may return and take and what calling one means; and the written rules a contract follows, for the interface, its members and their names, and its values, which the analyzer enforces.
- [x] **Color value.** Added to milestones 1 and 2 after they closed: the color type `OahuColor`, its four-byte encoding, `WriteColor` and `ReadColor`, and its test vectors.
- [x] **3. Loop and sources.** `OahuLoop` and delivery turns; the state, editable, event and keyed-list sources; the option for an event source to hold what is published before its first observer, up to its capacity, dropping the oldest, and deliver it to that observer after a release in a later pass of the run loop; derived state; delivery order and what each stream kind delivers in a turn; the rule against changes off the UI thread; the test loop.
- [x] **4. Exporter.** Subscription and replay; forwarding to a sink; member dispatch; the delivery turn before an outermost native call returns; edit settlement; method failures and faults; cancellation when a screen closes.
- [x] **5. Contract model.** The model of a contract read from C# symbols; the canonical signature and the contract hash, with test vectors shared by everything that computes it.
- [x] **6. Analyzer and C# generator.** Diagnostics for contracts that cannot cross the seam; the generated exporter and its registration; the analyzer and generator packed into `AdamE.Oahu`. The package includes the analyzer, which reports the contract rules that [Diagnostics](contract-model.md#diagnostics) lists. The generator writes [each contract's exporter and registers its factory](contracts.md#the-generated-exporter) in the declaring assembly.
- [x] **7. Hosting.** The public surface a host builds on, in the `AdamE.Oahu.Hosting` namespace, except the app-facing `OahuMount` and `OahuMountState`, which are in `AdamE.Oahu`: exporter lookup; connecting a view model to a native screen, the contract check, containers and mounts, the teardown order, and reporting failures and faults; the test loop's stand-in mounts and native calls.

  A host can construct a [generated exporter](contracts.md#the-generated-exporter) directly from a view model, or select a contract interface and look up its registered exporter with `OahuExporter.Create<TContract>`, which creates a fresh exporter for that view model on the calling thread's loop. Selecting the interface lets the same model be shown through either of two contracts. Lookup refuses a contract with no registration, or with more than one, with an error that names it, on any thread, and otherwise throws `InvalidOperationException` on a thread with no Oahu loop. The caller owns the exporter until `CreateOwnedScreen` succeeds. The exporter's [`CreateScreen` method](architecture.md#the-wire-format-and-the-fixed-interface) checks the screen provider's contract hash before handing it the exporter, and refuses a mismatch with an error that names the contract and both hashes.

  `CreateOwnedScreen` makes the same check and returns an `OahuScreen<TScreen>`, which owns the native screen, its exporter and an optional host-owned resource. Disposing the owner, the exporter or the mount requests the same close, which runs each step once, in [teardown order](architecture.md#other-operations), even if one throws: a mount's removal, the native screen, the exporter, then the host's resource. On the owner, `CreateContainer` gives the host a platform controller. Alternatively, `RegisterMount` returns a platform-neutral `OahuMount` with the native registry's `Id`, a `State` and `Dispose`, and calls the host's `unregister` once: when the close is requested, or, if the close was requested before `register` returned, when the close runs. A close requested inside a native call, once registration has returned, calls `unregister` at once, so that once it has removed the registry entry the ID stops resolving, and runs the rest of the teardown in a later pass of the UI thread's run loop, or, if shutdown leaves no pass to run it, when the host calls `Dispose()` again on the UI thread, as [Teardown](architecture.md#other-operations) says.

  In the testing package, the test loop's `Mount<TContract>` gives a view model that composes child screens a real `OahuMount` with no native screen, and `RunAsNativeCall` runs code inside a native call, as [Child screens in a test](loop.md#child-screens-in-a-test) says. The analyzer's `OAHU100` warns where `OahuExporter.Create`, the test loop's `Mount`, or any method that marks its type parameter `[OahuContractLookup]`, as a host's own lookup methods do, infers a view-model class that has no exporter registration.

  The [generated-exporter integration tests](../tests/analyzers/AdamE.Oahu.Generated.Tests/ScreenContractTests.cs) exercise lookup through real generated registration: a container's controller receives the checked handle, and dismissal ends delivery; disposing a mount calls `unregister` once, and its ID is removed before native close; a stale provider hash starts no native creation, leaves the exporter with the caller and refuses it for good, and a new exporter with the matching provider passes itself to the owner; each selected contract gets its own exporter name and hash. The [lookup tests](../tests/core/AdamE.Oahu.Tests/Hosting/ExporterLookupTests.cs) check that an unregistered contract is refused with an error that names it, on a loop thread and on a thread with no loop. In continuous integration, the [registration probe](../tests/analyzers/RegistrationProbe) checks that lookup survives full trimming and Native AOT on Linux, full trimming in an Android app run on an emulator, and full trimming in an iOS app run on a simulator, with its NativeAOT device build compiled; see [iOS simulator checks](../tests/ios/README.md).

## iOS

These milestones add the Swift side and the iOS host. The first preview packages ship at the release gate, for iOS 17 and later. They are planned in small pull requests the same way.

- [ ] **8. Swift runtime.** The Swift reader and writer, passing the format's test vectors; the fixed interface; the connection; events and keyed lists; the preview port; the SwiftUI container; the mount registry, which issues each mount a positive `long` ID that it never issues again within the process, and the mount view, whose new placement of an ID that is not registered, never or no longer, draws nothing, while a placement that already resolved its ID keeps what it resolved, so an outgoing destination can finish its exit; text editing; the runtime and the SwiftUI library, each built as an XCFramework for device and simulator. A keyed-list conformance test sends a valid first operation and an invalid second operation. It checks that the screen sees no change and the port receives one fault report before Swift stops. The report identifies the second operation and gives the list size after checking the first, as [Batches](contracts.md#batches) requires. Adds Swift package tests to continuous integration, on the build machine first and on a simulator when the SwiftUI parts land.

  The [Swift package](../src/swift/OahuRuntime) reads and writes every part of the wire format: variable-length integers, counts, booleans, signed integers, doubles, strings, instants, durations, colors, nullable values, lists, enums, records, unions, keyed-list batches and the nesting depth limit. Its tests run on macOS against every [shared wire vector](../tests/conformance/wire-format) that a Swift string can hold. It also declares the [port and sink protocols](architecture.md#the-swift-fixed-interface) of the fixed interface. Its [connection](architecture.md#the-swift-connection) routes, decodes and applies each stream's messages, runs members and reports faults. Its typed openers give a state's replayed value and later changes, an `AsyncSequence` of events that follows Kotlin's buffering rules, and a keyed list's rows as immutable snapshots that apply each batch whole or, when it breaks a rule, report it and apply none of it, with the atomic-rejection check above. Its preview port plays the C# side for a SwiftUI preview or a test: it replays the values a preview gives on each subscribe, delivers later values, occurrences and batches through the sink, checks batches with the same rules, records the members the screen runs and answers them, and is kept alive by the screen's connection alone. Its [SwiftUI library](architecture.md#the-swift-connection), tested on an iOS simulator in continuous integration, has the screen handle, its container, the mount registry, the mount view and the helper that turns a `List` reorder into the contract's moves.

- [ ] **9. Swift emitter.** The generated Swift for a contract: value types and their codecs, the model, and the screen provider. A conformance package that compiles generated Swift and passes vectors written by the C# side. Its tests check generated type names in the scopes where Swift declares and uses them. They compile an escaped union case name and check that references to runtime, platform and generated types resolve to the intended declarations, including through module qualifiers. They verify diagnostics for reserved names and for clashes that remain with the spellings the emitter uses, as [Names](contracts.md#names) specifies.

  The emitter's name-lookup test compiles a module named `Results` with a type named `Results`, a record named `Error`, and a union `Result` with an `Error` case. A client constructs the union's `Failed` case with the outer record, as [Case names](contracts.md#rules-for-values) requires.

  The emitter checks the [source filename length](contracts.md#names) before writing sources. A test of the build tool runs the emitter on a type at the limit and checks that the next length produces a diagnostic for the originating contract type; the filename workflow compiles that output outside the repository, because a file name that long would not check out on Windows.

- [ ] **10. Build integration.** The native code generator, with one command line that writes its output or checks that it is current; the build targets that run it, build the app's Swift package into an XCFramework and package it with each build; the `AdamE.Oahu.Build` package. Tests for a cold build, an incremental build, a renamed contract that leaves no stale output, and a generation error that stops the native build.
- [ ] **11. iOS host.** The binding of the fixed interface; the port; screen lookup; showing a container or a mount in a .NET iOS app; the `AdamE.Oahu.iOS` package, which carries both XCFrameworks and the Swift sources of both packages. The port records the current C# stack when it reports a rejected batch: the batch is still being delivered then, so the stack shows the delivery that sent it. A small sample app, built and run on a simulator in continuous integration. The same job builds and runs the iOS variant of the [registration probe](../tests/analyzers/RegistrationProbe), which checks that exporter lookup survives the iOS linker.
- [ ] **12. Property-change adapter.** The public seam adapters build on; sources over an existing `INotifyPropertyChanged` view model, its commands and its collections. Forwarding state adapters can already implement `IOahuStateAdapter<T>` to use the depth, version and change notifications of their backing state in [derived graphs](loop.md#derived-state). The milestone also covers how adapters with their own state supply change notifications, version and depth. This milestone writes the first keyed list that is not Oahu's own, so the testing package gains a conformance check for one: it applies each batch the list delivers to a copy it keeps and fails the test at the first operation that breaks a rule of [Batches](contracts.md#batches). The author of an adapter then finds a faulty batch in a test, with its C# stack, before a screen does. The check also fails a null row and a row whose key is null: the exporter's writer refuses those with an exception that names no value, as **Absence** in [Rules for values](contracts.md#rules-for-values) says.

  The seam for adapters that hear of a change without its value has begun: [`OahuState.FromNotification`](loop.md#writing-an-adapter) makes a state of Oahu's own over a value another system holds, [`KeyedListSource<T>.FromConnection`](loop.md#writing-an-adapter) a keyed-list source over rows another system holds, and a [test project](../tests/core/AdamE.Oahu.AdapterSeam.Tests) builds an Rx-style state adapter and a change-set keyed-list adapter with the public API alone. The conformance check exists too: [`OahuKeyedListCheck<T>`](loop.md#checking-a-keyed-list), in the testing package, fails a test at the first operation of a keyed list's batch that breaks a rule, by the rules `KeyedListSource<T>` applies. The sources over an existing view model have begun too: [`OahuState.FromProperty`](loop.md#writing-an-adapter) makes a state over a property that raises `PropertyChanged`, and [`OahuState.FromCanExecute`](loop.md#writing-an-adapter) one over whether a command can run.

- [ ] **13. iOS release gate.** Package inspection; a guide to setting up an iOS app by hand; a clean consumer app, built from the packed packages for device and simulator, with Native AOT, and run on a simulator; the release workflow; and the first preview packages of `AdamE.Oahu`, `AdamE.Oahu.Build` and `AdamE.Oahu.iOS`.
- [ ] **14. iOS 16.** Support for apps that opt in to iOS 16, in a later preview: a second form of the generated model, and the runtime's fallbacks for it.

## Android

The Kotlin runtime starts alongside the core and iOS work. Its wire tests run on the JVM against the same vectors as C#. Android host integration and the Android release gate still follow the shared hosting and build work.

- [ ] **15. Kotlin runtime.** The Kotlin reader and writer, passing the format's test vectors; the fixed interface over JNI; the connection; events and keyed lists; the preview port; the Compose container and mount, with a mount registry that issues each mount a positive `long` ID that it never issues again within the process, and a mount view. A new placement of an ID that is not registered, never or no longer, draws nothing; a placement that already resolved its ID keeps what it resolved, so an outgoing destination can finish its exit. Checks the same atomic rejection and fault report for an invalid keyed-list batch as the Swift runtime. Adds Gradle builds to continuous integration.

  The [Kotlin reader and writer](../src/android/oahu-runtime) cover every value kind and keyed-list batch. CI runs the [shared wire vectors](../tests/conformance/wire-format/README.md) on the JVM. See [Build and test](../CONTRIBUTING.md#build-and-test) to run them locally.

  The [Kotlin connection](architecture.md#the-kotlin-connection) routes messages by stream number and calls members through a port. JVM tests cover synchronous state and list replay, edits, nested calls, close and atomic rejection of a keyed-list batch. [Native event flows](architecture.md#collecting-events-in-kotlin) support late and concurrent collectors. The [preview port](architecture.md#previewing-a-kotlin-screen-without-net) exercises the same connection and codecs with no managed host. The [Compose container and mount](architecture.md#presenting-a-screen-in-compose) support presentation in an Android view or a parent composition. The [Android JNI smoke test](../tests/android/README.md) runs the port and sink against a managed exporter on an emulator.

- [ ] **16. Kotlin emitter.** The generated Kotlin for a contract, and its conformance suite. The suite checks [generated type names](contracts.md#names) in their Kotlin scopes. It verifies that references to runtime, platform and generated types resolve to the intended declarations, including through package qualifiers, and checks diagnostics for reserved names and unresolved clashes.

  The emitter checks the [source filename length](contracts.md#names) before writing sources. Where the build writes loose class files, check the class filename lengths too, including a long union and case whose combined class filename is too long even though the union's source filename fits. The conformance suite checks both the longest accepted filenames and diagnostics at the first rejected lengths.

  On each supported Windows build platform, compile generated types for every name covered by the [source filename suffix rule](contracts.md#names) through the Android build, including any intermediate class directories. Load and use each expected class from the final output, including `Nul`, so that a missing class fails the check even if compilation succeeds. If a supported build loses a class or cannot write it, decide whether its output path can preserve the declared names or the naming rule must change before claiming support. The [hand-written `Aux` probe](../tests/conformance/kotlin/windows-device-name/README.md) gives the directory and JAR results for that name.

- [ ] **17. Android host.** The binding, the port, screen lookup, and showing a container or a mount in a .NET Android app; the build targets for the app's Gradle module; the `AdamE.Oahu.Android` package.
- [ ] **18. Android release gate.** The checks of milestone 13 for Android, and the first preview package of `AdamE.Oahu.Android`.

## Not scheduled

These are expected to follow, with no commitment and no place in the order yet. Each needs a decision before it is scheduled.

- Adapters for Rx and DynamicData view models, as packages of their own over the adapter seam
- Services, by which C# calls native code that the app writes
- Navigation paths that keep a native stack of mounts in step with a view model
- Recording and playing back sessions
- Localization and culture
- Previews generated from C# fixtures
- Text fields inside keyed-list rows, and a text field that handles input methods
- An `oahu` command for setting up and diagnosing a project, and a project template
- Hosts for other platforms, including macOS
- Larger sample applications
- A tracing sink for hosting events
- A count of the screens that are open
- A fault that the app raises itself
- Exporter lookup by a `Type` rather than a type argument
- Mount IDs that a host requests, or a mount path

# Oahu documentation

Start with the same C# counter on [iOS](getting-started-ios.md) and [Android](getting-started-android.md), then [test it without a device](getting-started-testing.md).

- [Architecture](architecture.md): the design, the path of one change, the wire format and the fixed interface, the layers in build order, package boundaries and invariants.
- [Qualify and publish a preview](release.md) covers the installation checks, phone checklist and promotion workflow.
- [Roadmap](roadmap.md): the order in which Oahu is being built, and what is done.
- [Reference app](../samples/ReferenceApp/README.md) shows how SwiftUI and Compose use the same C# gallery and counter.
- [Share an application between SwiftUI and Compose](../samples/ReferenceApp/Guides/architecture.md) follows a task from native UI to C# scheduling, persistence and desktop tests.
- [Milestone 12A plan](ios-reference-app.md) covers the iOS reference app, its acceptance tests and the how-to guides that ship with each example.
- [Wire format](wire-format.md): the bytes that carry values between C# and native code.
- [Contracts](contracts.md): the vocabulary a contract is written in, the values it carries and the rules they follow.
- [The loop](loop.md): delivery turns, when they run and in what order, faults, and one loop per thread.
- [Adapters](adapters.md): mapping an existing view model, or a store of one's own, to a contract, and testing the adapter.
- [A stack of child screens](child-screens.md): an example of a view model that pushes screens, drawn by the app's own navigation control.
- [The contract model](contract-model.md): a contract as the generators read it, its native name and numbering, its canonical signature and the contract hash.
- [Previews](previews.md): preview fixtures written in C#, and the capture of what each one's screen first receives.

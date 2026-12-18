# Oahu documentation

Oahu is under construction, and nothing is published yet. Guides and API documentation arrive with the code they describe.

- [Architecture](architecture.md): the design, the path of one change, the wire format and the fixed interface, the layers in build order, package boundaries and invariants.
- [Roadmap](roadmap.md): the order in which Oahu is being built, and what is done.
- [Reference app](../samples/ReferenceApp/README.md) shows how SwiftUI and Compose use the same C# gallery and counter.
- [Milestone 12A plan](ios-reference-app.md) covers the iOS reference app, its acceptance tests and the how-to guides that ship with each example.
- [Wire format](wire-format.md): the bytes that carry values between C# and native code.
- [Contracts](contracts.md): the vocabulary a contract is written in, the values it carries and the rules they follow.
- [The loop](loop.md): delivery turns, when they run and in what order, faults, and one loop per thread.
- [Adapters](adapters.md): mapping an existing view model, or a store of one's own, to a contract, and testing the adapter.
- [A stack of child screens](child-screens.md): an example of a view model that pushes screens, drawn by the app's own navigation control.
- [The contract model](contract-model.md): a contract as the generators read it, its native name and numbering, its canonical signature and the contract hash.
- [Previews](previews.md): preview fixtures written in C#, and the capture of what each one's screen first receives.

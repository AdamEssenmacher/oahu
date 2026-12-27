# A catalog coordinator as an Oahu consumer

Run from the repository root with the .NET SDK selected by `global.json`.

```sh
dotnet test --project tests/navigation/AdamE.Oahu.Navigation.Tests -c Release
```

This is an investigation fixture. The app owns [the shell and its contract](CatalogShell.cs). A catalog visit has a key and a destination. Two visits can display the same product without sharing an editor or a registration. The coordinator prepares new mounts before retiring any old ones. Reattachment keeps the visits and replaces all registrations, even when a mount callback opens a newer path. Each retained visit keeps the same page model through reattachment or registration loss. A registration owns only its screen resources. A real editor can keep drafts in that model while the visit stays on the path. To survive removal or process death, save drafts separately. The fixture’s `Save()` records visit metadata alone.

[The tests](CatalogShellTests.cs) use the public test loop to supply stand-in mounts. They connect an in-memory sink to the generated shell exporter and send it encoded calls. In the multiple-pop case the trace is `call → receive → return`. The posted queue runs afterwards. This establishes model delivery within the call. Native layout and gestures require separate platform probes.

The constructor accepts `Func<ICatalogPage, OahuMount>`. An Android app with the generated page provider can pass `OahuScreens.Mount<ICatalogPage>` directly. The [Android smoke app](../../android/AdamE.Oahu.Android.Smoke/MountChecks.cs) uses this form with its greeting contract. The test loop supplies the same shape without a platform reference. No shared factory interface is required here.

The shell remembers the destination of each published key until the shell is disposed. Reuse a key only for the same visit. The fixture keeps this history because the surface does not acknowledge retirement. A long-lived app can instead issue fresh keys for new visits. If a mount factory opens a newer path, the abandoned request releases only the registrations it acquired. An unpublished path reserves no keys. Disposing the shell also cancels in-progress preparation. The shell closes newly returned mounts and refuses subsequent navigation calls.

`Show` copies the requested visits before validation. A mount callback can change the caller's array without changing which visits the shell publishes or saves. The factory owns a registration until it returns the mount. If its callback throws, the factory closes that registration and propagates the failure.

Back and observed pops refer to the committed path. While a mount is being prepared, both actions check for unsaved edits on the committed and pending paths. A pop that keeps an edited visit carries its guard forward by key, even if the pending path reordered the visits. A stale or guarded pop asks the shell to publish the path already in progress. A valid pop can still replace that path.

Each reattachment invalidates all registrations acquired for an earlier surface, including those from an unfinished replacement. The shell retries the requested path on the latest surface. If callbacks keep changing the surface for 100 consecutive attempts, the fixture releases each attempt's mounts and throws `InvalidOperationException`. After a failure, the next successful path still replaces the old surface's registrations. A pop that needs repair during a failed attempt gets the last committed visits, with unavailable or old-surface registrations marked by null IDs.

The shell checks mount state before publishing. In `abc → axy → aby`, the returning visit `b` gets a fresh registration. A native consumer may only see the first and last paths, so it must compare the IDs even for a retained key. The earlier state check cannot guarantee registration when a delayed placement actually runs.

## What the surface must do

- Compare visit keys ordinally, including composed and decomposed Unicode. Swift consumers can use the existing hashable [`OahuKey`](../../../src/swift/OahuRuntime/Sources/OahuRuntime/OahuKey.swift). The shell rejects malformed UTF-16 and embedded nulls before acquiring mounts.
- Render entries by key and look up their current mount IDs. Persist application visits separately from process-local IDs.
- If a pop requires a replacement registration and mounting fails, the shell reasserts the last committed path with a new revision and reports the failure through the exporter. A null `MountId` marks an unavailable screen. Show a placeholder for that visit and skip the native lookup. The app can retry with `Show` or `Reattach` once the factory can mount the page again.
- Distinguish a request before Back from an observed pop. The sample refuses a request over unsaved edits. If an unexpected menu pop crosses an editor, the shell keeps its mount and reasserts the path. This can protect application data but cannot undo a visible dismissal or recover view-local state.
- Keep successive user actions separate. One observation with the remaining keys removes two visits in one delivery. Reporting two pops exposes the intermediate visit.
- Send the revision actually applied to the surface. An obsolete request is ignored. An obsolete or incompatible observation causes a fresh delivery of the desired path, even if the entries are unchanged.

## Counterexample to revision checking alone

Start a swipe on `[a,b,c]`. The app replaces the path with `[a,x,y]` before the swipe completes. A late observation of `[a,b]` is visibly incompatible. But an observation of `[a,x]` carrying the new revision is indistinguishable from an intentional pop of `y`. The test records the removal of `y` to expose this limit of the inputs. Adding another prefix check to the coordinator cannot fix it.

If the native surface can defer installing the replacement during the interaction, it can report the request with the old applied revision. The test for deferred requests verifies that the coordinator ignores that request and still accepts the next real Back. This fixture does not establish which platforms can defer safely or whether old placements can be recreated after early unregistration.

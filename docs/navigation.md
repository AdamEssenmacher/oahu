# Design brief for navigation in Oahu

**Under investigation.** See the [probe findings and proposed implementation order](navigation-findings.md). Production work remains unscheduled. It adds no API to the current [hosting and mount model](architecture.md#other-operations).

## Decision

Give apps an optional way to present a path of mounted screens in SwiftUI and Compose and to hear what the user changed. Let the app decide where the user can go, what counts as a visit and what Back means. Keep native navigation available on its own.

**An external presenter must use exactly the public Oahu APIs available to an app writing its own coordinator.** No internal access, special generator behavior or private messages. Apply a second test to every proposed guarantee. Show a concrete failure in the small coordinator that the guarantee prevents. A router's commit protocol alone cannot justify expanding Oahu's public surface.

## The problem to solve

A shopper follows a link to a product, signs in and arrives at the product. The app wants Back to return to the catalog. Sign-in has served its purpose and should be gone from history. That decision should be easy to share in C#. The phone may push the product over the catalog, while a wider window may keep the catalog visible beside it.

Today an app can [publish child mount IDs](architecture.md#other-operations) through an ordinary contract and place each child in a native view. The app still has to connect a change in that list to native navigation, distinguish a completed swipe from a cancelled one and decide when it is safe to release a screen. Every app that shares navigation logic has to work out these details on each platform.

Start with **one stack on one native surface**. Prove the boundary with Back, replacement and reconstruction before designing helpers for tabs, sheets, split views or multiple windows.

## Who owns each decision?

| Owner | Responsibility in the shopping example |
| --- | --- |
| App or chosen router | Resolve the link, enforce sign-in, decide which visits remain in history and persist any restorable state. |
| App's presentation adapter | Map visits to screen contracts and view models, retain mounts, submit a path and handle the outcome. An external presenter can fill this role. |
| Oahu | Make mounts available to shared code, bind a path to a native surface and report what that surface applied or what the user changed. |
| Native app | Choose the navigation control, layout, transitions, platform gestures and the part of the UI the helper drives. |

Each surface has one owner for application decisions. The helper can track work in progress and the last observed native path. It must never maintain a second application history. A native-only app can keep using individual mounts. A feature can own a local presentation without registering it with a global router.

## First step — establish what the platforms can report

Prototype one stack on each platform before choosing an API or promising an outcome. These are starting points from the platform documentation. Record device and OS versions, callback order, path values and what can actually be inferred from them for each exercise below.

- **SwiftUI.** Treat the stock [`NavigationStack`](https://developer.apple.com/documentation/swiftui/navigationstack) as observation-only for native Back. Its path binding exposes changes. Assume neither a veto of the stock swipe nor a separate acknowledgement that a submitted path was adopted. Test cancelled swipes, Back menus and replacement during a gesture.
- **UIKit.** If the coordinator needs stronger evidence, prototype a `UINavigationController` hosting the mounted screens. Compare the resulting controller stack with [`didShow`](https://developer.apple.com/documentation/uikit/uinavigationcontrollerdelegate/navigationcontroller%28_%3Adidshow%3Aanimated%3A%29) and [transition cancellation](https://developer.apple.com/documentation/uikit/uiviewcontrollertransitioncoordinatorcontext/iscancelled). Include replacements that keep the same top controller. A visible top alone cannot confirm the whole path.
- **Compose.** Try [Navigation 3's `NavDisplay`](https://developer.android.com/guide/navigation/navigation-3/basics) with caller-owned keys and an explicit `onBack`. Check when the callback runs for completed and cancelled predictive Back, and what survives activity recreation. The [AndroidX release table](https://developer.android.com/jetpack/androidx/releases/navigation3) lists 1.2.2 as stable on 2 December 2026. Record the version and entry decorators tested. Compare a standalone mount with the same mount inside Navigation 3's saveable state holder. Check that the two holders nest cleanly, restore each edit once and keep visits isolated. Inspect the saved bundle for duplicate payloads and provider collisions. This experiment commits Oahu to no new dependency.

For an editor with unsaved changes, test whether the host can disable interactive pop for that entry and route every other Back action through a request. For this probe, add a separate `OahuList<string> GuardedKeys` field to the app's snapshot. The app passes those keys to the native helper alongside the entries in the same revision. Check all entries an exit would remove, including a menu pop past a guarded editor. Disable exits that cannot be routed through a request. The example request means one step, so disable a guarded menu jump unless the app supplies a targeted request. A surface that cannot cover every exit must decline the guard. Reopening a dismissed editor is too late to prevent dismissal.

The probes found a case that needs more than validation and revision tagging. A surface must keep a gesture on the old path from removing a replacement destination. Test this before claiming safe concurrent replacement. If a presenter needs additional evidence, it can choose a different native surface or limit its supported operations.

## Smallest useful public capabilities

### Create and own a mount

Let shared C# code ask a host for a mount by contract and view model. Keep native handles, registration callbacks and exporter setup inside the host. Preserve explicit contract selection, UI-thread rules and the existing ordered close behavior.

Make ownership visible at the call site. A caller can lend a view model or explicitly transfer a disposable resource on successful creation. On failure the host cleans up its partial work and the caller keeps its resource. Hiding a view, covering it or cancelling a gesture never transfers ownership or disposes the mount.

### Describe a path

Accept an ordered snapshot from root to top. Each entry carries two values.

| Value | Meaning | Lifetime |
| --- | --- | --- |
| Entry key (string) | One visit, unique within the path and supplied by the caller | Stable across rebuilding that visit |
| Mount ID | The registered screen to display for that visit | Valid only for the current registration |

Two visits to the same product need distinct keys. Rebuilding a visit can change its mount ID without creating a history entry. Persist only application data and any necessary logical keys. Register fresh mounts on restore.

Keep string keys lossless and compare them ordinally across the seam. Follow the text constraints for [row keys](contracts.md#rows-and-keys), including rejection of lone surrogates and U+0000. Use [`OahuKey`](../src/swift/OahuRuntime/Sources/OahuRuntime/OahuKey.swift) for SwiftUI path elements, lookups and guards so Swift's canonical equivalence cannot merge distinct keys. Send its original string in callbacks. Use the string directly as Compose's Bundle-saveable `destinationKey`. Resolve the mount ID separately so a new registration for the same key updates the placement. Require a root and reject duplicate keys or unresolved registrations before changing the surface. Registration checks are a proposed capability. The current native registries restrict resolution to their own modules. Keep the root explicit even where the native control represents it separately.

### Transport across the contract

Use an ordinary [state stream and methods](contracts.md) with [`OahuList<T>`](../src/core/AdamE.Oahu/Contracts/OahuList.cs) for ordered values. The following is an illustrative app contract. Its records, lists, strings and integers already cross the seam. No new stream kind, generator change or destination vocabulary is needed.

```csharp
public sealed record Entry(string Key, long MountId);
public sealed record PathSnapshot(long Revision, OahuList<Entry> Entries);
public sealed record PopObservation(long Revision, OahuList<string> RemainingKeys);

[OahuContract]
public interface IAppShell
{
    IOahuState<PathSnapshot> Path { get; }
    void ObservedPop(PopObservation observation);
    void RequestBack(long revision);
}
```

The native app reads the generated model and passes plain values and closures to the helper. It maps entries to string keys and 64-bit mount IDs, supplies the revision, wraps the pop callback's revision and remaining keys in a generated `PopObservation`, and forwards Back requests to `RequestBack` where supported. Neither native library imports the app's generated types. A C# path API is unnecessary.

### Revisions and callbacks

Tag an observation with the **last snapshot the helper applied** when it observed the change. Capture the revision and remaining keys together before calling out. Applied means the helper installed the snapshot as its input. It implies neither gesture-start detection nor proof of display. Detach callbacks from replaced surfaces and issue fresh revisions on reattachment.

Accept a pop only if its revision is current and its keys form a proper, nonempty prefix of the coordinator's current path. A late callback can carry the latest revision even though it describes an older path. Even a current revision and valid prefix can describe the wrong interaction. The native helper must prevent that ambiguity before reporting the change. Where possible, keep a pending snapshot separate from the applied one until the interaction settles. If the owner already advanced, discard the obsolete Back request or reconcile the obsolete observation. A surface without a verified way to do this must restrict concurrent replacement. Reconcile discrepancies by reasserting the authoritative path with a fresh revision. Keep the revision inside the snapshot so [value equality](contracts.md#equality) cannot suppress that delivery. The helper must apply the new revision even when the entries match its previous input. Suppress programmatic echoes before calling out, including callbacks while reasserting an unchanged path.

A coordinator can publish a new snapshot inside `ObservedPop`. Under Oahu's [delivery rules](architecture.md#the-path-of-one-change), that update reaches the native model before the outermost call returns. Trace model delivery separately from the next view update. If the toolkit forbids a nested path write, test deferring just that write and dropping it if a newer snapshot supersedes it.

Avoid a plain editable path. Under the [edit rule](architecture.md#other-operations), settling on the existing value publishes nothing. A refused edit could leave the native stack popped while C# still holds the old path. A request made before a pop can be refused without repairing anything.

### Distinguish a request from an observation

A Back request that the host can intercept gives the app a chance to decide. A completed native pop tells the app what already happened. Expose the difference. A callback after dismissal cannot enforce an unsaved-changes guard. When prevention is required, the app must choose a surface that can intercept the action in time.

For a path with keys `[catalog, item, reviews]`, a single native gesture may return to `[catalog]`. Report the resulting keys together, once. Sending two Back commands could apply the second to an intervening navigation. A cancelled gesture leaves the path unchanged. Applying a path from C# must never echo back as a user pop.

## Failure, recovery and release

**Delivery to a native model does not prove the surface changed.** A revision correlates observations with a snapshot. It does not acknowledge display or animation completion.

| Case | Response |
| --- | --- |
| Mount creation or path validation fails before submission | Keep the current path. Release only newly acquired resources. No native rollback is needed. |
| Host disappears during application | Invalidate that attachment, rebuild mounts as needed and replay the owner's chosen path on the new surface. There is no old surface to restore. |
| A live host demonstrably adopts a different path | Record the target, actual keys and native evidence. Separate user input from a failed application. Reproduce this case in the coordinator before specifying failure reporting or rollback. |

Do not assume that assigning a validated path can fail partway through. Leave transactions out unless the probes establish a concrete need and a reliable way to detect and recover from it.

For an ordinary pop, start by releasing retired mounts when the owner commits removal. When a replacement is pending during a gesture, test separately whether the old surface can create another placement before it settles. Keep covered entries alive. An already resolved [SwiftUI placement](../src/swift/OahuSwiftUI/Sources/OahuSwiftUI/OahuMountView.swift) or [Compose placement](../src/android/oahu-compose/src/main/kotlin/com/adamessenmacher/oahu/compose/OahuMount.kt) retains its screen through exit after unregister and close. A fresh placement cannot resolve a retired ID. Test that an animated exit actually reuses the placement before adding any requirement to wait for animation completion.

## Proposed package boundaries

Keep shared mount creation alongside `OahuMount` in `AdamE.Oahu`, implemented by the platform hosts. Put the stock native helpers in `OahuSwiftUI` and `oahu-compose`. Keep optional dependencies out of the base libraries by using a separate adapter if needed. The app owns its contract and any external presenter ships independently.

Run the native probes with fixtures first. Shared mount creation is the only proposed new public C# API. Its implementations depend on the [iOS host](roadmap.md#ios) (milestone 11) and [Android host](roadmap.md#android) (milestone 17). Land that work after both milestones and coordinate with the host maintainers before changing their code.

If this lands, revise both the screen description and the hosting restriction in [Architecture](architecture.md), along with its list of future work. Distinguish optional native presentation helpers from routing and history, which stay outside Oahu.

## Guardrails for convenience APIs

| Tempting shortcut | Cost | Design rule |
| --- | --- | --- |
| Navigate by view model type | Changing a screen implementation changes its address. | Leave destination vocabulary and resolution to the caller. |
| Infer history from the visible views | Rotation or a wider layout can invent a visit or erase one. | Change history only through the owner's decisions. |
| Treat disappearance as removal | Covered screens lose state and cancelled gestures destroy live screens. | Tie disposal to explicit ownership and retirement. |
| Provide a global navigator for easy access | Independent windows and nested features compete for control. | Scope helpers to a surface and allow direct native composition. |
| Automatically mirror every native callback into shared state | Programmatic updates can loop and stale callbacks can undo newer work. | Preserve origin, identity and ordering. |

A convenience API earns its place when it removes platform plumbing while preserving the caller's choices. Keep the underlying operations public so an app can replace the convenience layer.

## How to prove the design

Build one catalog example in three configurations using the same screen contracts.

- **Native ownership.** SwiftUI and Compose drive navigation directly. No shared router or path helper is required.
- **Consumer ownership.** A small C# coordinator handles sign-in and history. It uses shared mount creation and an app-owned contract. Native code wires the generated model to the helper without custom interop or a routing library.
- **External router.** A presenter replaces that coordinator using the same native stack helper. Build it against public packages with no source access or friend assemblies. Record any missing capability before extending Oahu.

Run the following checks on both native platforms. Test callback ordering and ownership separately with a controllable test surface.

| Exercise | Required observation |
| --- | --- |
| Replace sign-in with a product | Back returns to the catalog. No intermediate sign-in entry survives. |
| Use U+00E9 and U+0065 U+0301 as separate keys | The two visits, guarded keys and callback strings remain distinct. |
| Visit the same product twice | Popping the second visit preserves the first visit's state. |
| Cancel a swipe, then complete a multi-entry pop | Cancellation retires nothing. The completed pop produces one accurate change. |
| Recreate the host during an update | Fresh registrations display the retained visits. Old callbacks cannot complete the new operation. |
| Restore after Android process death | C# rebuilds visits from persisted keys and application data. Fresh registrations replace all old IDs. Each visit recovers its own saveable state once, with no duplicate payload or provider. |
| Publish a new snapshot synchronously in `ObservedPop` on both platforms | The model settles before the outer call returns. The path converges without recursive pops, unsafe view updates, runtime warnings or stale deferred writes. |
| Leave an editor with unsaved changes | Try swipe, system and toolbar Back, and a menu pop past the editor where available. Every permitted exit goes through a request before removal, or the surface declines the guard. Refusal leaves edits intact. |
| Fail the second mount creation | The first new mount closes once and the old path stays usable. |
| Replace `[a,b,c]` with `[a,x,y]` | Keep `a`, show `y` above `x` and retire only `b` and `c`. |
| Race a pop from `[a,b,c]` with replacement by `[a,x,y]` | Try callbacks before and after replacement. Check both revision and remaining keys. Try both a late `[a,b]` and a plausible `[a,x]` carrying the newest revision. Neither may remove `y`. Both sides converge on the coordinator's decision. |
| Apply a push, pop and replacement from C# | No request or user observation echoes back. The next real user pop reports once. |
| Close a retired mount at commit during an animated pop | The outgoing placement finishes visibly, no new placement resolves the retired ID and resources close once. |
| Reassert identical entries with a fresh revision after divergence | The native path is repaired even though the entry list did not change. |
| Change layout while showing a product | The layout change alone produces no application navigation. |

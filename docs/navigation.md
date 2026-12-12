# Design brief for navigation in Oahu

**Design for review.** The [probe findings](navigation-findings.md) inform the [first native helper design](#first-native-helper-design). The stack helpers have no release date. The only proposed runtime addition so far is a [native registration check](https://github.com/AdamEssenmacher/oahu/pull/686).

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

Pass a typed mount function to shared code. The catalog shell takes `Func<ICatalogPage, OahuMount>`. On Android the app can pass `OahuScreens.Mount<ICatalogPage>` directly, as the [host smoke app](../tests/android/AdamE.Oahu.Android.Smoke/MountChecks.cs) does with its greeting contract. The test app supplies a function over `OahuTestLoop.Mount`. Neither consumer needs a shared mount factory interface.

Keep borrowed and owned creation explicit. For the [Android overload with an owned resource](../src/android/AdamE.Oahu.Android/OahuScreens.cs), null arguments or a wrong thread leave the resource with the caller. After those checks the host takes it even if creation later fails. Cleanup may finish after the native call. Do not dispose the same resource again in a catch block. Lower-level screen creation and test fixtures have their own transfer points. Verify the matching iOS host behavior before documenting a portable owned overload. Hiding a view or cancelling a gesture never transfers ownership.

### Describe a path

Accept an ordered snapshot from root to top. Each entry carries two values.

| Value | Meaning | Lifetime |
| --- | --- | --- |
| Entry key (string) | One visit, unique within the path and supplied by the caller | Stable across rebuilding that visit |
| Mount ID | The registered screen to display for that visit | Valid only for the current registration |

Two visits to the same product need distinct keys. Rebuilding a visit can change its mount ID without creating a history entry. Persist only application data and any necessary logical keys. Register fresh mounts on restore.

Keep string keys lossless and compare them ordinally across the seam. Follow the text constraints for [row keys](contracts.md#rows-and-keys), including rejection of lone surrogates and U+0000. Use [`OahuKey`](../src/swift/OahuRuntime/Sources/OahuRuntime/OahuKey.swift) for SwiftUI path elements, lookups and guards so Swift's canonical equivalence cannot merge distinct keys. Send its original string in callbacks. Use the string directly as Compose's Bundle-saveable `destinationKey`. Resolve the mount ID separately so a new registration for the same key updates the placement. Require a root and reject duplicate keys or unresolved registrations before changing the surface. The proposed native `OahuMounts.isRegistered(id)` check is instantaneous. Repeat it when applying deferred input. It gives no ownership or guarantee of later placement. Keep the root explicit even where the native control represents it separately.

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

## First native helper design

Keep the app's native UI in charge of choosing a surface. For the first implementation use a dedicated UIKit navigation controller hosting SwiftUI mount views on iOS and a separate Navigation 3 adapter on Android. Keep Navigation 3 optional. The stock SwiftUI binding remains a useful example for native-owned navigation. Do not reset the stack's identity to force convergence. The probes show that this erases drafts on retained visits.

### Inputs and callbacks

These are the responsibilities of each platform API. The names here are descriptive. They do not require a C# interface or a matching protocol on both platforms.

| Operation | Semantics |
| --- | --- |
| Attach | Give one helper exclusive control of one stack. Bind closures for this attachment. The app owns the mounts and the source of truth. |
| Submit | Provide a revision and ordered pairs of visit key and mount ID, including the root. An optional guard set belongs to that revision. Compare mount IDs even on an unchanged path. |
| Request Back | Pass the applied revision before changing anything. This asks for one step. The owner may leave the path unchanged. At the root, leave system exit behavior to the host. |
| Observe pop | Report the applied revision and the resulting keys once after a completed native pop. Never infer user intent from a transient controller list. |
| Reject input | Identify the rejected revision and reason, including invalid path, missing registration or unsupported guard. Do not silently skip an entry, fall back to unguarded navigation or synthesize Back. The app may supply corrected input with a newer revision. |
| Detach | Invalidate outstanding callbacks and scheduled work for this attachment. Release native references and restore any host hooks the helper took over. The owner decides which mounts to retain. |

The UIKit candidate reports settled pops. The Navigation 3 candidate handles system Back as a request. A given interaction uses one path only. Do not add a common success callback that suggests both can verify presentation. Guarded paths require an explicit capability. **Neither stock helper should advertise a universal guard in the first release.** Apps requiring prevention must supply a surface that owns the relevant exits. A visible correction after dismissal may protect model data but cannot preserve every view-local edit.

Choose a capable surface **before** accepting edits that depend on prevention. A guard arriving during a swipe cannot veto an earlier interaction. On rejection, the host must block new exits or detach the surface while it rebuilds from corrected input. The previously applied path can reference registrations the owner has already retired. Never assume it is safe to resume interaction just because installation was skipped.

### Ordering on the UI thread

1. Accept strictly increasing owner revisions within an attachment. Replaying the same input is a no-op. Ignore superseded work. Keep the highest submitted revision separate from the revision installed in the control. Reject malformed snapshots before changing the stack.
2. If an interaction, installation, callback or scheduled update is outstanding, keep only the newest pending input. A newer rejected revision also invalidates older pending work. Preserve the applied revision through the interaction.
3. On cancellation, publish no pop. On completion, handle at most one user callback. The owner can publish synchronously in that call. Never install a second path recursively or report a programmatic change as user input.
4. Schedule at most one update on a safe UI turn. Read the latest pending input at execution time. Check attachment identity, active interactions, revision and registrations again. A newly started gesture defers it again. An old task must never clear a newer attachment's work.
5. Install the complete input, including current IDs for retained keys. During a transition keep old placements independent from new lookups. Never reuse a retired ID when a key returns. Suppress callbacks caused by the installation, including those that arrive before its setter returns.

On UIKit, inspect the full settled controller list. A same-top change may produce no display callback. On Compose, read the current ID inside entry content and preserve the outgoing slot through exit. The [findings](navigation-findings.md) describe the tested interleavings and limits. Nested surfaces, adaptive topology and general navigation transactions stay outside this first design.

### Package boundaries and sequencing

Keep native registration lookup in `OahuSwiftUI` and `oahu-compose`. An optional navigation adapter must need no private registry access. Keep screen construction in the platform hosts. After [milestones 11 and 17](roadmap.md), verify that both can supply the same delegate shape and ownership behavior. Add a new shared abstraction only if a concrete consumer cannot use that shape.

When helpers ship, revise the screen description, hosting restriction and list of future work in [Architecture](architecture.md). Routing and history stay outside Oahu.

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
| Cancel a swipe, then choose a multi-entry pop where a menu exists | Cancellation retires nothing. The completed pop produces one accurate change. |
| Recreate the host during an update | Fresh registrations display the retained visits. Old callbacks cannot complete the new operation. |
| Restore after Android process death | C# rebuilds visits from persisted keys and application data. Fresh registrations replace all old IDs. Each visit recovers its own saveable state once, with no duplicate payload or provider. |
| Publish synchronously in `ObservedPop` on UIKit or `RequestBack` on Android | The model settles before the outer call returns. The path converges without recursive pops, unsafe view updates, runtime warnings or stale deferred writes. |
| Leave an editor with unsaved changes | Try swipe, system and toolbar Back, and a menu pop past the editor where available. Every permitted exit goes through a request before removal, or the surface declines the guard. Refusal leaves edits intact. |
| Stage `abc → axy → aby` during Back | Apply only the newest pending snapshot. Back from `y` reaches a live `b`, even if its earlier registration was closed. |
| Detach after scheduling an update | The old task cannot mutate or clear the new attachment. Back on the new surface works once. |
| Unregister a pending ID before installation | Reject that revision before changing the surface. A corrected snapshot can still install. |
| Queue a valid revision, reject a newer one, then correct it | Never install the superseded revision. Block exits or detach until the corrected revision is installed. |
| Fail the second mount creation | The first new mount closes once and the old path stays usable. |
| Replace `[a,b,c]` with `[a,x,y]` | Keep `a`, show `y` above `x` and retire only `b` and `c`. |
| Race a pop from `[a,b,c]` with replacement by `[a,x,y]` | Try callbacks before and after replacement. Check both revision and remaining keys. Try both a late `[a,b]` and a plausible `[a,x]` carrying the newest revision. The helper must prevent the plausible wrong-gesture callback from reaching C#. Neither may remove `y`. Both sides converge on the coordinator's decision. |
| Apply a push, pop and replacement from C# | No request or user observation echoes back. The next real Back emits one request or observation, as appropriate for that surface. |
| Close a retired mount at commit during an animated pop | The outgoing placement finishes visibly, no new placement resolves the retired ID and resources close once. |
| Reassert identical entries with a fresh revision after divergence | The native path is repaired even though the entry list did not change. |
| Change layout while showing a product | The layout change alone produces no application navigation. |

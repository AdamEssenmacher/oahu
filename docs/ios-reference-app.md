# Milestone 12A plan for the iOS reference app

> **Status:** this page is the plan as it was written, kept for the record. Each row of the table below has landed: the [reference app](../samples/ReferenceApp/README.md) has its example and guide, and the [acceptance record](../tests/ios/ReferenceApp/acceptance.md) names the tests that cover it. An Android app, which this plan does not describe, sits beside the iOS one. The [handoff list](#handoff-to-milestone-13) at the end is complete, and the first preview is published.

A developer looking up “How do I edit a task in a sheet?” should be able to run the example, find the SwiftUI view and C# model, and follow a swipe to dismiss all the way to the decision to keep or discard a draft. The same example must catch a regression if a package update silently discards the draft.

That is the unit of work for [12A](roadmap.md). Each pull request adds a working interaction, a check of its outcome and a short guide to reproducing it. The first example proves the package installation. The rest exercise what happens when real controls, managed state and native screen lifetimes interact.

## One app, two ways in

Open **Explore** to find small examples by task. Open **Projects** to use the same techniques together in a small, seeded task planner. **Favorites** shares task identities with Projects. A change in one tab must be visible in the other. No account, network service or external data is required.

Use a native tab view with a stack per tab on iPhone. Offer a workspace menu on iPhone and a sidebar on iPad. Demonstrate a custom slide-out drawer in Explore. Use ordinary SwiftUI controls, modifiers, gestures, animations, environments and previews. A counter remains the smallest example a reader can follow without understanding the planner.

| Planned location | Contents |
| --- | --- |
| `samples/ReferenceApp/README.md` | One local run command, prerequisites, a first run and a searchable “How do I …?” index linking to the guides |
| `samples/ReferenceApp/Contracts/` | Public C# contracts and seam values |
| `samples/ReferenceApp/Shared/` | Cross-platform view models, planner data, scheduling, persistence and adapters |
| `samples/ReferenceApp/Shared.Tests/` | Desktop tests against the packed core and testing library |
| `samples/ReferenceApp/iOS/` | .NET iOS host, app-owned Swift package under `Screens/`, native shell and SwiftUI examples |
| `samples/ReferenceApp/Guides/` | One page per task, linked to the working source and the corresponding gallery destination |
| `tests/ios/ReferenceApp/` | Package restore and build scripts, external XCUITest runner, acceptance cases and manual checks |

Add the consumer index to [the documentation](index.md) with the first working example. Keep test orchestration out of the sample. An ordinary launch must leave the app interactive. A test can select a starting example and reset its data, but it must exercise the same views and public APIs as a regular launch.

## What to build first

Start when the packed build tool and iOS host supply the generator, targets and both runtime frameworks. Coordinate the package test with [#781](https://github.com/AdamEssenmacher/oahu/pull/781) and the multi-runtime build work in [#780](https://github.com/AdamEssenmacher/oahu/pull/780). Keep the existing [host and build probes](../tests/ios/README.md) for their focused diagnostics. Use a single iOS target for the consumer. The optional navigation adapters are not prerequisites.

The rows below are proposed pull requests in landing order. Split a row if necessary, keeping the example, its guide and its test together. After the shell lands, the input and presentation examples can proceed independently. Get the first six into developers' hands before expanding the planner.

| PR | Consumer question and working example | Acceptance check |
| --- | --- | --- |
| 12A.1 | **How do I show my first screen?** Restore the packages, declare a counter in a separate library, generate Swift and host the screen. | Tap Increment. Initial 41 becomes 42 in C# and on screen. Reset restores 41. Run the package and publish checks below in CI from this PR. |
| 12A.2 | **How do I put Oahu screens in tabs?** Build Explore, Projects and Favorites. Push mounted screens in independent native stacks and show the shared count in Favorites. | Push two levels, switch tabs, change a favorite and return. The previous route and updated state survive. Pop one visit without closing another visit to the same item. |
| 12A.3 | **How do I settle typed text?** Use `OahuSettled` for a text field, multiline input and search. Show accept, transform, refuse and replace from C#. | Type `abc` in one burst with uppercase enabled and immediately submit. Saved value and field converge on `ABC`. Retry a refusal, paste, edit mid-string and replace from C# while focused. |
| 12A.4 | **How do I validate a password form?** Bind secure and confirmation fields, move focus, reveal locally and derive whether submission is allowed. | Use synthetic input. A mismatch disables submission, visibility changes preserve the value and managed reset clears both fields. Assert validity and emptiness without exposing text in diagnostics. |
| 12A.5 | **How do I add a flyout or sidebar?** Use the same selection in a menu, split view and custom drawer in Explore. | Cancel a drag without changing workspace. Select a workspace and check the detail and counts. Collapse and expand the layout without changing the selection. |
| 12A.6 | **How do I schedule a task?** Edit an optional due date, time and duration. Contrast an instant with a calendar date and a daily local time. | Set, clear and reopen. Clamp an invalid end time. Check two time zones and a daylight-saving boundary against the documented policy. A date-only value keeps its calendar day. |
| 12A.7 | **How do I edit in a bottom drawer?** Open a sheet with detents, edit a draft and request confirmation on discard. Include a native filter sheet with Cancel and Done. | Clean dismissal closes once. A dirty swipe keeps the draft until confirmed. Cancel preserves it, discard removes it and save updates the presenting row once. Changing detent never edits the draft. |
| 12A.8 | **How do I bind dependent controls?** Use a toggle, enum picker, slider and stepper with derived summary, bounds and conditional visibility. | Refuse a toggle, round a drag, change limits from C# and reset several values together. Controls and summary agree when the gesture ends. |
| 12A.9 | **How do I search and reorder a list?** Add keyed tasks with swipe actions, context menus, selection, filtering, moves and a favorites grid. Undo a batch deletion with fresh mounts. | Move a focused row, update another and remove the selection in a batch. Edits follow the key. Removing a favorite in another tab updates the original detail and Favorites count. |
| 12A.10 | **How do I refresh, cancel and report errors?** Use a deterministic async service, pull to refresh, a busy state, retry and a completion event. | Verify that a newer success leaves the earlier Swift caller waiting until its own request ends. Cancel and dismiss during work. Stale results never replace newer data. Two identical completions produce two occurrences while observed. Hide a preview and verify that only its invocation receives cancellation, its caller waits for cleanup and the details load completes on the same mount. |
| 12A.11 | **How do I reuse an existing view model?** Expose a settings form, command availability and observable collection through the property-change adapters. | Change a property outside the form, replace the collection, then mutate the old one. Only the current source updates the UI. |
| 12A.12 | **How do I open a task from a link?** Route into another tab, embed a child mount and guard an edit during Back or workspace replacement. | Exercise cold and warm links, missing items, cancelled Back and repeated visits. Rebuild from durable keys. A retired child receives no later updates. |
| 12A.13 | **How do I combine these pieces?** Follow a task from creation through scheduling, async save, favoriting, editing and deletion. | Run the complete journey without resetting between screens. Verify the list, detail and Favorites count after a failed save, retry and deletion. |

## Choose ownership by asking what must survive

For each example ask what would still matter if a sheet became a detail column or the screen were recreated. Name the source of truth and explain how a user action reaches it.

| Use case | Decision the guide should teach |
| --- | --- |
| Browse tabs, open a flyout, move focus or reveal a password | SwiftUI owns local interaction state. A drawer can disappear on iPad without changing the active workspace. |
| Change workspace, select a due date or edit a task | C# owns the application value and its rules. Bind an editable for a synchronous proposal. Use a method for an operation with a separate result. |
| Leave a dirty editor | The managed session decides whether leaving is allowed. Native code enforces the guard before dismissing and reports the user's choice. A cancelled gesture leaves the session intact. |
| Show a transient completion message | Deliver an event and let SwiftUI present it. A decision that must survive absence belongs in identifiable pending state until answered. |
| Open a destination | Native code owns ordinary browsing history and transitions. Shared workflow rules decide which task or step is valid. Restore domain keys and create fresh mounts. |

Use the [contract rules](contracts.md) when choosing values. An instant crosses as UTC milliseconds and loses its original offset. For the scheduling example, try separate calendar components for a birthday and local clock components for an alarm. Document conversions and any friction before proposing new public types.

## What makes an example publishable

Each guide starts with the consumer's question and the exact route in the app. Link directly to the hand-written C# contract, its implementation and the SwiftUI view. Explain which pieces Oahu generates, which state belongs to SwiftUI and what the reader should see. Include one failure or cancellation path and a short way to check it. Keep CI instructions in the test directory.

For example, **How do I reject an edit while the field still has focus?** should take a reader to Explore → Text editing → Refuse. Start with an accepted value, type a rejected character and observe the field return to the previous value without losing focus. Try the same character again and show that C# receives a new proposal. Link to the edit policy and the exact `OahuSettled` binding. Explain why the field can briefly show proposed text even though C# has already decided. Use a non-sensitive field for this demonstration.

Give every example a stable identifier shared by the guide index, gallery destination and test case. Check that guide links resolve and that every destination has a guide and an acceptance case. Prefer links to compiled source over copied listings. Document workarounds and track defects with a minimal reproduction. Never hide a framework defect in sample-only state synchronization.

## Package and test procedure

1. Build the runtime frameworks and pack `AdamE.Oahu`, `AdamE.Oahu.Testing`, `AdamE.Oahu.Build` and `AdamE.Oahu.iOS` at one candidate version. Let the runner also accept an already populated candidate feed so milestone 13 can test the exact artifacts it will publish.
2. Copy only the sample sources to an empty directory outside the checkout. Restore with an empty NuGet cache and source mapping that resolves Oahu packages only from that feed. Verify versions and package hashes against the candidates. No repository imports, checked-in generated Swift, generator paths, runtime folder overrides or manual framework copies. The app can reference its own contracts project.
3. Build for `iossimulator-arm64` in fully trimmed Release, verify the app's screens and both runtime frameworks are embedded and launch the installed bundle. Drive actual native controls with XCUITest. Compare the visible result with an independent managed outcome such as a saved summary, validation state or reopened record. Avoid sleeps and retries that retype lost input.
4. Publish the same app for `ios-arm64` with Native AOT, signing and IPA creation disabled. Verify native compilation and linking, inspect the bundle and investigate trim or AOT diagnostics. Record this as a device build. A physical-device run is separate evidence.
5. Run the counter and affected UI cases on relevant changes. Run the whole journey on main when inputs change and on every release candidate. Cover the oldest supported iOS 17 runtime available and the newest supported runtime for editing and presentation, plus an iPad split view. Report missing runtimes or skipped jobs explicitly. Retain build logs and sanitized test results, excluding secure-entry text, screenshots and recordings.

Reuse the focused [text-editing tests](https://github.com/AdamEssenmacher/oahu/tree/main/tests/swift/TextEditing) for fine timing and composition regressions. Keep a repeatable manual checklist for marked text, AutoFill, interactive gestures, VoiceOver, Dynamic Type, reduced motion and rotation. Record OS, device, expected outcome and observed result for each manual run.

## Handoff to milestone 13

See the [acceptance record](../tests/ios/ReferenceApp/acceptance.md) for the guide and test mapping, package identities and remaining manual checks.

- [x] A fresh consumer can follow the first guide from an empty package cache and run the interactive gallery without Oahu source dependencies.
- [x] All rows above have working examples, linked guides and passing acceptance checks. The integrated planner journey passes against the same packages as the counter.
- [x] Simulator results, manual observations, package identities and the Native AOT device publish are recorded for one candidate set. Failures affecting advertised scenarios are resolved or the claim and scope are explicitly revised.
- [x] The release workflow can rerun the consumer checks without rebuilding the packages. Milestone 13 owns final inspection, the standalone setup guide, distribution and preview publication.

Additional native capabilities such as file import, photo selection, sharing and more elaborate animations can use the same example format. Track them separately from the first acceptance set. No new routing library or one-to-one wrapper for every SwiftUI control is required.

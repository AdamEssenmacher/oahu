# Reference app acceptance checks

Run the [packaged consumer check](../README.md#reference-app) from the repository root. For a release candidate, pass the candidate directory and version. Use the same four packages for every runtime. A passing device publish establishes native compilation and linking. It does not exercise physical hardware.

## Find an example

The guide filename identifies the example. Each guide links to compiled sources. [ReferenceAppTests.swift](ReferenceAppTests.swift) drives the corresponding native controls. Each test starts with a fresh app. The journey keeps one process running from task creation through deletion. The Agenda, recovery and adaptive editor tests give each run a separate file and reopen it after termination. The other scripted launches use in-memory examples.

| Guide | Start in the app | Acceptance cases |
| --- | --- | --- |
| [Planner recovery](../../../samples/ReferenceApp/Guides/architecture.md) | Isolated truncated planner at launch | `testPlannerRecovery` |
| [Shared application](../../../samples/ReferenceApp/Guides/architecture.md) | Projects → Agenda | `testAgendaAcrossLaunches`, `testAdaptiveEditorAndSession` |
| [counter](../../../samples/ReferenceApp/Guides/counter.md) | Explore → Counter | `testCounterRoundTrip`, `testLargeTextCounter` |
| [tabs](../../../samples/ReferenceApp/Guides/tabs.md) | Projects → Field guide | `testTwoVisitsShareAFavoriteButKeepTheirOwnHistory` |
| [editing](../../../samples/ReferenceApp/Guides/editing.md) | Explore → Text editing | `testTitleSettlementAndSave`, `testLargeTextEditing`, `testSelectiveRefusal`, `testUppercaseSearch`, `testSearchDeliveryClassification`, `testSearchDeliveryRecovery` |
| [password](../../../samples/ReferenceApp/Guides/password.md) | Explore → Password form | `testPasswordConfirmation`, `testLargeTextPassword` |
| [workspaces](../../../samples/ReferenceApp/Guides/workspaces.md) | Projects → Studio or sidebar, Explore → Workspace drawer | `testRenameAcrossSizeClasses`, `testWorkspaceSelection`, `testWorkspaceChangeWithFavoriteOpen`, `testProjectsTabSelectedAgain`, `testWorkspaceDrawer`, `testAdaptiveEditorAndSession` |
| [schedule](../../../samples/ReferenceApp/Guides/schedule.md) | Task → Schedule | `testScheduleAcrossClockChange`, `testReminderSurvivesZoneChangeAndReopen` |
| [sheets](../../../samples/ReferenceApp/Guides/sheets.md) | Task → Edit task or project → Filters | `testEditorDismissal`, `testNativeFilters`, `testProjectsTabSelectedAgainDuringRename`, `testFavoritesTabSelectedAgainDuringRename` |
| [controls](../../../samples/ReferenceApp/Guides/controls.md) | Explore → Dependent controls | `testDependentControls` |
| [collections](../../../samples/ReferenceApp/Guides/collections.md) | Projects → Field guide | `testFilteredDeletionAcrossTabs`, `testMoveOpenTaskAndDeleteSelection`, `testSearchAndSwipeDelete`, `testNewTaskDraftAndShare` |
| [cancellation](../../../samples/ReferenceApp/Guides/cancellation.md) | Explore → View cancellation | `testRemovingPreviewCancelsOnlyItsInvocation` |
| [refresh](../../../samples/ReferenceApp/Guides/refresh.md) | Projects → Task inbox | `testInboxRefreshOrderRetryAndImport`, `testInboxPullCancelAndDismiss`, `testAdaptiveInbox` |
| [adapters](../../../samples/ReferenceApp/Guides/adapters.md) | Explore → Digest settings | `testExistingSettingsModel` |
| [links](../../../samples/ReferenceApp/Guides/links.md) | Open a task URL | `testLinksDismissListSheets`, `testTaskLinksAndBack`, `testTaskLinkDuringSheetAndAfterDeletion`, `testShareExtension` |
| [journey](../../../samples/ReferenceApp/Guides/journey.md) | Projects → Field guide → New task | `testPlannerJourney` |

## Scope of 0.1.0-preview.1

Native iOS drag reordering is experimental and outside the supported scope of this preview. The [preview notes](../../../docs/releases/0.1.0-preview.1.md#known-ios-limitations) describe the two drag failures and the share extension test timeout. Keep running `testMoveOpenTaskAndDeleteSelection` and `testShareExtension` in the full suite. Both must pass for qualification.

## Check on a simulator or device

Record the package hashes, OS, device, expected outcome and observation for each run. Use disposable example data. Keep only sanitized logs and results. Exclude secure entry values, screenshots and recordings.

| Interaction | Check |
| --- | --- |
| Paste and selection | In Accept mode insert `b` between `a` and `c`. Check the caret and the managed value. Paste two lines in Notes under Uppercase and check both lines. |
| Marked text | Compose a title with a Japanese keyboard. Verify the composition survives until commit and the managed value agrees afterward. |
| AutoFill | Fill the password form using disposable test credentials. Verify the eligibility indicator and that leaving clears both fields. |
| Drawer gestures | Drag the workspace drawer partway closed and release before a third of its width. Check it stays open and the selected workspace is unchanged. |
| Task order | Use a persistent planner. Leave a favorite open in Favorites. In Projects, tap Edit on an unfiltered list of three tasks (A, B, C). Drag A to the end and check that the rows settle in B, C, A order. Drag C, now second, to the top and check for C, B, A. Tap Done and verify the open favorite. Wait for **Changes saved** in **Projects → Agenda** before quitting. Relaunch and verify C, B, A. |
| Share extension | On the first share after launch, tap **ReferenceApp** once. Check that **Oahu note** appears and shows the selected task’s link. |
| Interactive dismissal | Drag the sheet to another detent, then down with a dirty draft. Keep editing should preserve the title and duration. |
| VoiceOver | Navigate the sheet, fail a save, then retry. Verify the error, draft and retry control are discoverable in order. |
| Dynamic Type | At an accessibility size, change the Schedule stepper and check the end time and duration. Check scrolling and access to Save and Cancel. |
| Reduce Motion | With reduced motion enabled, open and close the workspace drawer and check that selection and dismissal still work without the slide animation. |
| Rotation | Rotate an iPad in the Home workspace. Verify Garden stays active and no Studio task is substituted. |

## Local candidate run on December 13, 2026

The isolated consumer used .NET SDK 11.0.100, Xcode 27.2 and the following local packages. The restored archives matched these candidates byte for byte. Reuse the same archives when comparing runtimes. Repacking the same version can produce different hashes.

```text
e1b0b1fd5e7fa6d0e6912edf8537be02820b5bce3d9552170482a865c9e461e0  AdamE.Oahu.0.0.0-local.nupkg
0ae76d7d8f4cd6861d09eca3be6338e763bb199f0123dd2439e8cd239e3ea675  AdamE.Oahu.Build.0.0.0-local.nupkg
e52890d846e7eb762042a8c6c5cd829dc6d83eae06c7dd6b07543d1d40e3880f  AdamE.Oahu.iOS.0.0.0-local.nupkg
```

The fully trimmed Release simulator build and unsigned Native AOT device publish both produced arm64 executables with Screens, OahuRuntime and OahuSwiftUI embedded. The device build produced the native object and linked without trim or AOT warnings. No physical device was used.

| Simulator | Expected | Observed |
| --- | --- | --- |
| iPhone 15 Pro, iOS 17.5 | Full suite including the planner journey | 18 passed |
| iPhone 18 Pro, iOS 27.2 | Full suite including the planner journey | 18 passed |
| iPad Pro 11-inch (M5), iPadOS 27.2 | Workspace selection and both task link cases | 3 passed |

On both iPhones the automated dismissal check expanded a clean sheet, dismissed it, then attempted to dismiss a dirty sheet. Keep editing retained 75 minutes. After discard, reopening showed the original 60 minutes.

On the same iPad simulator at accessibility-large, the editor was expected to preserve a failed draft and expose Retry. A direct check showed a 75-minute draft, the original saved 60 minutes and the reset failure switch. Retry closed the sheet. Schedule showed the expected 03:45 end time. Increasing the duration to 90 minutes moved the end to 04:00. Reopening the editor showed 90 minutes and Cancel returned to the detail.

Manual coverage remains open for paste and selection, marked text, AutoFill, interactive gestures, VoiceOver, scrolling at accessibility sizes, Reduce Motion and rotation.

## Native interaction pass on December 14, 2026

The same three archives above restored into an empty package cache. The isolated Release simulator build and unsigned Native AOT device publish passed. Both iPhones and the iPad ran the same simulator bundle.

- iPhone 15 Pro on iOS 17.5 passed all 20 cases. A clean swipe closed the editor once. A dirty swipe preserved the draft until the user decided. The editor checks the managed phase before presenting because iOS 17 could deliver another presentation update after dismissal.
- iPhone 18 Pro on iOS 27.2 passed 19 of 20 cases in the full run. The schedule test could not reach the example action below the visible rows. After adding a scroll when needed, that case passed on both iPhone runtimes in isolation. The app binary was unchanged.
- iPad Pro 11-inch (M5) on iPadOS 27.2 passed both link cases, sidebar selection and the Explore drawer case. Separate simulator checks at accessibility-large exercised drawer selection, Save, Retry, Cancel and rotation. The failed draft retained 75 minutes while the saved task showed 60. After Retry, reopening showed 75. Garden stayed active across portrait, landscape and portrait again.

The automated checks supplement the manual checklist. VoiceOver focus and announcements, Reduce Motion, marked text, paste, AutoFill and broader accessibility-size scrolling still need hands-on review. No physical device was used.

## Awaitable calls on December 14, 2026

Built the runtime frameworks and all three packages locally from PR #800 at `8e9acc11`. The isolated consumer restored byte-identical packages into an empty cache. The unsigned Native AOT device publish passed. The same fully trimmed simulator build passed 20 of 20 tests on the iPhone 15 Pro (17.5) and 20 of 20 on the iPhone 18 Pro (27.2).

```text
1cf776c524ace60c49bda862769a56a9a022ad33c58035977fb28c4124b20fa4  AdamE.Oahu.0.0.0-await.800.nupkg
9a4a3ba643ceec7d2c605f8d82031ac028d809ccaeff3413b26b86875ff3c286  AdamE.Oahu.Build.0.0.0-await.800.nupkg
db7c91d04b594f71876f326e2b38e4f3d38e2053689e5e2a52f5514ad4836300  AdamE.Oahu.iOS.0.0.0-await.800.nupkg
```

In `testInboxRefreshOrderRetryAndImport`, request 2 succeeded while the held caller still showed zero returns. Releasing request 1 resumed that caller once without a second success event or a change to the suggestion. Explicit managed cancellation also resumed a held caller. In the planner, a failed awaited save retained the draft, Retry committed it and an awaited inline rename updated both tabs.

Two disposable iOS 17.5 builds tested the overlap assertion. One omitted `await` on the held call. The other started it synchronously and awaited the next event. Both reported one return before release and failed the expected zero-return assertion. At the #800 baseline, Swift task cancellation did not reach the managed operation.

## Invocation cancellation on December 14, 2026

Built the runtime frameworks and three packages from PR #809 at `650e7ac5`. The isolated consumer used an empty package cache. All three restored archives matched the local feed byte for byte. The unsigned Native AOT publish produced the device object for `ios-arm64`. Both simulators ran the same fully trimmed Release build for `iossimulator-arm64`.

```text
fcfa9429dbb136b233ccd9dc0e626e6ea893241b5711d073c79c5c6f2b357849  AdamE.Oahu.0.0.0-cancel.809.nupkg
6ce840f8fa60eeb13c3196c852af1768df43b6a6aeb968471c840852c31afaeb  AdamE.Oahu.Build.0.0.0-cancel.809.nupkg
f19d256951c8c7e1e203aaae4f5fc447401fe68bff442fd991e32f9c4794f8aa  AdamE.Oahu.iOS.0.0.0-cancel.809.nupkg
```

In `testRemovingPreviewCancelsOnlyItsInvocation`, hiding the preview on a live mount put C# into cleanup while the independent details call kept loading. Swift still showed zero returns. Finishing details let cleanup complete, the preview published Cancelled and the caller returned once. Showing the preview again and completing it normally advanced the count to two.

For a negative control, a disposable copy on iOS 17.5 replaced `await model.loadPreview()` with `await Task { await model.loadPreview() }.value`. The same test failed waiting for **Preview: Cleaning up** after hiding the view. The independent Swift task kept the call alive.

The full suite passed 21 of 21 cases on iPhone 15 Pro (iOS 17.5) and 21 of 21 on iPhone 18 Pro (iOS 27.2). Device verification covered publishing only.

## Scoped gallery, calendar types and text settlement · December 17, 2026

The fully trimmed simulator Release build used the freshly packed feed from the 12A branch rebased onto 36b4e68a. The isolated consumer restored all three packages byte for byte. The unsigned ios-arm64 publish produced the Native AOT object. Device verification covered publishing only.

On iOS 27.2 all 22 cases passed in the suite run, then the added reminder case passed separately on the same app. On iOS 17.5 the targeted cases passed for title settlement, a refused digit followed by a letter, the spring clock change, moving and restoring tasks, and the reminder. Setting the picker to 09:15 preserved the minutes after switching to London and reopening. The schedule check also asserted the initial calendar day was March 8, 2026. Both runs used the same app binary.

```text
585eb16a585a9d3a99ca5a7599935bae958d4b6a90c9f094fd846922f5f7feb5  AdamE.Oahu.0.0.0-local.nupkg
da676836c5153fa7b634e589b5fe3917b7c19a4163407aebbab693abe54b06d7  AdamE.Oahu.Build.0.0.0-local.nupkg
e710689e9594228d98eef9ecef1f53fe07db22a4e7e11681545b8017b98530b7  AdamE.Oahu.iOS.0.0.0-local.nupkg
```

After rebasing onto bf5dd634, a second isolated Release build passed the four focused checks on iOS 27.2 for selective refusal, scheduling across the clock change, the reminder and moving and restoring tasks. The unsigned Native AOT publish also passed again. The restored package hashes for this run follow.

```text
edbc08b1cca02f3316f2c46e3fb1fce4f506b3081618b3a725775634fd816f92  AdamE.Oahu.0.0.0-local.nupkg
5060a217dd86631aa03f9469f54609f06b0a4b9ecf3b991754fca02177e25776  AdamE.Oahu.Build.0.0.0-local.nupkg
3e80624738c4de2a94b5bec0f43b3ae79c958fe1d5bacf8485ce3ee1aeea1c8a  AdamE.Oahu.iOS.0.0.0-local.nupkg
```

## Scoped host factory · December 17, 2026 · iOS 27.2

The isolated Release consumer used the factory overload of CreateContainer from a915653b. All three restored Oahu packages matched the freshly packed feed. The simulator passed testPlannerJourney and testTaskLinksAndBack. The unsigned ios-arm64 publish produced the Native AOT object. Both outputs included Screens, OahuRuntime and OahuSwiftUI.

```text
08f0de8e1044fc551b8c3fbde534acb293bf7fa3f14d64ddaad809e5508d9699  AdamE.Oahu.0.0.0-local.nupkg
b79445da903b5a239ec6ed457be19754b45628f4fce9dc0c4a9e26f1e71996ce  AdamE.Oahu.Build.0.0.0-local.nupkg
df2a073066f677ed6d224e6d7ab17acf60d70c59716ffebd3f7a0ee536992706  AdamE.Oahu.iOS.0.0.0-local.nupkg
```

## Full regression · December 17, 2026 · 31726e33

One build of the fully trimmed Release app ran on both arm64 simulators. All 23 cases passed on the first run on each simulator, including the planner journey, cold and warm links, deferred navigation, date and time settlement, and selective text refusal. The unsigned ios-arm64 publish produced the Native AOT object. Both outputs contained Screens, OahuRuntime and OahuSwiftUI. No physical device was exercised.

| Simulator | Passed | Failed | Suite time |
| --- | ---: | ---: | ---: |
| iPhone 15 Pro, iOS 17.5 | 23 | 0 | 344 s |
| OAHU Preview, iOS 27.2 | 23 | 0 | 503 s |

The [Android run](../../android/ReferenceApp/acceptance.md#full-regression) used the same feed, packed once with .NET 11.0.100 and Xcode 27.2. Both isolated consumers used fresh NuGet caches and locally cached third-party dependencies. Each restored Oahu archive matched the feed byte for byte. Both consumer builds had zero warnings and errors. Swift framework packaging emitted Sendable capture warnings in SettledText.swift and Xcode diagnostics about commands with exit code 0 and no further output.

```text
6b52b39e23cb820d3779d20a6e9223a8f2e7f77c75ef68a64df6391d82d9f662  AdamE.Oahu.0.0.0-local.nupkg
d51f7f97881479b7abe9dba383213dc61ee4a9353eace1240079b8f857057dfc  AdamE.Oahu.Android.0.0.0-local.nupkg
8c8c3da4c7f56c203b9fd52fd57f8c1215efd03b3eda08f45d7f268165e23367  AdamE.Oahu.Build.0.0.0-local.nupkg
63e148c8f5ef483d5c24682e4c5dfa1c76aa32ced6680b4dc6b4914e1bbe9478  AdamE.Oahu.iOS.0.0.0-local.nupkg
```

## Adaptive layout and lifecycle · December 17, 2026

The phone target now declares both landscape orientations alongside portrait. The iPad still supports all four orientations. The isolated Release build restored the three iOS packages byte for byte from the feed in the full regression record for `31726e33` above. The unsigned device publish produced the Native AOT object.

| Simulator | Cases passed |
| --- | --- |
| iPhone SE (3rd generation), iOS 17.5 | Both adaptive checks, editor dismissal, planner journey and workspace drawer (5) |
| iPhone 18 Pro, iOS 27.2 | Both adaptive checks and editor dismissal (3) |
| iPad Pro 13-inch (M5), iPadOS 27.2 | Both adaptive checks, workspace selection and both task-link cases (5) |

The Home workspace and dirty title survived landscape, backgrounding and return to portrait. Keep editing and Save retained the 75-minute duration. The Favorites and Projects visits showed the same updated task after rotating the other way. Relaunching started in Studio with the original Home task and favorite state. A held inbox request returned once after rotation and resume. On iPad the split view kept Home selected when hiding and showing its sidebar.

On the iPhone 15 Pro Max (17.5), the original inbox check failed at **Refreshing inbox** after the stack changed to a split view. After moving cancellation and counters to the navigation visit, the strengthened check passed on that device and the iPhone 18 Pro (27.2). It completes one refresh before holding the next, then verifies delivery 2, two completions and one held return after rotation, backgrounding and release. The Max also passed explicit cancellation, tab changes, Back and refresh ordering. The iPad Pro passed workspace replacement with a held reply.

The first SE run checked Save before the rotation transition settled. The final checks wait for the window bounds and a hittable Save button, and accept background or suspended before reactivation. These checks cover app relaunch and foreground transitions. They do not simulate scene eviction under memory pressure or dragging an iPad window divider.

## Accessibility and large text · December 17, 2026

The Release consumer used the four-package feed recorded above. The iPhone SE (3rd generation) on iOS 17.5 and the iPhone 18 Pro on 27.2 ran the large-text cases at the largest accessibility category. Each launches with an app-local content size override. Other tests keep the simulator's text size.

- Explore and Counter expose a single Count element with a changing value and separate Increment and Reset buttons.
- Text editing exposes the policy as a menu at accessibility sizes. Select Uppercase, save, replace the title and scroll back to compare the field, Managed and Saved. The replaced value differs from the saved snapshot.
- Password form exposes two named secure fields. Revealing one leaves confirmation secure. Submit stays disabled for an empty form.

The tests run XCTest audits for clipped text, element descriptions, hit regions and traits on the displayed states. Use the [screen reader walkthrough](../../../samples/ReferenceApp/README.md#try-a-screen-reader) for speech, focus traversal and drawer behavior. These checks cover selected screens and do not assess every page or contrast.

An earlier standard-size search run on 17.5 displayed `MA` in both the field and Query after the test sent `map`. The same test passed on retry. Retain the rapid-input regression. The matching field and query do not tell us where the final character was lost.

## Review regressions

Run `testRenameAcrossSizeClasses` on a Max-size iPhone. The iPhone 15 Pro Max on 17.5 switched from the compact workspace menu to a regular layout in landscape. A dirty inline title survived the return to portrait. Keep editing and Discard both worked. This case skips on devices that do not cross the boundary.

On both tested runtimes, opening a link dismissed New task and Filters. Back from a link into Garden showed Garden without the prior search. Bulk deletion kept the task unstarred in the other tab, and the destructive action was disabled when only that hidden task remained marked.

The packaged check also runs [contract checks](../../ReferenceApp/ContractChecks.cs) on a single-threaded Oahu loop. They check a supplementary Unicode letter, a refused digit, cancellation during a write, preservation of the draft and successful retry.

## Inbox Back transition · December 17, 2026

Record the simulator during `testInboxRefreshOrderRetryAndImport`. Step through Back immediately after **Add to project**. While the outgoing labels are visible, **Completed refreshes** should stay at 2 and **Held calls returned** at 1. Checking only the destination misses a reset during the slide.

On the iPhone 18 Pro (27.2), both labels changed to zero during Back at `1af63d0f`. With a fresh visit created on the next push, the recording showed 2 and 1 until the labels slid out of view. The three inbox tests passed on that phone and the iPhone 15 Pro Max (17.5). Workspace replacement passed on the iPad Pro (27.2).

`testInboxPullCancelAndDismiss` checks the next visit. Both counters start at zero, the last suggestion survives, and one new refresh counts once.

## Search input delivery · December 17, 2026

`testUppercaseSearch` still sends `map` as one XCTest burst. On simulator launches with `OAHU_CHECK_SEARCH=1`, [SearchDelivery](../../../samples/ReferenceApp/iOS/Screens/Sources/Screens/SearchDelivery.swift) exposes two bounded sequences on the Query label. One records changes from the focused search field. The other records proposals reaching the model binding. Only the expected search prefixes are recognized. A UIKit notification alone can be stale during a SwiftUI write.

| Evidence after the original burst | Action |
| --- | --- |
| Field and managed query both show `MAP` | Check the filtered results. |
| Both traces show only `m`, or both show `m` then `ma`, and both outputs show exactly the corresponding uppercase prefix | Fail as **Search input delivery failure** with the missing suffix. Do not retry. |
| Either trace saw `map` but settlement is wrong, or the outputs disagree | Fail as a settlement mismatch without typing again. |
| Evidence for a short result is missing, duplicated or ambiguous | Fail as inconclusive without typing again. |

`testSearchDeliveryClassification` exercises the decisions. `testSearchDeliveryRecovery` deliberately supplies just `m`. Only this control types `ap` once after confirming the expected prefix, then checks both outputs and filtering. A short burst does not establish whether the cause was automation or an app stall. The [contract checks](../../ReferenceApp/ContractChecks.cs) also supply the proposals for `MAP` and `MMAP` without a keyboard, including a legitimate repeated letter.

On the same packed feed, the six focused cases passed on the iPhone SE (17.5) and iPhone 18 Pro (27.2). They cover classification, recovery, the original search burst, immediate Save, selective refusal and large text. The unsigned Native AOT publish passed. In a temporary 17.5 build with an 80 ms pause after the first UIKit edit, the earlier harness recovered three of three short bursts and passed. Against that same fixture, the strict test failed with `UIKit m / Binding m, field=M, Query: M` and reported missing `ap` without retrying. The separate recovery control passed. In a separate temporary build, deliberately settling `map` as `MA` failed without recovery. Neither fault is in the sample.

## Max-size phone checks · December 18, 2026

Run `testRenameAcrossSizeClasses` on a phone that switches to a sidebar in landscape. On the 18 Pro Max (27.2), returning to portrait with a dirty title and tapping Favorites switched tabs without an alert. A diagnostic check returned to Projects and found the draft intact. Presenting the alert at the tab container lets the user keep editing or explicitly discard before continuing. Verify both choices.

The adaptive cases now verify that the app has resumed in the foreground with landscape bounds before rotating back. Record any XCTest animation-completion timeouts separately from failed assertions. The extra checks do not eliminate every wait on 27.2.

At the largest Dynamic Type size, audit Explore before opening Counter. On 17.5 the original Max layout reported clipped text, sometimes without an element. Shortening individual labels did not resolve it. The gallery now gives the icon and wrapping title separate views at accessibility sizes. Text editing uses separate action rows with stable labels at all sizes. Keep the clipping, description, hit region and trait audits enabled.

A supplemental 18 Pro (27.2) check at the largest text size scrolled to Schedule, advanced the stepper from 60 to 75 minutes across the New York clock change, checked the end time of 03:45 and returned to the editor. Save and Cancel were present and Cancel dismissed the editor. This does not establish spoken announcements or focus order.

On the dedicated regular 18 Pro (27.2), one full run reported a small hit area in Text editing. The issue attachment did not identify the control. The unchanged audit passed on that simulator on repeat and four times on a second 18 Pro. A separate check measured the policy menu, Save and Replace from C# at 77, 93 and 155 points high respectively. All three exceeded 44 points in width and were hittable after scrolling as needed. These observations leave the original warning unexplained.

The first full Max runs on 17.5 and 27.2 both passed the clipping checks and the rename guard. The 27.2 Max took 555 seconds for the rename case, including repeated animation waits. The dedicated regular Pro skips that case by design because the workspace menu remains visible in landscape.

## Persistent Projects split view · December 18, 2026

Use the same packed feed from `8e7849e4` for both builds. Compare the three adaptive tests on an iPhone 18 Pro Max running 27.2. Count XCTest's missing animation-completion notifications separately from assertion failures. Both versions passed these assertions.

| Test | Separate compact and regular containers | One split view | Missing notifications before → after |
| --- | ---: | ---: | ---: |
| `testAdaptiveEditorAndSession` | 653.6 s | 54.7 s | 10 → 0 |
| `testAdaptiveInbox` | 17.7 s | 17.1 s | 0 → 0 |
| `testRenameAcrossSizeClasses` | 555.8 s | 20.1 s | 9 → 0 |

A standalone SwiftUI comparison reproduced the waits when replacing the navigation container on rotation. Keep the Projects split view mounted and let SwiftUI collapse it. These timings describe the test runner's wait, not how long the app took to respond.

On compact phones, `testWorkspaceSelection` checks that the menu is the only button on the Projects navigation bar, both initially and after one Back from Garden. On iPad, check that changing workspace with a held reply cancels it and that hiding and showing the sidebar preserves the selected project.

The 15 Pro Max (17.5) and 18 Pro Max (27.2) each passed 33 cases. The 18 Pro (27.2) passed 32 and skipped the Max-only rename case. The SE (17.5) passed workspace selection and three large-text audits. The iPad Pro (27.2) passed both adaptive cases, workspace selection and three link cases. No run reported a missing animation-completion notification.

After moving the inbox counters into SwiftUI state, a separate recording on the 18 Pro showed 2 completed refreshes and 1 held call returned until the labels slid out of view. Back and reopen started a new visit at zero.

## Planner recovery · December 18, 2026

One trimmed simulator build passed recovery and Agenda across launches on an iPhone 15 Pro Max (17.5) and an iPhone 18 Pro Max (27.2). The 18 Pro Max also passed the planner journey and task links with Back. The unsigned device publish produced the Native AOT object. No physical device was used.

After Cancel, Try again and termination, the same test file still opened the recovery screen. After Start over, the saved completion survived relaunch. On both simulators, the single backup contained the original byte and the active JSON held both workspaces and the completed task.

The shared suite passed 25 tests. All runs used one local feed packed from `fc2432ba` with the sample changes for #918. Package SHA-256 values for both platforms follow.

```text
64f39ff8c750840d0fe6424674747c24c6bae0bcef8ad16b6b3ceea9d78dadc9  AdamE.Oahu.0.0.0-local.nupkg
cd44e212b2bf2a531903aa5075ab143b36155a0240d789c925c2c164ecf1084a  AdamE.Oahu.Android.0.0.0-local.nupkg
6ef23bf47ea24bf9391ffe1192d84a355fc1882a8619a13e1bbc6e378a702a9d  AdamE.Oahu.Build.0.0.0-local.nupkg
9b665a0cd1e1b4deb439f55fe4f4d09b0d5208e1dfd814e1ce36dbc0b0711115  AdamE.Oahu.Testing.0.0.0-local.nupkg
270af66c4d3b7e2adc522eba5026f1fb352dfe3564964ba207cf0eab39a21f98  AdamE.Oahu.iOS.0.0.0-local.nupkg
```

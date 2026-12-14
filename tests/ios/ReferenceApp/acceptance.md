# Reference app acceptance checks

Run the [packaged consumer check](../README.md#reference-app) from the repository root. For a release candidate, pass the candidate directory and version. Use the same three packages for every runtime. A passing device publish establishes native compilation and linking. It does not exercise physical hardware.

## Find an example

The guide filename identifies the example. Each guide links to compiled sources. [ReferenceAppTests.swift](ReferenceAppTests.swift) drives the corresponding native controls. Each test starts with a fresh app. The journey keeps one process running from task creation through deletion.

| Guide | Start in the app | Acceptance cases |
| --- | --- | --- |
| [counter](../../../samples/ReferenceApp/Guides/counter.md) | Explore → Counter | `testCounterRoundTrip` |
| [tabs](../../../samples/ReferenceApp/Guides/tabs.md) | Projects → Field guide | `testTwoVisitsShareAFavoriteButKeepTheirOwnHistory` |
| [editing](../../../samples/ReferenceApp/Guides/editing.md) | Explore → Text editing | `testTitleSettlementAndSave`, `testUppercaseSearch` |
| [password](../../../samples/ReferenceApp/Guides/password.md) | Explore → Password form | `testPasswordConfirmation` |
| [workspaces](../../../samples/ReferenceApp/Guides/workspaces.md) | Projects → Studio or sidebar, Explore → Workspace drawer | `testWorkspaceSelection`, `testWorkspaceDrawer` |
| [schedule](../../../samples/ReferenceApp/Guides/schedule.md) | Task → Schedule | `testScheduleAcrossClockChange` |
| [sheets](../../../samples/ReferenceApp/Guides/sheets.md) | Task → Edit task or project → Filters | `testEditorDismissal`, `testNativeFilters` |
| [controls](../../../samples/ReferenceApp/Guides/controls.md) | Explore → Dependent controls | `testDependentControls` |
| [collections](../../../samples/ReferenceApp/Guides/collections.md) | Projects → Field guide | `testMoveOpenTaskAndDeleteSelection`, `testSearchAndSwipeDelete`, `testNewTaskDraftAndShare` |
| [refresh](../../../samples/ReferenceApp/Guides/refresh.md) | Projects → Task inbox | `testInboxRefreshOrderRetryAndImport`, `testInboxPullCancelAndDismiss` |
| [adapters](../../../samples/ReferenceApp/Guides/adapters.md) | Explore → Digest settings | `testExistingSettingsModel` |
| [links](../../../samples/ReferenceApp/Guides/links.md) | Open a task URL | `testTaskLinksAndBack`, `testTaskLinkDuringSheetAndAfterDeletion` |
| [journey](../../../samples/ReferenceApp/Guides/journey.md) | Projects → Field guide → New task | `testPlannerJourney` |

## Check on a simulator or device

Record the package hashes, OS, device, expected outcome and observation for each run. Use disposable example data. Keep only sanitized logs and results. Exclude secure entry values, screenshots and recordings.

| Interaction | Check |
| --- | --- |
| Paste and selection | In Accept mode insert `b` between `a` and `c`. Check the caret and the managed value. Paste two lines in Notes under Uppercase and check both lines. |
| Marked text | Compose a title with a Japanese keyboard. Verify the composition survives until commit and the managed value agrees afterward. |
| AutoFill | Fill the password form using disposable test credentials. Verify the eligibility indicator and that leaving clears both fields. |
| Drawer gestures | Drag the workspace drawer partway closed and release before a third of its width. Check it stays open and the selected workspace is unchanged. |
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

# Android reference app acceptance

[Build and launch the packed consumer](../../../samples/ReferenceApp/README.md#run-on-android), then run the Python checks with the serial of the same unlocked emulator. Each check restarts the app. The editing check uses Android input events and reads the installed app's accessibility tree. Keep the emulator's hardware keyboard enabled so the controls fit above the keyboard.

| Example | Check | Expected behavior |
| --- | --- | --- |
| [Accessibility and large text](../../../samples/ReferenceApp/Guides/editing.md) | [check_accessibility.py](check_accessibility.py) | Check the selected tab, navigation label, touch targets, policy choices, settled title and secure fields at 200% text. |
| [Planner recovery](../../../samples/ReferenceApp/Guides/architecture.md) | [check_recovery.py](check_recovery.py) | Cancel and retry on a truncated file, confirm recovery, edit the examples and relaunch. |
| [Shared application](../../../samples/ReferenceApp/Guides/architecture.md) | [check_agenda.py](check_agenda.py) | Complete a task, check the workload across a process restart, reopen and navigate to the detail. |
| [Counter](../../../samples/ReferenceApp/Guides/counter.md) | [check_counter.py](check_counter.py) | Increment from 41 to 42, leave and return at 42, then reset to 41. |
| [View cancellation](../../../samples/ReferenceApp/Guides/cancellation.md) | [check_cancellation.py](check_cancellation.py) | Hide a loading preview, release cleanup, retry and leave during cleanup on a later visit. |
| [Text editing](../../../samples/ReferenceApp/Guides/editing.md) | [check_editing.py](check_editing.py) | Save immediately after typing, keep the next key after rejecting a digit, check the caret after refused backspaces, replace from C#, insert within a title, save from the keyboard, edit multiline notes and filter with a settled query. |
| [Password form](../../../samples/ReferenceApp/Guides/password.md) | [check_password.py](check_password.py) | Check focus, matching, visibility controls, Submit, Reset and clearing across visits. |
| [Dependent controls](../../../samples/ReferenceApp/Guides/controls.md) | [check_controls.py](check_controls.py) | Refuse Alerts before permission, change delivery and plays, drag and clamp volume, hide and restore settings, then reset. |
| [Digest settings](../../../samples/ReferenceApp/Guides/adapters.md) | [check_digest.py](check_digest.py) | Save a changed frequency, replace the device collection and verify only current devices update the form. |
| [Planner journey](../../../samples/ReferenceApp/Guides/journey.md) | [check_planner_journey.py](check_planner_journey.py) | Create, schedule, fail, retry, star, rename from Favorites and delete from Projects in one process. |
| [Task favorites](../../../samples/ReferenceApp/Guides/collections.md) | [check_favorites.py](check_favorites.py) | Star a task from its detail, reopen the starred gallery row and remove the star. |
| [Task creation](../../../samples/ReferenceApp/Guides/collections.md) | [check_task_creation.py](check_task_creation.py) | Keep and discard drafts, filter, search, swipe a result and undo. |
| [Filtered selection](../../../samples/ReferenceApp/Guides/collections.md) | [check_filtered_deletion.py](check_filtered_deletion.py) | Unstar one of two marked tasks in another tab. Only the task still matching the filter can be deleted. |
| [Task list](../../../samples/ReferenceApp/Guides/collections.md) | [check_task_list.py](check_task_list.py) | Move a task with another visit open, delete two tasks together, undo and reuse the restored detail. |
| [Task identity](../../../samples/ReferenceApp/Guides/collections.md) | [check_task_identity.py](check_task_identity.py) | Switch workspaces with a draft, add a duplicate title, delete one from Favorites and undo while its detail stays open. |
| [Task editing](../../../samples/ReferenceApp/Guides/sheets.md) | [check_task_editor.py](check_task_editor.py) | Expand and dismiss, guard dirty drafts, discard, fail and retry, reject an empty title. |
| [Scheduling](../../../samples/ReferenceApp/Guides/schedule.md) | [check_task_schedule.py](check_task_schedule.py) | On an English Pixel, drive both pickers, switch zones, check duration bounds and reopen across midnight. |
| [Inline rename](../../../samples/ReferenceApp/Guides/sheets.md) | [check_task_rename.py](check_task_rename.py) | Protect Back, Up and tab changes, then save across visits. |
| [Task links](../../../samples/ReferenceApp/Guides/links.md) | [check_task_links.py](check_task_links.py) | Open cold and warm, ignore malformed links, guard rename, replace the stack and resolve by key after deletion. |
| [Deferred links](../../../samples/ReferenceApp/Guides/links.md) | [check_task_deferred.py](check_task_deferred.py) | Keep the newest destination, guard a sheet, retry a failure and resume navigation after successful sheet and inline saves. |
| [Tab history](../../../samples/ReferenceApp/Guides/tabs.md) | [check_inbox.py](check_inbox.py) | Revisit the inbox across tab changes. |
| [Task inbox](../../../samples/ReferenceApp/Guides/refresh.md) | [check_inbox.py](check_inbox.py) | Check a late reply, offline retry, import, pull gesture, cancellation, tab retention and Back. |
| [Workspace menu and drawer](../../../samples/ReferenceApp/Guides/workspaces.md) | [check_workspaces.py](check_workspaces.py) | Switch projects, verify favorites and visits, dismiss by gesture, Close, scrim and Back. |
| [Orientation and lifecycle](../../../samples/ReferenceApp/Guides/workspaces.md#rotate-and-resume-a-live-workspace) | [check_adaptive.py](check_adaptive.py) | Rotate a dirty sheet, resize, resume a held request and replace the activity in the same process. |
| [Workspace sidebar](../../../samples/ReferenceApp/Guides/workspaces.md) | [check_workspace_resize.py](check_workspace_resize.py) | Widen a portrait phone emulator during an inbox request, change workspaces and restore the original display size. |
| [Recreation](../../../samples/ReferenceApp/Guides/links.md) | [check_restore.py](check_restore.py) | Restore Favorites and Projects task routes, Schedule, Back, a saved star and a hidden visit after process death. |

## Keyboard setup for the editing checks

Enable the emulator's hardware keyboard and turn off **Show virtual keyboard** in the physical keyboard settings. Run `adb -s emulator-5554 shell am get-config` with your emulator's serial. The configuration should contain `-qwerty-`. The [reference app workflow](../../../.github/workflows/android-reference.yml) enables this keyboard on both API levels and checks the configuration before running the suite. Setting `show_ime_with_hard_keyboard` to `0` alone leaves an emulator without a hardware keyboard unchanged.

On an API 28 Google APIs Pixel 8 emulator, a temporary trace of the Title transformation recorded the edits delivered by a single `input text abc` before an immediate Save. Without a hardware keyboard, four of six fresh launches received the wrong sequence (`aa` once, `ab` twice and `ac` once). The field and model uppercased the edits they received and Save kept that result. With a hardware keyboard, all six received `abc` and saved `ABC`. The check still sends the burst once and taps Save without reading the screen in between.

## Minimum Android version

On API 28, use a JDK 21 installation with `JAVA_HOME` set and an Android SDK with platform 37.0 and Build Tools 36.0.0 under `ANDROID_HOME`. The shell hierarchy dump waits for a second of inactivity and times out while the insertion cursor blinks. The [test reader](reader/Snapshot.java) runs in a separate instrumentation APK on that emulator. It samples only the gallery window, waiting briefly for idle, and never enters the release APK. The suite removes it when finished. API 36 uses the regular shell dump.

## December 16, 2026 · API 36 · arm64

The isolated Release build restored the following locally packed archives byte for byte. On the Pixel emulator, typing `abc` under Uppercase and immediately tapping Save showed `ABC` in the field and both labels. Two refused edits left it intact. Replace from C# changed the field and managed label while Saved stayed at `ABC`. In Accept, typing in the middle preserved the insertion position and Enter saved the title.

Notes kept two uppercase lines and refused a deletion. Typing `map` under Uppercase showed `MAP` in the search field and Query, leaving only Pocket map. Closing and reopening preserved the fields and query. Android Back returned to the editor.

Clipboard paste, real input method composition and accessibility-size layouts need separate hands-on checks.

```text
ab1c8aa6831909601a2eda65e69ef8f80edeb358f2aa928c09a2dd6642bc99cc  AdamE.Oahu.0.0.0-local.nupkg
d6d5fd040f9bcb46554a5bd89d6be671700defdeb3a2b122623a6551bef9aecb  AdamE.Oahu.Android.0.0.0-local.nupkg
6c9e17bf8378385ff598c4604ff79b0421aaec19545ea708df330b5fc02b9a2a  AdamE.Oahu.Build.0.0.0-local.nupkg
```

## Password form · December 16, 2026 · API 36 · arm64

The Pixel emulator ran the isolated Release APK built from the archives below. Next moved focus to confirmation. Incomplete and equal-length mismatched confirmations kept Submit disabled. Correcting the last character enabled it. Done cleared focus without submitting. Show and Hide preserved the match. Submitting while revealed, resetting one entry and leaving with two matching entries each returned the form to empty fields, disabled buttons and Show password.

The test inspects focus, secure field semantics, button states and the visibility toggle label. It does not inspect rendered characters. Verify masking and password manager AutoFill separately with disposable input. Keep field contents, UI dumps, screenshots and recordings out of acceptance artifacts.

```text
57e81deab49c5f88a32e849aad99089f2f6cfebdadcfa826bb1a4882253f47a7  AdamE.Oahu.0.0.0-local.nupkg
b4e5f0ba46daf4a8ea801c1bb0c691a7a78a00d6050349cd04e1fd3fd08a25c8  AdamE.Oahu.Android.0.0.0-local.nupkg
48dd5a9edc68b64fb2a40e4c2253b5c2db0a955bdf91c6cfffe945b693308973  AdamE.Oahu.Build.0.0.0-local.nupkg
```

## Dependent controls · December 16, 2026 · API 36 · arm64

The isolated Release APK used packages built after rebasing onto cf4f0f8b. The Pixel emulator kept Alerts off both after a refused edit and after granting simulated permission. Switching on showed Daily · 50% · 1x. After selecting Weekly and increasing plays, a drag settled at 70%. Lowering the maximum clamped the volume to 30% and disabled the button. Dragging to the midpoint then produced Weekly · 15% · 2x.

The play buttons disabled at one and five. Switching off hid the controls. Switching back on restored Weekly · 15% · 4x and the 30% maximum. Reset required permission again and restored the original defaults.

```text
f7e9fa0356dcd6e101f7fd3cf1409f3b4d51f76fe084e49856c1a4c9d7390748  AdamE.Oahu.0.0.0-local.nupkg
ed0898f25da780dde535dc8ad17a60467fcac2d0e6a5c57aab4657ba8c97851d  AdamE.Oahu.Android.0.0.0-local.nupkg
ae075f3d7738a43a5aef3c5c7f287ede127f7e4f4051e09c7d4403331d7f6171  AdamE.Oahu.Build.0.0.0-local.nupkg
```

## Digest settings and task favorites · December 16, 2026 · API 36 · arm64

The isolated Release APK started with a saved weekly digest. Turning on Daily digest enabled Save frequency while the summary stayed weekly. Saving changed the summary to daily and disabled the button. Apply preset switched the form back to weekly, enabled Save and replaced Personal phone and Tablet with Desktop and Work phone.

Updating the old collection changed only the Previous line. Updating the current collection renamed Work phone to New phone and added New watch after it. Saving weekly disabled Save. Reopening preserved both lists. Applying the preset again restored Personal phone and Tablet and moved the updated list to Previous. The dependent controls check also passed on this build.

Adding Check the proof to Favorites changed the gallery row to ★ Check the proof. The reopened detail offered Remove from Favorites. Removing the favorite restored the original row. This checks the shared board’s derived row state through Compose. Reorder, bulk delete and undo remain iOS interactions.

```text
aa43acbe4a836ded97ee89c3fdd416c89198c1a5fed75851a95cb23bb58df605  AdamE.Oahu.0.0.0-local.nupkg
4f76cb4fa886c9ea1e2e0b3aa6f2ff45bbcc4e2b5e810cb29e7e014c7d568a26  AdamE.Oahu.Android.0.0.0-local.nupkg
8312a880e21f73e0598df75eb04a82c60851d5a696fadae9767bbcf49a8d4415  AdamE.Oahu.Build.0.0.0-local.nupkg
```

## View cancellation · December 16, 2026 · API 36 · arm64

The isolated Release APK ran on the Pixel emulator. Hiding a loading preview showed Cleaning up with zero calls returned. Show preview was disabled and details kept loading. Finish details changed details to Loaded and the preview to Cancelled with one return. A second preview showed Coastal trail with two returns. Hiding the completed preview kept that count.

On the next visit the counter started at zero. Pressing Android Back during preview cleanup and reopening showed a cancelled preview, a fresh details load and zero returns for the new visit.

```text
fbcfc6765182c94e2a289d64f20dd98be98e05b50ca7e4730ed5199784c3588b  AdamE.Oahu.0.0.0-local.nupkg
9d435fb5d310c21b36d053019491d9214ba5a1a9d51835aa08132059408c5457  AdamE.Oahu.Android.0.0.0-local.nupkg
865bb6873da325dbcb00883593327730024e3fa1f75f625ca0c04e019abb3e87  AdamE.Oahu.Build.0.0.0-local.nupkg
```

## Task inbox · December 16, 2026 · API 36 · arm64

The first launch timed out during process startup. After restarting the Pixel emulator with 4096 MB of memory, the same installed Release APK passed both inbox scenarios. The favorites, password and counter checks passed with the new navigation.

At 420 dpi the emulator reported a 125 px target for Hold and Release. After increasing the minimum height of the example controls, the rebuilt APK cold-launched successfully. Both inbox scenarios passed again, including checks for 48 dp minimum button bounds in the accessibility tree. TalkBack and larger font sizes need separate checks.

While request 1 was held, request 2 supplied the suggestion and the first success. Releasing 1 incremented only the held-call count. The offline request kept delivery 2 visible. Retry supplied delivery 4 and the second success. Import cleared the suggestion and delivery 4 opened from Projects as a task.

A downward swipe fetched delivery 1 on a fresh launch. Cancel stopped a held request and preserved the suggestion. Switching to Favorites during another held request stopped it and kept the inbox visit and its counters. Back during a held request ended the visit. Reopening showed delivery 1 with both counters at zero.

```text
5ceb432cac92f2289e8d7dccbb38b28e6af409e4160567121569ab698427cca1  AdamE.Oahu.0.0.0-local.nupkg
2ddf11723948877dc91ce4f715d7be575b66602f08594626ce124976ae26184e  AdamE.Oahu.Android.0.0.0-local.nupkg
2b9b225f04112f35dcf4ea326c0eed667ddde4c4c87aaa823dd8ddcff92d60de  AdamE.Oahu.Build.0.0.0-local.nupkg
```

## Workspace selection and drawer · December 16, 2026 · API 36 · arm64

On the Pixel emulator the compact Projects menu selected Home and opened Garden. Starring Choose seedlings updated Home Favorites. Returning to Studio cleared the open Favorites detail and showed an empty list. Choosing Home from the drawer restored the favorite. Choosing Home again retained the open Garden visit. In Explore a short drag kept the drawer open. Close, Android Back, the scrim and a longer drag each dismissed it.

With a held Studio inbox request, widening the display to 960 × 800 dp kept the request active and exposed the sidebar. Selecting Home returned Projects to Garden. Hiding and showing the sidebar preserved Home. Returning to Studio allowed a new held request. The wide drawer kept its Close control within 340 dp of the leading edge. Restoring the original phone size retained Home and its compact menu.

The initial run hit an Android launch timeout. The emulator was restarted before verification. Both Release builds used the same locally packed feed. The final build passed both workspace checks and the favorites and inbox checks, including opening the imported task through Field guide.

```text
a64d00bfc559439b79b2e3557ffb9d6acc2feef8f493a970d8c201d5b63b76f8  AdamE.Oahu.0.0.0-local.nupkg
0cb6d504674269cac5a157f67bcc3e0e763805c40f22cd02be6b8c21cdcc7155  AdamE.Oahu.Android.0.0.0-local.nupkg
c30dc3c4ec8728f9a32f1f6b9f621833919fdefdbb248e629d106badae0d8a6d  AdamE.Oahu.Build.0.0.0-local.nupkg
```

## Task creation and keyed collections · December 16, 2026 · API 36 · arm64

The Pixel emulator ran a signed Release APK from an isolated copy of the consumer. Online restore stalled, so the build used cached third-party dependencies and a fresh private NuGet cache. All three restored Oahu archives matched the newly packed feed byte for byte. The build completed with zero warnings and zero errors.

The creation check verified disabled Add for a blank title, swipe to keep a draft, Keep editing, Discard and Add. Cancelling the filter kept the list unchanged. Applying Favorites only showed the empty state. Searching for COPIES found Print copies and hid reorder handles. Swiping left deleted only that result. Clearing search showed all three original tasks. Undo restored a task that opened successfully.

With a Favorites detail open, dragging Check the proof to the end kept that visit on the same task. Deleting two nonadjacent starred rows left Update references and showed Task deleted in Favorites. One Undo restored the order and both stars. Removing a star in the restored detail updated Projects. Move up also worked without a drag.

Home opened with a blank draft. Studio retained its draft across the switch. Adding it produced two tasks named Check the proof. Deleting the starred duplicate through Favorites retired its Projects detail. Undo from Favorites reconnected that visit and only the restored duplicate had a star. The check waits for the sheet to close before navigating back. A separate tap on Share task link opened the Android Sharesheet, which was dismissed without sending anything.

```text
3141162933a59bd4427c5f4189cca0d23ae5f03b356cf8b1684afe66ec9f3d65  AdamE.Oahu.0.0.0-local.nupkg
cb13f009cc61f609f5c48379482535d63c02166ca2b11125e476fc44af3ed282  AdamE.Oahu.Android.0.0.0-local.nupkg
93627d42a7a5e3bf37347c1672ff684edcdcacb2334053f0b642c40dd874cea1  AdamE.Oahu.Build.0.0.0-local.nupkg
```

## Task editing and dismissal · December 16, 2026 · API 36 · arm64

The signed Release APK used an isolated consumer, a fresh NuGet cache, cached third-party dependencies and three freshly packed Oahu packages. The build passed with zero warnings and errors. All three restored archives matched the feed byte for byte.

On the Pixel emulator the sheet check ran in consecutive sections on the same visit. Expanding an unchanged sheet kept Save disabled. Swipe, Cancel and Back closed a clean draft. Changing 60 minutes to 75 made swipe, Back and an outside tap ask before dismissal. Keep editing preserved 75 minutes. Cancel and Discard restored 60 on reopen.

Fail next save kept Check the proof revised and 75 minutes in the editor alongside the saved Check the proof and 60 minutes. Retry updated the project row. Reopening the editor showed 75 minutes. An empty title disabled Save while Cancel still required confirmation. In a separate check Back immediately after Save left the failed draft available.

The inline rename check kept the draft on Back and Up. Discard completed a pending switch to Favorites without publishing the draft. Saving from Favorites updated the existing Projects visit and its starred list row.

```text
79cad6940c6de8eb217865f9bc33c068567db75088021a4a2963c7e9710c91d7  AdamE.Oahu.0.0.0-local.nupkg
ca89d2a070e68957c2e4449571a238d57235a0520d977b170dcb81268cf8f1dd  AdamE.Oahu.Android.0.0.0-local.nupkg
0dfd13d210cee036cae2310c4b4d9d9c8c75588ccf19cafc2a24c53f9c2d66c9  AdamE.Oahu.Build.0.0.0-local.nupkg
```

## Task scheduling and temporal controls · December 17, 2026 · API 36 · arm64

The Pixel emulator ran the signed Release APK from an isolated consumer with a fresh NuGet cache and cached third-party dependencies. The build completed with zero warnings and errors. Each restored Oahu archive matched the freshly packed feed byte for byte.

The scheduling check ran in consecutive sections on the same launch. The March 8 appointment displayed 01:30 → 03:30 in New York and 06:30 → 07:30 in London for the same 60 minutes. Increasing the duration moved the London end to 07:45. Setting End to Start settled at 15 minutes. Reopening reset the display to New York, retained the due day and allowed clearing it.

The calendar and clock pickers set March 9 and 09:15. Both survived a zone change. Choosing 03:45 for the New York end gave 75 minutes. Choosing the following day for End settled at 480 minutes. Moving Start to March 10 at 23:45 carried End to March 11 at 07:45. Reopening preserved those dates, the due day and the reminder. Switching from keyboard to dial preserved a proposed hour. Cancelling the time and date dialogs kept the saved values.

The task editor opened with 480 minutes. Saving a decrease to 465 minutes updated the same appointment in Favorites to end at 07:30.

```text
e45c2249f6712b651aa90658e57e632184f9a17910eb425355f26a1b30dc82e7  AdamE.Oahu.0.0.0-local.nupkg
b099db89f5bf2be38ef674775cf5fb96fee3ba5817255655c8d9ed2e11eefc22  AdamE.Oahu.Android.0.0.0-local.nupkg
b1fd87450733e2e9b5967cd3afababef39ca5946cfc6c28b27747acdc34c7d05  AdamE.Oahu.Build.0.0.0-local.nupkg
```

## Scoped gallery, calendar types and text settlement · December 17, 2026 · API 36 · arm64

An early launch failed because the gallery created its scope before the Android main loop existed. MainActivity now calls OahuScreens.Initialize before constructing the gallery. The rebuilt signed Release APK passed the editing, scheduling, task identity and task list checks on the Pixel emulator. The isolated build used cached third-party dependencies and a fresh NuGet cache. All three Oahu archives matched the freshly packed feed from the branch rebased onto 36b4e68a.

Letters rejected the digit in ab1c and kept the c. After an insertion in the middle and two refused backspaces, the next letter landed at the expected position. The calendar and reminder used LocalDate and LocalTime. Zone switches, the spring clock change, both duration bounds, midnight rollover, clearing a due day, cancelling a picker and saving from the editor all passed.

Deleting a starred duplicate retired its open visit and undo reconnected it. Deleting two tasks together left the survivor, and undo restored both positions, favorites and a working detail.

```text
585eb16a585a9d3a99ca5a7599935bae958d4b6a90c9f094fd846922f5f7feb5  AdamE.Oahu.0.0.0-local.nupkg
da676836c5153fa7b634e589b5fe3917b7c19a4163407aebbab693abe54b06d7  AdamE.Oahu.Build.0.0.0-local.nupkg
e839e33b6d65df8b067160d2906b71ce885459f714ec42f32a84e4e09601d923  AdamE.Oahu.Android.0.0.0-local.nupkg
```

After rebasing onto bf5dd634, a second isolated Release build passed a focused emulator check. Typing ab1c saved abc. The due day and 09:00 reminder appeared, London showed the same elapsed hour and increasing it gave 75 minutes. Deleting the task and undoing the deletion reopened it at 75 minutes. The restored package hashes for this run follow.

```text
edbc08b1cca02f3316f2c46e3fb1fce4f506b3081618b3a725775634fd816f92  AdamE.Oahu.0.0.0-local.nupkg
5060a217dd86631aa03f9469f54609f06b0a4b9ecf3b991754fca02177e25776  AdamE.Oahu.Build.0.0.0-local.nupkg
31cc2b31204c88d7238e8fec51880b332bb9d795cd66f7219da59037ea1706ce  AdamE.Oahu.Android.0.0.0-local.nupkg
```

## Incoming links and deferred navigation · December 17, 2026 · API 36 · arm64

A signed Release APK on the Pixel emulator used a fresh private NuGet cache, cached third-party dependencies and an isolated copy of the app. All three restored Oahu archives matched the freshly packed feed byte for byte. The build passed with zero warnings and zero errors.

The browsable VIEW intent launched Check the proof from a stopped app. Unknown workspaces and invalid paths left the starred task open. A repeated link preserved the star and one Back returned to Field guide. During inline rename, Keep editing retained the changed title. Discard opened Choose seedlings and Back reached Garden. Deleting the original task and creating one with the same title left the old link unavailable. The new task still opened from the list.

With a sheet draft open the newest link replaced the earlier destination. After a failed save, Keep editing cancelled the link and Retry saved the retained draft on the original screen. Successful sheet and inline saves continued to Home. Returning through the original link showed the saved 90 minutes and title. A clean sheet closed without prompting.

In a separate timed check, the Save tap and Android's report of delivery to the existing activity took about 70 ms together, within the simulated 500 ms write. The Home link opened and the original task retained the saved 90 minutes on return.

The first deferred run timed out while reading the accessibility tree. After extending the helper's wait, the complete deferred check passed. The links, inline rename and sheet editor regression scripts passed on the same APK.

```text
2f3c36b38713fd180e9120e61f807d476f3b7018de829ff50762768976e4cbd2  AdamE.Oahu.0.0.0-local.nupkg
fbb024610eafdca926d2817be28b1b14d93f7cbfe39ffe0353f61cb4272e4c3a  AdamE.Oahu.Android.0.0.0-local.nupkg
674ad5c4c48b7acdff464ea7c55ffc5e01ff155f2f23f886c24974c90f9dc287  AdamE.Oahu.Build.0.0.0-local.nupkg
```

## Complete planner journey and scoped host factory · December 17, 2026 · API 36 · arm64

The Pixel emulator ran the signed Release APK built from an isolated copy with a fresh NuGet cache and cached third-party packages. Each Oahu archive matched the new feed built on a915653b. The consumer build completed with zero warnings and errors.

The journey started once and finished in the same process. Night walk ran from 01:30 to 03:45 across the New York spring clock change. After the simulated failure, the saved task still held Night walk and 75 minutes while the sheet retained Night walk outside and 90 minutes. Retry committed both changes. Favorites showed one task and an end of 04:00. Renaming it to Night walk outside today updated the existing Projects visit and replaced the starred row. Swiping the filtered row left the Favorites visit showing Task deleted without an edit action. Back reached No favorites.

In a separate cold launch the scoped host opened the proof link. Starring it, opening Home and returning through the original link preserved the star. Back reached Field guide.

```text
08f0de8e1044fc551b8c3fbde534acb293bf7fa3f14d64ddaad809e5508d9699  AdamE.Oahu.0.0.0-local.nupkg
b79445da903b5a239ec6ed457be19754b45628f4fce9dc0c4a9e26f1e71996ce  AdamE.Oahu.Build.0.0.0-local.nupkg
7579d9f74514c01a8a6171cfb91cacdcd3f35530c8fc76b76d06afc72f66afd8  AdamE.Oahu.Android.0.0.0-local.nupkg
```

## Full regression

### December 17, 2026 · 31726e33 · API 36 · arm64

All 19 scripts passed on the first run. Four Pixel 8 emulator instances ran disjoint sets of checks against the same signed Release APK. Each started at 1080 × 2400. The resize check restored that size. The planner journey kept the same process through creation, a failed save, retry, rename and deletion. The deferred navigation check covered both successful saves and cancellation of a pending destination after a failed write.

The [iOS acceptance record](../../ios/ReferenceApp/acceptance.md) lists the SHA-256 hashes of the single four-package feed shared by both platforms. The Android consumer restored AdamE.Oahu, AdamE.Oahu.Build and AdamE.Oahu.Android byte for byte from that feed.

Run the [suite](check.sh) from the repository root with an unlocked portrait emulator. API 28 runs the minimum-version checks. API 36 runs every script, including process restoration added after this record.

```sh
bash tests/android/ReferenceApp/check.sh emulator-5554 /absolute/path/to/feed 0.1.0-preview.1
```

Set `REFERENCE_EVIDENCE` to a folder to keep what each failed check leaves, in a folder of the check's name: what it printed, the last accessibility tree it read, the device's log from the start of the check, and a screenshot once it ended. A passed check leaves nothing, and collecting never changes a result: a folder that cannot be made keeps nothing, and each device call made only for evidence stops after 30 seconds, or `REFERENCE_EVIDENCE_TIMEOUT`, so a device that stops answering still lets the result be recorded. The Android reference workflow sets it and uploads the folder with `results.txt`. The last tree is what the check saw when it gave up; the screenshot comes after the check restored any display setting it changed. Run the tests of this collection, and of the [delivery classifier](search_delivery.py), without an emulator using `python3 -B -m unittest discover -s tests/android/ReferenceApp -p 'test_*.py'`. CI's `Format and pack` job runs them.

The password check runs last so no later check can capture a revealed form. It reports its result and safe assertion messages in the job log and keeps no screen, accessibility tree or device log. On failure the runner also tries to close the app within the evidence timeout. The result stands even if the emulator does not respond.

The check waits for focus before typing and checks the length of each synthetic edit before sending the next key. A missing edit and a Submit button that stays disabled after both edits arrived have separate failures. Submit must stay disabled throughout the deliberate mismatch, including while deleting the wrong character. After tapping Submit, the last valid match may remain visible until the form clears.

The inbox pull and the filtered task swipe each use two consecutive observations of the same gesture coordinates. The pull starts at the hint in the inbox scroll area. The deletion waits for the normal task card to replace the edit row and starts inside the title, away from the trailing toggle. Each check sends a single gesture and still requires the expected change to the model. The Letters check waits for Title to have focus before sending `ab1c` in one burst.

## Adaptive layout and lifecycle · December 17, 2026 · API 36 · arm64

The [previous regression](#full-regression) signed APK ran unchanged on the Pixel 8 emulator. At 360 × 640 dp, editing the starred task and rotating to landscape retained the title draft and Save action across Home and resume. Back in portrait the duration was still 75 minutes. Resizing to 960 × 800 dp kept the sheet open. Cancel, Keep editing and Save worked with the sidebar visible. Narrowing with the Favorites detail open retained both visits. The same process handled the whole sequence.

A held request survived reverse landscape and Home. Its status was below the fold in the short window, so the check scrolls the inbox to see it. Releasing the reply in portrait produced one completion. Clearing the Android task and starting the launcher activity replaced the gallery in the same process. Favorites was empty again and the original 60-minute task was available. The separate live resize check also passed, including cancellation on workspace change. Both checks restored the original display settings.

Android reported a process initialization timeout on the first launch under load. The adaptive check passed on a clean emulator using the same APK.

## Accessibility and large text · December 17, 2026

The signed Release build used the same four-package feed as the previous regression. The installed APK matched the build by SHA-256. On the API 36 Pixel 8 emulator, run `python3 tests/android/ReferenceApp/check_accessibility.py emulator-5582` with your own serial. Start in portrait with the hardware keyboard enabled. The check restores the previous display size and font scale on exit.

At 360 × 640 dp and 200% text, the tab selection, Navigate up description, counter, edit policy, uppercase keyboard submission and password checks passed. The four policies previously broke mid-word. They now occupy two rows of whole words on this device. The check measures the counter buttons, policy chips and reveal action against a 48 dp minimum.

At standard size, counter, password, controls and editing passed. Earlier attempts under load included accessibility-tree timeouts and one search where entering `map` produced `MMAP` in both the field and the managed query. Two consecutive reruns of the unchanged editing script passed. Keep the rapid-input case under observation. The evidence does not isolate the input source, native editor or seam as the cause.

Use the [screen reader walkthrough](../../../samples/ReferenceApp/README.md#try-a-screen-reader) to assess TalkBack announcements and focus order separately.

The review run also passed the filtered-deletion case and the schedule journey. The date and time buttons expose a description for the field and a state description for the displayed value. The emulator journey verifies the displayed dates and times. Listen for both the field and its value with TalkBack.

## Search input delivery · December 17, 2026

Run `python3 tests/android/ReferenceApp/check_editing.py emulator-5554` with the serial of the emulator running the current sample. The first launch opts into [SearchDelivery](../../../samples/ReferenceApp/Android/Screens/src/main/kotlin/SearchDelivery.kt) for the synthetic Search and Notes checks. The observer records only the test alphabet, with a vertical bar representing a newline in Notes. For each edit it checks both the transformed buffer and the value read back from the model. Normal launches use the original transformation directly.

[The check](search_delivery.py) sends one `adb shell input text map` and reads the field and Query. It uses unique log markers around the command and snapshot, and limits edit and keyboard evidence to the sample PID. It never clears logcat or repeats input.

- **Settlement mismatch** means an edit produced the wrong transformation, or the final field and query do not agree with the delivered edits. A keyboard timeout cannot excuse that failure.
- **Input delivery failure** requires an extra `m` before settlement, a matching input-method timeout during this burst and correct settlement of the actual edits.
- **Inconclusive delivery** covers other unexpected sequences or incomplete evidence.

All three fail the check. The original assertions still check results, retention and Back. Run the classifier tests without an emulator using `python3 -B -m unittest discover -s tests/android/ReferenceApp -p test_search_delivery.py`.

The signed API 36 Release APK passed the editing script using the original feed. In a disposable emulator an immediate keyboard response passed. A test keyboard that committed one `m` after 2,900 ms triggered the 2,500 ms timeout and a delivery failure with `mmap` arriving and `MMAP` displayed. A reordered `apm` without a timeout failed as inconclusive. With Gboard and a deliberately faulty model, correctly delivered `map` settling as `MA` failed as a settlement mismatch. The test keyboard and faulty model were temporary controls.

## Multiline input delivery · December 18, 2026

The first run on the API 36 Pixel showed `NE` and `TWO` after sending `one`, Enter and `two`. The original test had no trace for Notes. A nearby keyboard timeout alone cannot establish the cause.

[The editing check](check_editing.py) now opens a separate Notes trace before tapping the field. Once Notes has focus it sends the same events without a pause, and checks the focused field before testing a refused deletion. Only edits from that process and field between this run’s markers count. Missing evidence fails the check. An incorrect intermediate result or a field that disagrees with the delivered edits fails as a settlement mismatch. A correctly settled sequence that differs from the requested input fails as a delivery error. Neither result triggers retyping.

Two temporary controls exercised the installed Release app. Sending `ne` on the first line reproduced the short field and reported delivery loss. Sending both full lines under Accept instead of Uppercase reported incorrect settlement. These controls demonstrate that the harness distinguishes the outcomes. They cannot retrospectively classify the original failure.

The consolidated API 36 run passed all 22 scripts across four read-only Pixel instances. Each installed APK matched the signed Release build by SHA-256. Three more runs through the Notes burst passed without a retry. All ten classifier tests passed. The short first line did not recur spontaneously with the trace enabled.

## Planner recovery · December 18, 2026

The same signed arm64 Release APK passed recovery and Agenda across launches on API 28 and 36 using the [shared candidate feed](../../ios/ReferenceApp/acceptance.md). Both emulators reported a hardware keyboard. API 28 used the separate test reader. The installed APK on each emulator matched SHA-256 `ce4b8f0ec726f12d5ceae9be018727bd3e6cfb9a1306706bacddaed2391e0f86`.

Cancel and Try again left the isolated planner in the error state after relaunch. Start over restored 180 minutes. Completing a task, waiting for Changes saved and relaunching showed 120 minutes and Reopen task. API 36 also passed task links and the complete planner journey.

## Taps after a resize or below the fold · December 18, 2026

Two intermittent API 36 failures on main were read from the evidence kept by [run 50427957213](https://github.com/AdamEssenmacher/oahu/actions/runs/50427957213). In [the adaptive check](check_adaptive.py), Cancel was tapped after the window widened to 960 × 800 dp, but no dialog opened. The tree that gave the tap's position came from a read that started during the resize. That read took over a second while the keyboard returned, so the sheet was probably still moving. Later in the same run, [the scheduling check](check_task_schedule.py) never found Set end to start. The label was 5 px below the bottom of the visible column, and the reader skipped it as not visible. The app's bottom inset was 84 px. Before the adaptive check widened the display, the keyboard reported a 63 px inset on the same 1080 × 2400 display. The adaptive check failed and restored that size straight from the wide one. The launcher then recreated its taskbar as if the display were still large.

The adaptive check now waits for the wide window. It then waits until two reads in a row place Cancel at the same bounds, and taps once using the second read. The scheduling check swipes the column once when the label is missing, as the iOS test does. It then taps the button the same way. Neither check repeats an input. Run the offline tests with `python3 -B -m unittest discover -s tests/android/ReferenceApp -p test_settled_taps.py`.

## Typing through the keyboard · December 19, 2026

Two API 36 checks failed in [run 50538373193](https://github.com/AdamEssenmacher/oahu/actions/runs/50538373193) because text sent with `adb shell input text` did not reach the field as typed. The soft keyboard sits between the command and the field. In [the adaptive check](check_adaptive.py) the title held "Check the proof draft" before Enter and "Check the proof on it" after the rotation that followed it. In [the identity check](check_task_identity.py) the first key was lost while the keyboard's connection to the newly focused title timed out, and the field held "heck the proof". The app caused neither failure.

Each check that types into a field, other than the editing check, the accessibility check's title and the schedule check's hour, now uses [text_entry.py](text_entry.py). Before the first key it waits for the tapped field to have focus and to hold the text it keeps. After typing it waits until the field holds exactly the expected text. After Enter it checks the field again, in two reads in a row, before the check goes on, so the adaptive check rotates only after that. Reads that still show the field as it was before the keys were sent do not settle it, since keys can arrive late, and a match seen only at an attempt's deadline does not count. Each attempt's time starts once the field has focus, including after a retry's tap brings focus back. When a key was lost or a word replaced, it moves to the end of the field, deletes what follows the kept text with one Delete per character, and types the text again. Typing gets at most three attempts, each as long as `wait_for` waits, and each retry is printed in the check's output. A field that no longer starts with the kept text fails without deleting anything. The keyboard's readiness is not read: the tree shows only focus, and in the failed run the keyboard had already started on the field when its connection timed out. The editing check, with its search and notes bursts, still sends its keys once and never types again, because their timing and the edits delivered are what it tests. [The accessibility check](check_accessibility.py) types "abc" into the title under Uppercase and sends Enter straight after it, as the iOS check types "abc\n": Save has to see "ABC" while the field may still be settling the keys. Waiting for "ABC" before Enter would take that race away, and typing again would hide a title that settled wrong, so it only waits for the title to have focus, as the editing check does before its Letters keys, and sends the keys once. [The task editor check](check_task_editor.py) also waits for focus before the keys that empty its title, and sends them once. [The schedule check](check_task_schedule.py) types its hour with `type_over_hour` instead, after the hour field has focus. Two digits move focus to the minutes, and on API 36 `type_text` then read the minutes after typing "11" over "09", so each retry deleted from the minutes and the check failed. `type_over_hour` waits for the screen to show "11" and types again only when two reads in a row show the hour still focused with one digit, as a lost first key would leave it, or when the focused hour still shows "09" at the end of an attempt, as it would if every key were lost, at most three times. Once focus has left the hour it sends nothing more. The dial then shows the hour that was kept.

Run the offline tests with `python3 -B -m unittest discover -s tests/android/ReferenceApp -p test_text_entry.py`.

## A System UI dialog over the app · December 20, 2026

In [run 50526088909](https://github.com/AdamEssenmacher/oahu/actions/runs/50526088909) and [run 50532272542](https://github.com/AdamEssenmacher/oahu/actions/runs/50532272542) every API 36 check failed at launch because Android's "System UI isn't responding" dialog covered the app from before the first check (#1004). Every kept tree was that dialog, and the app had started behind it. Why System UI stopped answering is not known: the device logs begin with the first check, after the build that runs while the emulator waits.

On API 36, where checks read the screen with `uiautomator dump`, every read in [emulator.py](emulator.py) now gets past that dialog, so each check's first read does, and so does one that finds it later. It matches only Android's own dialog: the title "System UI isn't responding" with Close app and Wait by resource id, all of package `android`. Any other dialog, the app's own included, reads as before. It presses Wait, which only dismisses the dialog; Close app would kill System UI and restart it on a runner that is already slow. Each press prints a line in the check's output and the job log. After a press, Wait is not pressed again until 5 seconds after the tap command returned or failed, so a second tap cannot land on the app as the dialog leaves. Each read is one of three things. It is the app when it has nodes of the app's package and no node of package `android` with the dialog's title or either button's id; only that clears the time of the last press. It is the dialog when it fully matches; only that is pressed. Anything else is unknown: no tree, an empty tree, part of the dialog or a Wait not yet pressable, another window, or a failed read. An unknown read keeps the time, presses nothing and gives the check no nodes. When the dialog would need a fourth press in one check, the check fails with its own message naming the dialog instead of pressing again.

Run the offline tests with `python3 -B -m unittest discover -s tests/android/ReferenceApp -p test_system_dialog.py`. Only the emulator run shows whether pressing Wait clears the dialog on the hosted runner.

API 28 is not covered. There [check.sh](check.sh) reads the screen with the [instrumentation reader](reader/Snapshot.java), which keeps only the app's nodes. A window of package `android` on top comes back as an empty hierarchy, so the dialog is never seen or pressed there, and a check still waits for its screen and fails with the usual message.

## A key lost between fields, and a dialog that moves · December 24, 2026

Two API 36 checks failed once each on the hosted runner (#1072), in different ways. Both causes are in how the checks drive the emulator.

In [run 51653157805](https://github.com/AdamEssenmacher/oahu/actions/runs/51653157805) [the editing check](check_editing.py) sent `one` right after tapping Notes, and Notes received `ne`. On an arm64 API 36 emulator, sending the text in the same shell command as the tap lost the first key in 8 of 28 bursts. In each, Gboard took the key before it had started on Notes and committed it to Title's connection, which Android had closed (`commitText on inactive InputConnection`). A pause of 0.1, 0.25 or 1 second after the tap lost none in 27 bursts each. The check now waits for Notes to have focus, then sends its keys as before: once, without a pause between them.

In [run 51442969945](https://github.com/AdamEssenmacher/oahu/actions/runs/51442969945/attempts/1) [the task editor check](check_task_editor.py) never found the title again after its last Discard. That dialog opens while the keyboard is up. The keyboard then leaves and the dialog moves down, by 410 px on the emulator, so a tap at the place an earlier read gave lands above the dialog and closes it, which keeps the draft open. The check now waits until two reads in a row place Discard at the same bounds. The timing of the job's log fits this, but the screen it kept was not read, so it is the likely cause rather than a proven one.

## Waiting for Home before resuming · December 27, 2026

In [an API 36 run](https://github.com/AdamEssenmacher/oahu/actions/runs/52147019254/job/161248937829), Android received the request to resume the app 41 ms before it started Home. The last accessibility tree showed the launcher. The adaptive check now presses Home once, waits for the default launcher’s window, then brings the existing task forward once. It still checks the process ID, the draft and the held request. Run the offline tests with `python3 -B -m unittest discover -s tests/android/ReferenceApp -p test_settled_taps.py`.

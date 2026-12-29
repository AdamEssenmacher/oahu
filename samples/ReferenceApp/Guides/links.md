# How do I open a task from a link?

[Run on Android](../README.md#run-on-android) or [run on iOS](../README.md#run-the-example). Open **Projects → Field guide → Check the proof** and choose **Share task link** or the share icon. You can also long-press a task in Projects or Favorites. The URL carries a workspace and task key. It contains no title or draft.

On Android, substitute your emulator serial from `adb devices`. These commands use the same browsable intent filter as a link from another app. The package argument directs the example to the installed sample.

```sh
adb -s emulator-5554 shell am start -W -a android.intent.action.VIEW -c android.intent.category.BROWSABLE -d oahu-reference://task/studio-proof -p com.adamessenmacher.referenceapp
```

On iOS, with one simulator booted, use the following command.

```sh
xcrun simctl openurl booted oahu-reference://task/studio-proof
```

Try it with the app closed, then again from Explore. You should land on **Projects → Field guide → Check the proof**. Opening the same link twice should still take just one Back tap to reach Field guide.

## Write a note in the iOS share sheet

On iOS, choose **Share task link** and pick **ReferenceApp** in the row of apps. The sheet names an extension after its app. A sheet titled **Oahu note** opens over the task, in a process of its own. It shows the task’s link.

> **Hosted simulator limitation.** On iOS 27.2, a [test could not find the note form’s link label](https://github.com/AdamEssenmacher/oahu/issues/1159) within 90 seconds of tapping **ReferenceApp** once. The label normally shows **Reading the link** while the URL loads.

1. Enter `ab1c` in **Label**. The field and **Managed** should both read `ABC`. C# makes letters capitals and refuses the digit.
2. Move the caret to the start and enter `xy`. The field should read `XYABC`, with the caret still after the Y.
3. Tap **Done**. The task is still open. Nothing was saved, and the next note starts empty.

[ShareViewController](../ShareExtension/ShareViewController.cs) creates the screen and reads the link. [ShareNote](../ShareExtension/ShareNote.cs) implements the [contract](../ShareContracts/ShareNote.cs), and [ShareNoteViewModelScreen.swift](../ShareExtension/ShareScreens/Sources/ShareScreens/ShareNoteViewModelScreen.swift) draws it. If the shared item has no link, the screen says so. [Show an Oahu screen in an iOS app extension](../../../docs/app-extensions.md) covers the projects and the limits.

## Guard an edit

1. Tap **Rename in place**, change the title and tap Back. Choose **Keep editing**. Your draft should still be there.
2. With the draft open, send a link to another workspace.

   ```sh
   # Android
   adb -s emulator-5554 shell am start -W -a android.intent.action.VIEW -c android.intent.category.BROWSABLE -d oahu-reference://task/home-seedlings -p com.adamessenmacher.referenceapp

   # iOS
   xcrun simctl openurl booted oahu-reference://task/home-seedlings
   ```

3. Keep editing, send the same link again, then choose **Discard**. Check that **Choose seedlings** opens and Back takes you to **Garden**.
4. Try the same thing with the **Edit task** sheet. On a wide Android display or iPad, try choosing Home in the sidebar while renaming a Studio task.

[The managed edit session](../Shared/Planner/TaskEditor.cs) decides whether the draft differs from saved values. [The inline editor](../iOS/Screens/Sources/Screens/TaskDetailViewModelScreen.swift) keeps the native Back button for an unchanged title. While the title is dirty or saving, a guarded Back button routes the request through the edit session. During that guard, use the button instead of the system edge swipe. [The sheet coordinator](../iOS/Screens/Sources/Screens/TaskEditorButton.swift) waits for dismissal to finish before applying an accepted route. A newer request during the animation supersedes that route, so the old completion cannot undo the new selection. Keep editing drops the proposed navigation. It never saves or discards the draft.

## Defer a link during a save

Open **Edit task**, increase the duration and turn on **Fail next save**. Send the Home link immediately after tapping Save. When the write fails, choose **Keep editing**. The saved summary and draft still differ. Retry should save the draft and stay on the original task. Repeat with failure turned off. A successful save continues to Home. The [Android check](../../../tests/android/ReferenceApp/check_task_deferred.py) sends the tap and intent in a single shell command to exercise the short save window.

[TaskDetailViewModelScreen.kt](../Android/Screens/src/main/kotlin/TaskDetailViewModelScreen.kt) shares one navigation decision between the sheet and inline rename. When an edit is clean the editor can close immediately. A changed draft waits for confirmation. During `Saving`, the editor retains only the most recent proposed action. `Saved` runs it. `Failed` leaves the draft and asks before proceeding. Keep editing clears the action, so a later Retry cannot follow a cancelled link.

## Route the key, then resolve the mount

[Info.plist](../iOS/Info.plist) registers the sample URL scheme. [The scene delegate](../iOS/Main.cs) reads the launch options for a new scene and handles incoming URLs for a running one. A normal launch can have no URL contexts.

[Gallery.Links.cs](../Shared/Gallery.Links.cs) accepts a workspace and task key in the form `oahu-reference://task/studio-proof`. It ignores malformed links and unknown workspaces. The [gallery contract](../Contracts/Gallery.cs) holds a pending request until the native UI takes it. A request number distinguishes two visits to the same key. The newest request replaces any earlier pending one.

[ProjectNavigation.swift](../iOS/Screens/Sources/Screens/ProjectNavigation.swift) selects Projects and replaces the path with the list and detail. [The gallery](../iOS/Screens/Sources/Screens/GalleryViewModelScreen.swift) uses that same path in compact and split layouts. [TaskDestination](../iOS/Screens/Sources/Screens/TaskList.swift) resolves the key in the current board and embeds the registered child with `OahuMountView`. A mount ID is only valid in the current process.

[MainActivity.cs](../Android/MainActivity.cs) registers a browsable `VIEW` intent filter for `oahu-reference://task/`. On a fresh launch the scoped container factory creates the gallery. The activity passes the launch URL to that gallery before installing the container view. When the activity is already on top, `SingleTop` delivers the next URL through `OnNewIntent`, preserving the live gallery. Recreating the activity or returning from history should not replay an old launch URL.

[GalleryViewModelScreen.kt](../Android/Screens/src/main/kotlin/GalleryViewModelScreen.kt) observes `pendingLink` in a `LaunchedEffect` keyed by request number. It passes the action to the editor guard, then acknowledges that number with `consumeLink`. The guard can keep the action after the managed request is cleared. The workspace changes only when the action runs. Projects then contains the list and one detail. [TaskActions.kt](../Android/Screens/src/main/kotlin/TaskActions.kt) finds the current mount by key, even when the list is filtered.

## Return after Android reclaims memory

Open **Home → Garden → Choose seedlings**, star it, then put the app in the background. When Android recreates the process from the saved task, Compose restores the workspace, selected tab and open task in each of Projects and Favorites, including a Schedule page. Back from Schedule returns to the detail. Back from the detail returns to Garden in Projects or the grid in Favorites. Switch to Explore before backgrounding to try returning to a hidden task. The star survives because the shared planner reloads saved tasks before Compose restores its routes. The [recreation check](../../../tests/android/ReferenceApp/check_restore.py) exercises this on an emulator. Editor drafts and navigation history are local to the old visit.

## Try a missing task

Delete Check the proof and create another task with that title. Open the old link again. You should see **Task unavailable**. Back returns to the list, where the new task still opens. [TaskBoard.cs](../Shared/Planner/TaskBoard.cs) retires the deleted task’s mount and gives new tasks distinct keys.

The [shared planner](architecture.md) saves task keys with the task data. A link to a newly created task works across launches on this installation. Another installation needs the same key in its own data.

An applied link closes New task or Filters. The project list has a separate identity per workspace, so a search in Field guide cannot hide tasks when a link takes you to Garden. The two tabs can each show a detail for the same model. SwiftUI identifies the inline editor by its tab and model so only the tab that started the edit shows the draft.

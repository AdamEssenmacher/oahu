# How do I open a task from a link?

[Run and install the app](../README.md#run-the-example). Open **Projects → Field guide → Check the proof** and tap the share icon to copy its local URL. The same action is available by long-pressing a task in Projects or Favorites. The URL identifies a task in the local sample and carries no task data. With a single simulator booted, you can also open a seeded task directly from Terminal.

```sh
xcrun simctl openurl booted oahu-reference://task/studio-proof
```

Try it with the app closed, then again from Explore. You should land on **Projects → Field guide → Check the proof**. Opening the same link twice should still take just one Back tap to reach Field guide.

## Guard an edit

1. Tap **Rename in place**, change the title and tap Back. Choose **Keep editing**. Your draft should still be there.
2. With the draft open, send a link to another workspace.

   ```sh
   xcrun simctl openurl booted oahu-reference://task/home-seedlings
   ```

3. Keep editing, send the same link again, then choose **Discard**. Check that **Choose seedlings** opens and Back takes you to **Garden**.
4. Try the same thing with the **Edit task** sheet. On iPad, try choosing Home in the sidebar while renaming a Studio task.

[The managed edit session](../Contracts/TaskEditor.cs) decides whether the draft differs from saved values. [The inline editor](../iOS/Screens/Sources/Screens/TaskDetailViewModelScreen.swift) keeps the native Back button for an unchanged title. While the title is dirty or saving, a guarded Back button routes the request through the edit session. During that guard, use the button instead of the system edge swipe. [The sheet coordinator](../iOS/Screens/Sources/Screens/TaskEditorButton.swift) waits for dismissal to finish before applying an accepted route. Keep editing drops the proposed navigation. It never saves or discards the draft.

## Route the key, then resolve the mount

[Info.plist](../iOS/Info.plist) registers the sample URL scheme. [The scene delegate](../iOS/Main.cs) reads the launch options for a new scene and handles incoming URLs for a running one. A normal launch can have no URL contexts.

[Gallery.Links.cs](../Shared/Gallery.Links.cs) accepts a workspace and task key in the form `oahu-reference://task/studio-proof`. It ignores malformed links and unknown workspaces. The [gallery contract](../Contracts/Gallery.cs) holds a pending request until SwiftUI takes it. A request number distinguishes two visits to the same key. The newest request replaces any earlier pending one.

[ProjectNavigation.swift](../iOS/Screens/Sources/Screens/ProjectNavigation.swift) selects Projects and replaces the path with the list and detail. [The gallery](../iOS/Screens/Sources/Screens/GalleryViewModelScreen.swift) uses that same path in compact and split layouts. [TaskDestination](../iOS/Screens/Sources/Screens/TaskList.swift) resolves the key in the current board and embeds the registered child with `OahuMountView`. A mount ID is only valid in the current process.

## Try a missing task

Delete Check the proof and create another task with that title. Open the old link again. You should see **Task unavailable**. Back returns to the list, where the new task still opens. [TaskBoard.cs](../Contracts/TaskBoard.cs) retires the deleted task’s mount and gives new tasks distinct keys.

The sample stores changes in memory. [Seeded tasks](../Shared/Gallery.cs) have fixed keys and are recreated on launch. A newly created task’s link works for the lifetime of that data. For links across devices or launches, load the task from persistent storage by its domain key before resolving a mount.

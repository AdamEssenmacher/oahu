# How do I add a flyout or sidebar?

[Run on Android](../README.md#run-on-android) or [run on iOS](../README.md#run-the-example) and open **Projects**. On a phone, tap **Studio** in the toolbar to open the workspace menu.

Choose **Home**. Open **Garden → Choose seedlings** and add the task to Favorites. Return to Projects and back out to the root. Switch to Studio and check that Favorites shows only Studio tasks. Switch back to Home to find your seedling favorite again.

On a wide Android window or iPad the same choices live in a sidebar. Hide and show it, rotate the device or narrow the window. Check that Home still shows Garden. Only choosing a different workspace should change the active project.

With the sidebar visible, open [Task inbox](refresh.md) and hold a reply. Select a different workspace. The stack should return to Projects in that workspace. Switch back and reopen the inbox. You should be able to hold a new reply.

## Try the drawer

In **Explore → Workspace drawer**, tap **Show workspaces**. Drag the panel slowly a short distance toward its starting edge and release. The panel stays open. Close it using the X, the background, a longer drag or the accessibility escape action on iOS. Android Back also dismisses the open drawer. Reopen and select Home. Projects should show Garden. SwiftUI checks Reduce Motion. Compose uses Material’s drawer motion and gesture thresholds.

## Decide what crosses the seam

[The gallery contract](../Contracts/Gallery.cs) exposes a workspace enum as an editable. [Gallery.cs](../Shared/Gallery.cs) derives the active project and routes commands to the chosen board. [TaskList.swift](../iOS/Screens/Sources/Screens/TaskList.swift) reads that workspace’s keyed list. Both boards retain their rows and mounts across switches.

[WorkspaceBrowser.swift](../iOS/Screens/Sources/Screens/WorkspaceBrowser.swift) uses a single binding in both layouts. SwiftUI owns the size class, panel position and gesture progress. Choosing a row requests a workspace change. A regular layout uses a navigation split view. A compact layout presents a menu. The separate drawer example reuses the same workspace binding and sidebar list while keeping the system Back gesture free.

[The gallery](../iOS/Screens/Sources/Screens/GalleryViewModelScreen.swift) scopes project and favorite histories to the selected workspace. Selecting a workspace clears the Projects path after any edit guard accepts the change. A [task link](links.md) supplies a new path instead. Favorites starts at its root when the workspace changes. The Explore stack is independent.

## Choose a layout in Compose

[WorkspaceBrowser.kt](../Android/Screens/src/main/kotlin/WorkspaceBrowser.kt) uses a Material menu on the compact Projects root. At 840 dp of available width, the [gallery](../Android/Screens/src/main/kotlin/GalleryViewModelScreen.kt) puts the same choices beside the current page in a collapsible sidebar. The bottom navigation bar becomes a rail. The sidebar stays available while a task or inbox is open.

The drawer example uses `ModalNavigationDrawer` and shares its list of `NavigationDrawerItem` choices with the sidebar. The button opens it. Drag gestures are enabled while it is open, leaving the system edge free when it is closed.

All three controls read `model.selection`. A different choice updates the generated editable and clears the Projects and Favorites histories, including their saved visits. Choosing the current workspace closes the picker without popping a page. Explore keeps its own history. The [managed gallery](../Shared/Gallery.cs) retains each workspace’s tasks, stars and inbox. Removing the inbox from composition cancels its pending request.

[MainActivity.cs](../Android/MainActivity.cs) handles size and orientation changes in place. Compose measures the new window without rebuilding the gallery. The sample keeps this state in memory for the activity lifetime. Process death starts a fresh gallery.

## Rotate and resume a live workspace

Open **Projects**, select **Home** and open **Garden → Choose seedlings**. Star the task. In **Edit task**, add 15 minutes and append ` draft` to the title. Rotate to landscape, send the app to the background and return. Rotate back to portrait. Choose **Cancel → Keep editing** and save. The title and 75-minute duration should survive. Open the same task from Favorites, rotate the other way and return to Projects. Back should lead to Garden.

In **Task inbox**, choose **Hold next reply** and rotate. On a short screen, scroll to see the refresh status. Go Home, return to the app and release the reply. The completion count should increase once. Leaving the inbox for another tab or workspace ends that placement and cancels its in-flight request.

On iOS, [the scene delegate](../iOS/Main.cs) creates a gallery per scene connection. iPhone supports portrait and both landscape orientations. iPad also supports upside-down portrait. The sidebar and compact menu share the same workspace selection. On Android, the activity keeps the same gallery as the window changes size. A backgrounded app can resume the same session. A new scene connection, a replacement activity or a fresh launch starts again with Studio and the seed tasks. The sample has no persistent store.

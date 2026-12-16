# How do I add a flyout or sidebar?

[Run the app](../README.md#run-the-example) and open **Projects**. On iPhone, tap **Studio** in the toolbar to open the workspace menu.

Choose **Home**. Open **Garden → Choose seedlings** and add the task to Favorites. Return to Projects and back out to the root. Switch to Studio and check that Favorites shows only Studio tasks. Switch back to Home to find your seedling favorite again.

On a wide iPad the same choices live in a sidebar. Hide and show it, rotate the iPad or narrow the window. Check that Home still shows Garden. Only choosing a different workspace should change the active project.

With the sidebar visible, open [Task inbox](refresh.md) and hold a reply. Select a different workspace. The stack should return to Projects in that workspace. Switch back and reopen the inbox. You should be able to hold a new reply.

## Try a custom drawer

In **Explore → Workspace drawer**, tap **Show workspaces**. Drag the panel toward its starting edge and release before a third of its width. The panel stays open. Close it using the X, the background, a longer drag or the accessibility escape action. Reopen and select Home. Projects should show Garden. With Reduce Motion enabled, opening and closing the drawer skips the slide.

## Decide what crosses the seam

[The gallery contract](../Contracts/Gallery.cs) exposes a workspace enum as an editable. [Gallery.cs](../Shared/Gallery.cs) derives the active project and routes commands to the chosen board. [TaskList.swift](../iOS/Screens/Sources/Screens/TaskList.swift) reads that workspace’s keyed list. Both boards retain their rows and mounts across switches.

[WorkspaceBrowser.swift](../iOS/Screens/Sources/Screens/WorkspaceBrowser.swift) uses a single binding in both layouts. SwiftUI owns the size class, panel position and gesture progress. Choosing a row requests a workspace change. A regular layout uses a navigation split view. A compact layout presents a menu. The separate drawer example reuses the same workspace binding and sidebar list while keeping the system Back gesture free.

[The gallery](../iOS/Screens/Sources/Screens/GalleryViewModelScreen.swift) scopes project and favorite histories to the selected workspace. Selecting a workspace clears the Projects path after any edit guard accepts the change. A [task link](links.md) supplies a new path instead. Favorites starts at its root when the workspace changes. The Explore stack is independent.

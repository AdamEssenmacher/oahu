# How do I add a flyout or sidebar?

[Run the app](../README.md#run-the-example) and open **Projects**. On iPhone, tap Workspaces or drag in from the leading edge of the project list. Start dragging the panel back and release before a third of its width. The panel stays open. Dismiss it by tapping outside, and check that Studio still shows Field guide.

Choose **Home**. Open **Garden → Choose seedlings** and add the task to Favorites. Return to Projects and back out to the root. Switch to Studio and check that the badge reflects Studio's own favorite. Switch back to Home to find your seedling favorite again.

On a wide iPad the same choices live in a sidebar. Hide and show it, rotate the iPad or narrow the window. Check that Home still shows Garden. Only choosing a different workspace should change the active project.

With the sidebar visible, open [Task inbox](refresh.md) and hold a reply. Select a different workspace. The stack should return to Projects in that workspace. Switch back and reopen the inbox. You should be able to hold a new reply.

## Decide what crosses the seam

[The gallery contract](../Contracts/Gallery.cs) exposes a workspace enum as an editable. [Gallery.cs](../iOS/Gallery.cs) derives the active project and routes commands to the chosen board. [TaskList.swift](../iOS/Screens/Sources/Screens/TaskList.swift) reads that workspace’s keyed list. Both boards retain their rows and mounts across switches.

[WorkspaceBrowser.swift](../iOS/Screens/Sources/Screens/WorkspaceBrowser.swift) uses a single binding in both layouts. SwiftUI owns the size class, panel position and gesture progress. Only choosing a row writes to the binding. A regular layout uses a navigation split view. A compact layout overlays the list, keeping a toolbar button and an accessibility escape action available alongside the gesture.

[The gallery](../iOS/Screens/Sources/Screens/GalleryViewModelScreen.swift) scopes project and favorite histories to the selected workspace. The browser clears its SwiftUI navigation path when the selection changes. Switching workspaces starts both stacks at their roots so a destination from one workspace cannot accidentally show another workspace's task. The Explore stack is independent.

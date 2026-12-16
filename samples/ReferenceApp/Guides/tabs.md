# How do I put Oahu screens in tabs?

[Run the app](../README.md#run-the-example). In **Projects → Field guide → Check the proof**, tap **Add to Favorites**. Switch to Favorites, check the count above the grid and open the same task. Go back, reopen it and remove the favorite. Switch to Projects. You should still be two levels deep, looking at a task you can add again. Back takes you to Field guide.

## Give each tab its own history

[GalleryViewModelScreen.swift](../iOS/Screens/Sources/Screens/GalleryViewModelScreen.swift) puts a separate SwiftUI `NavigationStack` inside each tab. The links present `OahuMountView` just like other destinations. SwiftUI owns which tab is selected, each visit and the Back gesture. Keep the tab roots stable when the count changes. The detail view needs no knowledge of which tab presented it.

## Share the task

[ProjectTask](../Contracts/Gallery.cs) owns a single favorite flag. [TaskDetailViewModelScreen.swift](../iOS/Screens/Sources/Screens/TaskDetailViewModelScreen.swift) calls the generated `toggleFavorite()` method. [TaskBoard](../Contracts/TaskBoard.cs) replaces the changed row. [TaskList.swift](../iOS/Screens/Sources/Screens/TaskList.swift) filters the active board to starred rows. The grid and its count read the same projection, so both follow changes made in either tab.

## Keep the registration as long as its owner

[Gallery.cs](../Shared/Gallery.cs) mounts each child once and exposes its ID through the gallery contract. The generated Swift model receives the IDs as 64-bit integers. Each placement resolves its own view of the registered screen. Popping a visit removes a placement. Disposing the registration there would also affect future visits from the other tab.

[Main.cs](../iOS/Main.cs) passes the gallery as both the root model and the resource owned by its container. Disconnecting the scene disposes the container and then releases the child registrations. Never persist these process-local IDs. Save a domain key if you need to find a task after relaunch.

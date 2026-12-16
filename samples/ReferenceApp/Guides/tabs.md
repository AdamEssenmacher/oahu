# How do I put Oahu screens in tabs?

[Run on iOS](../README.md#run-the-example). In **Projects → Field guide → Check the proof**, tap **Add to Favorites**. Switch to Favorites, check the count above the grid and open the same task. Go back, reopen it and remove the favorite. Switch to Projects. You should still be two levels deep, looking at a task you can add again. Back takes you to Field guide.

## Give each tab its own history

[GalleryViewModelScreen.swift](../iOS/Screens/Sources/Screens/GalleryViewModelScreen.swift) puts a separate SwiftUI `NavigationStack` inside each tab. The links present `OahuMountView` just like other destinations. SwiftUI owns which tab is selected, each visit and the Back gesture. Keep the tab roots stable when the count changes. The detail view needs no knowledge of which tab presented it.

## Switch destinations in Compose

[Run on Android](../README.md#run-on-android) and open **Projects → Task inbox**. Refresh, then tap **Hold next reply**. Switch to **Favorites** and back to **Projects**. The inbox is still open, the pending request has stopped and the success count survives. Press Back and reopen the inbox to start a new count.

[GalleryViewModelScreen.kt](../Android/Screens/src/main/kotlin/GalleryViewModelScreen.kt) uses a Material navigation bar. It remembers a destination and scroll position per tab. A `SaveableStateHolder` keeps the visit’s `rememberSaveable` values across switches. Back and Up remove the saved visit. The mount stays registered in C#.

The navigation icons come from Material Icons Core. When you add a Compose dependency, check that the .NET host packages its Android classes too. Here the [Gradle catalog](../Android/gradle/libs.versions.toml) selects `material-icons-core` for Kotlin and the [host project](../Android/ReferenceApp.csproj) references the matching `Xamarin.AndroidX.Compose.Material.Icons.Core` package.

To try two open visits on Android, open **Projects → Field guide → Check the proof** and star it. Open it from Favorites and remove the star. Return to Projects. The original visit is still open and shows **Add to Favorites**.

## Share the task

[ProjectTask](../Contracts/Gallery.cs) owns a single favorite flag. [TaskDetailViewModelScreen.swift](../iOS/Screens/Sources/Screens/TaskDetailViewModelScreen.swift) calls the generated `toggleFavorite()` method. [TaskBoard](../Contracts/TaskBoard.cs) replaces the changed row. [TaskList.swift](../iOS/Screens/Sources/Screens/TaskList.swift) filters the active board to starred rows. The grid and its count read the same projection, so both follow changes made in either tab.

## Keep the registration as long as its owner

[Gallery.cs](../Shared/Gallery.cs) mounts each child once and exposes its ID through the gallery contract. The generated Swift model receives the IDs as 64-bit integers. Each placement resolves its own view of the registered screen. Popping a visit removes a placement. Disposing the registration there would also affect future visits from the other tab.

[Main.cs](../iOS/Main.cs) passes the gallery as both the root model and the resource owned by its container. Disconnecting the scene disposes the container and then releases the child registrations. Never persist these process-local IDs. Save a domain key if you need to find a task after relaunch.

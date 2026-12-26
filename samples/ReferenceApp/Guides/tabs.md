# How do I put Oahu screens in tabs?

[Run on iOS](../README.md#run-the-example). In **Projects → Field guide → Check the proof**, tap **Add to Favorites**. Switch to Favorites, check the count above the grid and open the same task. Go back, reopen it and remove the favorite. Switch to Projects. You should still be two levels deep, looking at a task you can add again. Back takes you to Field guide.

## Give each tab its own history

[GalleryViewModelScreen.swift](../iOS/Screens/Sources/Screens/GalleryViewModelScreen.swift) puts a separate SwiftUI `NavigationStack` inside each tab. The links present `OahuMountView` just like other destinations. SwiftUI owns each visit and the Back gesture. Keep the tab roots stable when the count changes.

Try [renaming a task in place](sheets.md#guard-an-inline-rename) and switching tabs before you save. The tab bar can show the new selection immediately. The gallery keeps the last accepted tab in [ProjectNavigation](../iOS/Screens/Sources/Screens/ProjectNavigation.swift) and restores it while the editor waits for confirmation. The gallery presents the alert above the tabs so it stays visible across layout changes. **Keep editing** preserves your draft. **Discard** opens the tab you requested.

## Switch destinations in Compose

[Run on Android](../README.md#run-on-android) and open **Projects → Task inbox**. Refresh, then tap **Hold next reply**. Switch to **Favorites** and back to **Projects**. The inbox is still open, the pending request has stopped and the success count survives. Press Back and reopen the inbox to start a new count.

[GalleryViewModelScreen.kt](../Android/Screens/src/main/kotlin/GalleryViewModelScreen.kt) uses a Material navigation bar. It remembers a destination and scroll position per tab. A `SaveableStateHolder` keeps the visit’s `rememberSaveable` values across switches. Back and Up remove the saved visit. Both actions check the active tab and the specific visit again after an edit decision, so a delayed callback cannot pop a replacement page. The mount stays registered in C#.

The navigation icons come from Material Icons Core. When you add a Compose dependency, check that the .NET host packages its Android classes too. Here the [Gradle catalog](../Android/gradle/libs.versions.toml) selects `material-icons-core` for Kotlin and the [host project](../Android/ReferenceApp.csproj) references the matching `Xamarin.AndroidX.Compose.Material.Icons.Core` package.

To try two open visits on Android, open **Projects → Field guide → Check the proof** and star it. Open it from Favorites and remove the star. Return to Projects. The original visit is still open and shows **Add to Favorites**.

## Share the task

[ProjectTask](../Shared/Planner/ProjectTask.cs) owns a single favorite flag. [TaskDetailViewModelScreen.swift](../iOS/Screens/Sources/Screens/TaskDetailViewModelScreen.swift) calls the generated `toggleFavorite()` method. [TaskBoard](../Shared/Planner/TaskBoard.cs) replaces the changed row. [TaskList.swift](../iOS/Screens/Sources/Screens/TaskList.swift) filters the active board to starred rows. The grid and its count read the same projection, so both follow changes made in either tab.

## Keep the registration as long as its owner

[Gallery.cs](../Shared/Gallery.cs) mounts each child once and exposes its ID through the gallery contract. The generated models receive the IDs as 64-bit integers. Each placement resolves its own view of the registered screen. Popping a visit removes a placement. Disposing the registration there would also affect future visits from the other tab.

The host supplies a [planner file path](architecture.md) and a child screen factory. Pass a factory to `CreateContainer` on the UI thread. The host initializes the Oahu loop and supplies a scope. The sample keeps a reference to the gallery so it can deliver [task links](links.md) to the running app.

```csharp
// Android
_container = OahuScreens.CreateContainer<IGalleryViewModel>(this, scope => _gallery = new Gallery(new Children(scope), plannerPath));

// iOS
_container = OahuScreens.CreateContainer<IGalleryViewModel>(scope => _gallery = new Gallery(new Children(scope), plannerPath));
```

[MainActivity.cs](../Android/MainActivity.cs) disposes the container when the activity is destroyed. [Main.cs](../iOS/Main.cs) does the same when the scene disconnects. If the factory throws, the host closes the scope and releases children already registered.

The host’s child factory adds each child to the scope, including tasks added after launch and tasks restored by Undo.

```csharp
OahuMount MountTask(ITaskDetailViewModel task) =>
    children.Mount(task);
```

[TaskBoard.cs](../Shared/Planner/TaskBoard.cs) still disposes an individual mount when its task is deleted. Closing the gallery container releases the remaining mounts through the scope. Never persist process-local mount IDs. Save a domain key if you need to find a task after relaunch.

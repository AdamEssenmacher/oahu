# How do I search and reorder a list?

[Run the app](../README.md#run-the-example) and open **Projects → Field guide**.

1. Add a task with the plus button. Search for part of its title and swipe left to delete it. Clear the search. Check that the other tasks survived.
2. Long-press **Check the proof** and choose **Add to Favorites**. Open it from the Favorites grid. Leave that detail open while switching to Projects.
3. Tap **Edit** and drag the proof below the other tasks. Tap Done. Star another task. Return to Favorites and verify that the open task is still the proof.
4. In Projects, tap Edit and select both starred rows. Tap the trash button. The unselected task stays put. Return to Favorites, check the deleted-task message and go back to the empty grid.

## Keep a new title local until Add

Type a title and swipe down. Tap plus again to resume. SwiftUI holds one draft per workspace for this scene, even if you leave the list. Cancel asks before discarding a nonblank title. Keep editing preserves it. Add sends one string to C#, where the board trims it and rejects blank input. The generated gallery model delivers the inserted row to SwiftUI. By contrast, the [existing task editor](sheets.md) needs managed validation and a decision about discarding changes.

Use the sheet when trying this example on iOS 17.5. In an earlier version, a SwiftUI alert with a text field and a conditionally enabled Add button dismissed without inserting a row on that simulator. The same test succeeded on iOS 27.2.

## Send identities across the seam

[The gallery contract](../Contracts/Gallery.cs) exposes a keyed list per workspace. [TaskBoard.cs](../Contracts/TaskBoard.cs) assigns each task a stable key and mounts its detail once. Two tasks can have the same title. A rename replaces the row under the same key and preserves its mount. The registration lasts until deletion or scene teardown.

## Keep a row in sync with its detail

To try row updates [on Android](../README.md#run-on-android), scroll down in Explore and open **Check the proof**. Tap **Add to Favorites** and go back. The title now has a star. Reopen it, remove the favorite and go back to see the star disappear.

Each mounted entry creates one row state. Derive it from the saved title and favorite flag, so typing in the editor leaves the list alone until Save succeeds.

```csharp
public IOahuState<TaskRow> Row { get; } = OahuState.Derive(task.Title, task.IsFavorite,
    (title, favorite) => new TaskRow(key, title, favorite, mount.Id));
```

Create the board’s list once with `OahuKeyedList.FromCollection(_entries, entry => entry.Row)`. Return the same state on every read of that entry. Oahu follows each row while the list has observers. A detail can now change its favorite flag without calling back into the board to refresh the row.

[TaskList.swift](../iOS/Screens/Sources/Screens/TaskList.swift) uses the generated row’s `id` for navigation and selection. Keep it as an `OahuKey` while comparing keys in Swift. Convert to a string only when sending the command. A detail resolves its key in the complete board so removing a star can hide a grid tile without closing an open visit. Deleting the task leaves a Back path without mounting a stale ID.

## Keep drag offsets in the right list

SwiftUI owns search text, filter visibility and edit mode. Only the unfiltered list offers reorder handles. A filtered offset can identify a completely different task in the underlying board.

`onMoveRow` translates the drop into a final index. Its closure reads the latest list for each move. Apply the move synchronously in C# so a multi-row drag sees the result of each step. Swipe actions already have the row key and work in either list.

For bulk deletion, pass the selected keys in one command. Resolve them to distinct current indices and remove from highest to lowest. Removing a lower index first would shift the remaining rows. The board’s `ChangeTogether` helper sends one collection reset after the whole selection changes. Oahu reconciles the final order by key, so observers see the selection disappear together. Release the affected mounts after publishing the removal.

## Undo a deletion

After step 4, return to the project list and tap **Undo Delete**. Both tasks return in their previous positions. Favorites should show two tasks again. Open one and change its favorite status to verify the restored detail is live.

Each board records the deleted models, domain keys and positions in memory until you undo or close the scene. One undo restores one deletion, including an entire selection. Insert in ascending order so earlier rows are back before later indices are used. Register a fresh mount for each restored task. A real app with large or persistent data can store snapshots with an appropriate retention policy.

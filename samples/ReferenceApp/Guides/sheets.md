# How do I guard a draft in a sheet?

Open **Projects → Field guide → Check the proof → Edit task** on [Android](../README.md#run-on-android) or [iOS](../README.md#run-the-example). Drag the grabber up to expand the sheet and back to medium. Save stays disabled. Swipe down again to close the unchanged editor.

Reopen the editor, add 15 minutes and swipe down from medium. Choose **Keep editing**. The extra time should still be there. Tap **Cancel → Discard** and reopen. The original duration should be back. Now change the title and duration, then save. Check the new title in the project list. Look for the saved duration on the Android task detail or in Schedule on iOS.

## Share the decision

[The task contract](../Contracts/Gallery.cs) exposes draft fields separately from the saved title and schedule. [TaskEditor.cs](../Shared/Planner/TaskEditor.cs) copies saved values when editing begins. It derives whether the draft differs and whether it is valid. An empty title can be dirty even though saving it is disabled. Save checks the decision again before starting an asynchronous write. The sheet stays open until the model reports success. Try [a failed save and retry](journey.md) to see how it preserves the draft. Discard restores the saved values. [TaskBoard](../Shared/Planner/TaskBoard.cs) uses `OahuState.Derive` to build each row from the saved title and favorite flag. Saving a changed title updates that row. A draft never appears in search results.

## Guard a Material bottom sheet

[TaskDetailViewModelScreen.kt](../Android/Screens/src/main/kotlin/TaskDetailViewModelScreen.kt) starts the session with `model.beginEdit()`. Bind the title with `rememberOahuTextFieldState(model::draftTitle)`. Its input transformation settles each proposal before Save reads it. The stepper writes to `draftMinutes`. Use `canSave` to enable Save and `hasChanges` to protect dismissal. Try clearing the entire title to see why those are different.

The Material sheet checks the proposed state before hiding. Moving between the two visible heights leaves the draft alone. A swipe toward Hidden, a tap outside, Android Back and Cancel all consult the same decision. During a save the editor blocks dismissal. With pending changes it asks for confirmation. Keep editing dismisses only the question. Discard calls `model.discard()` and closes the editor.

Turn on **Fail next save**, change the title and minutes and tap Save. Compare the saved summary with the two fields. Tap Retry to commit both. The switch belongs to this presentation and resets when the request starts. The button calls `model.save(failNext)` and Compose observes `phase`. Only `Saved` closes the sheet automatically. A failed write keeps the draft available and announces the error through a live region.

## Guard an inline rename

Choose **Rename in place**, type a new title and switch tabs. Keep editing leaves you in the editor. Try the switch again and discard. This time the requested tab opens.

The [SwiftUI gallery](../iOS/Screens/Sources/Screens/GalleryViewModelScreen.swift) presents the discard alert on the tab container. Switching tabs can hide the editor before it can present an alert. A task can also be open in both tabs, so the gallery identifies the editing visit by its tab and model. The container stays present while [ProjectNavigation](../iOS/Screens/Sources/Screens/ProjectNavigation.swift) holds the pending action.

Selecting the Projects tab again pops its stack on iOS 27, and selecting the Favorites tab again pops its stack on iOS 18 and 27. iOS 17 leaves the task open. SwiftUI offers no way to refuse that pop. Each stack's path goes through `systemSetPath` or `systemSetFavoritesPath`, which lets the pop happen, puts the editor back in a later task and then asks. Keeping the old path in the binding's setter left the navigation bar with a second Back button and no title. Before iOS 26 the editor returns only after the pop has finished, and the question appears only after the editor has returned, because a path set while the stack animates was sometimes dropped. A tab or [task link](links.md) requested in the meantime replaces the pop as the pending action, and the Favorites grid ignores taps until the editor is back.

The [Compose gallery](../Android/Screens/src/main/kotlin/GalleryViewModelScreen.kt) routes Back, Up, tab changes and sidebar workspace changes through the same inline editor. It remembers where to go while the user decides. The managed task still owns the draft. Both editors also guard [incoming links](links.md#defer-a-link-during-a-save).

## Handle both ways out on iOS

[TaskEditorButton.swift](../iOS/Screens/Sources/Screens/TaskEditorButton.swift) hosts the SwiftUI form in a sheet it presents through UIKit. This gives the example a delegate callback when a swipe is refused. The delegate checks the generated model before dismissal. A clean swipe completes the session after the sheet closes. A blocked swipe and Cancel both ask the same question. Keep editing leaves the session alone. The detent and presentation are local to the visit.

## When native state is enough

Go back to **Projects → Field guide → Filters**. Turn on Favorites only and tap Cancel. The list stays unchanged. Reopen Filters, turn on Favorites only and tap Done. If nothing is starred the list is empty. Turn the filter off and the task returns. [TaskList.swift](../iOS/Screens/Sources/Screens/TaskList.swift) and [TaskSheets.kt](../Android/Screens/src/main/kotlin/TaskSheets.kt) use native sheets and local filter state. The sheet copies the filter value when it opens. Only Done applies that local draft. Cancel and swipe dismissal leave the list unchanged.

If a caller cancels an in-flight save, the model returns to Editing and rethrows cancellation. The draft remains available for retry. The saved task changes only after a successful write.

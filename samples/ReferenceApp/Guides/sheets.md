# How do I guard a draft in a sheet?

Open **Projects → Field guide → Check the proof → Edit task** in the [reference app](../README.md#run-the-example). Drag the grabber up to expand the sheet and back to medium. Save stays disabled. Swipe down again to close the unchanged editor.

Reopen the editor, add 15 minutes and swipe down from medium. Choose **Keep editing**. The extra time should still be there. Tap **Cancel → Discard** and reopen. The original duration should be back. Now change the title and duration, then save. Check the new title in the project list and the new duration in Schedule.

## Share the decision

[The task contract](../Contracts/Gallery.cs) exposes draft fields separately from the saved title and schedule. [TaskEditor.cs](../Contracts/TaskEditor.cs) copies saved values when editing begins. It derives whether the draft differs and whether it is valid. An empty title can be dirty even though saving it is disabled. Save checks the decision again before starting an asynchronous write. The sheet stays open until the model reports success. Try [a failed save and retry](journey.md) to see how it preserves the draft. Discard restores the saved values. Save calls back into [TaskBoard](../Contracts/TaskBoard.cs), which replaces the row if its title changed. A draft never appears in search results.

## Handle both ways out

[TaskEditorButton.swift](../iOS/Screens/Sources/Screens/TaskEditorButton.swift) hosts the SwiftUI form in a sheet it presents through UIKit. This gives the example a delegate callback when a swipe is refused. The delegate checks the generated model before dismissal. A clean swipe completes the session after the sheet closes. A blocked swipe and Cancel both ask the same question. Keep editing leaves the session alone. The detent and presentation are local to the visit.

## When SwiftUI state is enough

Go back to **Projects → Field guide → Filters**. Turn on Favorites only and tap Cancel. The list stays unchanged. Reopen Filters, turn on Favorites only and tap Done. If nothing is starred the list is empty. Turn the filter off and the task returns. [TaskList.swift](../iOS/Screens/Sources/Screens/TaskList.swift) uses a native sheet and local filter state. The sheet copies the filter value when it opens. Only Done applies that local draft. Cancel and swipe dismissal leave the list unchanged.

# How do I combine these pieces?

[Run on Android](../README.md#run-on-android) or [run on iOS](../README.md#run-the-example) and open **Projects → Field guide**. Start with an empty Favorites grid and leave the app running throughout. The editor simulates the delay and failure of a save. Committed changes go to [local storage](architecture.md). It needs no account or server.

## Follow one task through both tabs

1. Tap **New task** or **+**, enter **Night walk** and tap Add. Open the new task, choose **Schedule** and increment Minutes once. The New York example now runs from 01:30 to 03:45 across the [spring clock change](schedule.md). Go Back.
2. Choose **Edit task**, expand the sheet and increment Minutes to 90. Turn on **Fail next save**, append ` outside` to the title and tap Save. The sheet stays open. Check that the draft contains the new title and 90 minutes while the saved summary still says **Night walk · 75 min**.
3. Tap **Retry** without retyping anything. The sheet closes and the task displays the new title. Tap **Add to Favorites**.
4. Switch to **Favorites**, check for **1 favorite** and open the task. Schedule should show 01:30 to 04:00 and 90 minutes. Go Back, choose **Rename in place**, append ` today` and tap **Save title**. Switch to **Projects**. The original detail should display the new title and still offer **Remove from Favorites**.
5. Go Back to Field guide. Turn on **Filters → Favorites only** and tap Done. Swipe left on the renamed row and delete it. Switch to Favorites. The open visit shows **Task deleted**. Go Back to the empty grid.

## Run the whole journey on Android

Start with the [packed Android app](../README.md#run-on-android) installed on an unlocked portrait emulator. Replace the serial below with the one from `adb devices`.

```sh
python3 tests/android/ReferenceApp/check_planner_journey.py emulator-5554
```

The [Android check](../../../tests/android/ReferenceApp/check_planner_journey.py) launches the app once and checks that the same process reaches the empty Favorites grid. As in the [iOS journey](../../../tests/ios/ReferenceApp/ReferenceAppTests.swift), leave each detail open when switching tabs. This lets you see the original visit update after a rename and retire after deletion.

## Commit the draft only after success

[The task contract](../Contracts/Gallery.cs) exposes the saved values, editable draft, save eligibility and edit phase. [TaskEditor.cs](../Shared/Planner/TaskEditor.cs) snapshots the accepted title and duration before awaiting the simulated write. During the write, the managed model rejects further edits, duplicate saves and discard. The [Save button](../iOS/Screens/Sources/Screens/TaskEditorButton.swift) starts an independent Swift task to await the write. Removing the button leaves the write running. Cancelling that task or closing the mount requests cancellation through the supplied token. For work that should stop as soon as its view disappears, [await directly in the view’s task](cancellation.md).

On failure, the saved values stay intact. The native switch resets when starting the request, so Retry can succeed. The user can also keep editing or discard. On success, the model updates both saved values, refreshes the keyed row and publishes the saved phase.

[The sheet](../iOS/Screens/Sources/Screens/TaskEditorButton.swift) awaits `model.save(simulateFailure)` and dismisses only if `model.phase == .saved`. The await can also end after failure or screen closure. The phase drives the toolbar while the write is in progress. [The inline editor](../iOS/Screens/Sources/Screens/TaskDetailViewModelScreen.swift) uses the same operation. [ProjectNavigation.swift](../iOS/Screens/Sources/Screens/ProjectNavigation.swift) defers navigation requested during a save. A failed sheet save still requires the user to decide whether to leave the draft.

In [Compose](../Android/Screens/src/main/kotlin/TaskDetailViewModelScreen.kt), both editors call `model.save(...)` and observe `model.phase`. The sheet shows the committed values alongside the draft on failure. Only `EditPhase.Saved` finishes the editor automatically. The [schedule](../Android/Screens/src/main/kotlin/TaskSchedule.kt) reads the committed duration, so the second visit shows the change from 75 to 90 minutes after Retry.

## Keep identity stable

[TaskBoard.cs](../Shared/Planner/TaskBoard.cs) keeps one registered detail per task. [SwiftUI](../iOS/Screens/Sources/Screens/TaskList.swift) and [Compose](../Android/Screens/src/main/kotlin/TaskActions.kt) resolve the same key in both tabs. Each new detail registration belongs to the [gallery scope](tabs.md#keep-the-registration-as-long-as-its-owner). A title change replaces the row and preserves the mount. Deleting the row retires its registration. A visit can then show a missing task and offer Back without ever reusing that registration.

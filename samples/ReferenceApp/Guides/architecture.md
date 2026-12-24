# How do I share an application between SwiftUI and Compose?

Start with [Projects → Agenda](../README.md#start-with-the-planner). The [SwiftUI and Compose controls](../README.md#one-action-in-two-native-screens) both send a task key to C#. Follow **Check the proof** through the application to see which decisions each layer makes.

## Follow one change

These members of [`IGalleryViewModel`](../Contracts/Gallery.cs) describe what the screens can read and do.

```csharp
IOahuKeyedList<AgendaRow> StudioAgenda { get; }
IOahuKeyedList<AgendaRow> HomeAgenda { get; }
IOahuState<int> OpenMinutes { get; }
void ToggleCompleted(string key);
```

1. **Choose the task.** The native screen picks the agenda for the selected workspace. When you tap the completion control, [Gallery](../Shared/Gallery.Planner.cs) passes `studio-proof` to the active [TaskBoard](../Shared/Planner/TaskBoard.cs). The board ignores a key that no longer belongs to it.
2. **Commit the change.** [ProjectTask](../Shared/Planner/ProjectTask.cs) flips the completion flag. Its [commit method](../Shared/Planner/Schedule.cs) updates the values observed by task detail and tells the board to refresh. The task keeps its identity and favorite flag.
3. **Update the screens.** The board builds a new agenda from the committed tasks and reconciles rows by key. [Gallery](../Shared/Gallery.cs) derives `OpenMinutes` from the selected workspace and both boards’ totals. The UI can display 120 minutes immediately while [PlannerStore](../Shared/Planner/PlannerStore.cs) writes the change to disk.

## Calculate workload and conflicts in C#

The three original Studio tasks start together. Completing **Check the proof** leaves two overlapping one-hour tasks. They require 120 minutes of effort even though they occupy the same hour on the calendar.

[`Agenda.Build`](../Shared/Planner/Planner.cs) orders open tasks by start time, with completed tasks last. Only open tasks count toward the total or trigger a warning.

```csharp
if (!task.Completed)
{
    minutes += task.Minutes;
    conflict = task.Start < latestEnd ||
        (i + 1 < sorted.Length && !sorted[i + 1].Completed && sorted[i + 1].Start < task.End);
    if (task.End > latestEnd) latestEnd = task.End;
}
```

Checking the next start flags the first task in an overlap. Remembering the latest end catches a long appointment that spans several shorter ones. The strict comparisons let one appointment start exactly when another ends. [PlannerTests](../Shared.Tests/PlannerTests.cs) covers both cases without launching either UI.

Each screen formats the start time in the device’s time zone. Open [Schedule](schedule.md) to choose another start or inspect the same instant in New York and London.

## Where the code lives

| Project | Responsibility |
| --- | --- |
| [Contracts](../Contracts/Contracts.csproj) | Public interfaces and values that cross the seam |
| [Shared](../Shared/Shared.csproj) | Ordinary .NET planner data, scheduling rules, JSON storage, view models, services and [adapters](adapters.md) |
| [iOS](../iOS/ReferenceApp.csproj) and [Android](../Android/ReferenceApp.csproj) | Platform entry point, storage location, screen registration, native controls and presentation |
| [ShareExtension](../ShareExtension/ShareExtension.csproj) and [ShareContracts](../ShareContracts/ShareContracts.csproj) | The iOS app's [share extension](links.md#write-a-note-in-the-ios-share-sheet), with a contract, a view model and a Swift package of its own |
| [Shared.Tests](../Shared.Tests/Shared.Tests.csproj) | Desktop tests for the same library the mobile apps reference |

Start an existing application at its domain boundary. The records and scheduling algorithm in [Planner.cs](../Shared/Planner/Planner.cs) have no Oahu or mobile dependencies. The view model maps them to editable and observable values. For an object that already raises property changes, see [Digest settings](adapters.md).

[Main.cs](../iOS/Main.cs) and [MainActivity.cs](../Android/MainActivity.cs) supply the child screen factory. Each host implements one generic method that calls its platform’s `OahuScreens.Mount<T>` and registers the result with the gallery scope. Pass the **contract interface** as T. The [desktop tests](../Shared.Tests/PlannerTests.cs) use the same factory with `OahuTestLoop` instead. The host owns screen lifetime. Domain keys survive when that lifetime ends.

## Loading, saving and recovery

The host opens a private local file. [PlannerStore](../Shared/Planner/PlannerStore.cs) uses source-generated JSON for Native AOT. A missing file seeds Studio and Home. An empty saved workspace stays empty. A read failure keeps the gallery on the error screen.

The gallery loads the document before applying a pending link or restoring a route. Each committed change submits a detached snapshot of both boards in order. The store closes a temporary file before replacing the previous version. An unsuccessful write leaves the current changes in memory and exposes **Changes unsaved. Retry**. The editor’s simulated save failure is separate and keeps edits in the draft.

Overlapping load requests in one gallery share a single read. Each gallery remembers the bytes it loaded or last saved. The store checks that snapshot before replacing the file on the same serial queue. If a second activity saved changes first, the stale window reports a conflict and keeps its edits in memory. Copy any edits you need before closing that window and reopening the planner. Retrying a failed write cannot overwrite a conflicting version. This protects galleries in one app process.

After completing the first task on a fresh launch, wait for **Changes saved** in Agenda before force-quitting. The workload updates immediately. Only the latest successful file replacement produces that confirmation. Each installation has its own file. There is no account or cross-device sync. Task keys, ordering, favorites, schedules and completion survive a relaunch. Mount IDs, undo history, unsaved drafts, passwords and the other Explore examples stay out of the file. Android can [restore navigation separately](links.md#return-after-android-reclaims-memory).

## Recover an unreadable planner

At **Couldn’t open planner**, choose **Try again** to read the file again without changing it. This is the only option when the app can’t access the file. If the app can read the bytes but the JSON is truncated, uses an unsupported version or fails validation, it also offers **Use example tasks**.

1. Choose **Use example tasks** to review what will happen to Studio and Home. **Cancel** leaves the file untouched.
2. Confirm **Start over** to keep the original file as a backup and start both workspaces with the original examples. This does not repair or import the old tasks.
3. Open **Projects → Agenda**, complete **Check the proof** and wait for **Changes saved**. Relaunch and check that 120 minutes remain.

[SwiftUI](../iOS/Screens/Sources/Screens/GalleryViewModelScreen.swift) and [Compose](../Android/Screens/src/main/kotlin/GalleryViewModelScreen.kt) own the confirmation dialogs. [Gallery](../Shared/Gallery.Planner.cs) accepts `RecoverPlanner` only after an invalid document. [PlannerStore](../Shared/Planner/PlannerStore.cs) checks the bytes again on the same queue as ordinary saves. If another window repaired the file, the app opens that version. A different invalid document needs a new confirmation.

The store writes the examples to a temporary file and uses `File.Replace` to keep the original alongside `planner.json` as `planner.json.<unique-id>.bak`. If the replacement fails, the app stays on the error screen and offers **Try again**. Backups stay in the app’s private storage. There’s no in-app restore command, and uninstalling the app can remove the backups.

### Try recovery with a separate file

Install the [sample](../README.md) first. Finish any unsaved work before restarting it. In a Mac terminal, make a fresh identifier once.

```sh
fixture=invalid-$(uuidgen | tr -d '-')
```

On iOS, with one simulator booted, run the following command.

```sh
SIMCTL_CHILD_OAHU_PLANNER="$fixture" xcrun simctl launch --terminate-running-process booted com.adamessenmacher.oahu.referenceapp
```

On Android, replace the serial with your emulator’s entry from `adb devices`.

```sh
serial=emulator-5554
activity=$(adb -s "$serial" shell cmd package resolve-activity --brief com.adamessenmacher.referenceapp | tail -1 | tr -d '\r')
adb -s "$serial" shell am start -S -W -n "$activity" --es oahu.planner "$fixture"
```

The [iOS test](../../../tests/ios/ReferenceApp/ReferenceAppTests.swift) and [Android check](../../../tests/android/ReferenceApp/check_recovery.py) use the same launch options. Each identifier selects a separate test file that starts truncated. Repeat the launch command with the **same** identifier to reopen that file after recovery. A normal launch uses your regular planner.

## Test without a mobile SDK

From the repository root with .NET 11, run the following command. The script packs the core and testing projects and runs the tests against an isolated copy of the three desktop projects.

```sh
bash tests/ReferenceApp/check-shared.sh
```

To use a candidate feed containing both packages, pass its absolute path and version. With a configured package source in a standalone checkout you can also run `dotnet test --project Shared.Tests` from the sample directory.

See [planner tests](../Shared.Tests/PlannerTests.cs) for shared behavior and [storage tests](../Shared.Tests/StorageTests.cs) for file recovery. The [iOS checks](../../../tests/ios/ReferenceApp/ReferenceAppTests.swift) and [Android check](../../../tests/android/ReferenceApp/check_agenda.py) also exercise a real process restart. They use separate test documents. Other automated examples can request an in-memory board to start with predictable tasks.

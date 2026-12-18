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
| [Shared.Tests](../Shared.Tests/Shared.Tests.csproj) | Desktop tests for the same library the mobile apps reference |

Start an existing application at its domain boundary. The records and scheduling algorithm in [Planner.cs](../Shared/Planner/Planner.cs) have no Oahu or mobile dependencies. The view model maps them to editable and observable values. For an object that already raises property changes, see [Digest settings](adapters.md).

[Main.cs](../iOS/Main.cs) and [MainActivity.cs](../Android/MainActivity.cs) supply the child screen factory. Each host implements one generic method that calls its platform’s `OahuScreens.Mount<T>` and registers the result with the gallery scope. Pass the **contract interface** as T. The [desktop tests](../Shared.Tests/PlannerTests.cs) use the same factory with `OahuTestLoop` instead. The host owns screen lifetime. Domain keys survive when that lifetime ends.

## Loading, saving and recovery

The host opens a private local file. [PlannerStore](../Shared/Planner/PlannerStore.cs) uses source-generated JSON for Native AOT. A missing file seeds Studio and Home. An empty saved workspace stays empty. A malformed or unsupported document stops loading and offers a retry, preserving the file. Fix or restore the file before retrying.

The gallery loads the document before applying a pending link or restoring a route. Each committed change submits a detached snapshot of both boards in order. The store closes a temporary file before replacing the previous version. An unsuccessful write leaves the current changes in memory and exposes **Changes unsaved. Retry**. The editor’s simulated save failure is separate and keeps edits in the draft.

Overlapping load requests in one gallery share a single read. Each gallery remembers the bytes it loaded or last saved. The store checks that snapshot before replacing the file on the same serial queue. If a second activity saved changes first, the stale window reports a conflict and keeps its edits in memory. Copy any edits you need before closing that window and reopening the planner. Retrying a failed write cannot overwrite a conflicting version. This protects galleries in one app process.

After completing the first task on a fresh launch, wait for **Changes saved** in Agenda before force-quitting. The workload updates immediately. Only the latest successful file replacement produces that confirmation. Each installation has its own file. There is no account or cross-device sync. Task keys, ordering, favorites, schedules and completion survive a relaunch. Mount IDs, undo history, unsaved drafts, passwords and the other Explore examples stay out of the file. Android can [restore navigation separately](links.md#return-after-android-reclaims-memory).

## Test without a mobile SDK

From the repository root with .NET 11, run the following command. The script packs the core and testing projects and runs the tests against an isolated copy of the three desktop projects.

```sh
bash tests/ReferenceApp/check-shared.sh
```

To use a candidate feed containing both packages, pass its absolute path and version. With a configured package source in a standalone checkout you can also run `dotnet test --project Shared.Tests` from the sample directory.

See [planner tests](../Shared.Tests/PlannerTests.cs) for shared behavior and [storage tests](../Shared.Tests/StorageTests.cs) for file recovery. The [iOS checks](../../../tests/ios/ReferenceApp/ReferenceAppTests.swift) and [Android check](../../../tests/android/ReferenceApp/check_agenda.py) also exercise a real process restart. They use separate test documents. Other automated examples can request an in-memory board to start with predictable tasks.

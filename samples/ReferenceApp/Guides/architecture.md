# How do I share an application between SwiftUI and Compose?

Open **Projects → Agenda** on either platform. With the original Studio tasks you should see 180 minutes remaining. Complete **Check the proof**. The task moves below the open appointments and the workload drops to 120 minutes. Reopen the app, return to Agenda and reopen the task. Tap its title, choose **Mark complete** and return. Check the same task in Field guide. Completed titles have a line through them. Reopen the task, edit the duration and return. The same task also opens from Field guide and, if starred, from Favorites.

## Follow one change

1. [SwiftUI](../iOS/Screens/Sources/Screens/AgendaView.swift) renders a list with a completion button. [Compose](../Android/Screens/src/main/kotlin/Agenda.kt) renders a lazy list with a checkbox. Both send the task key to `toggleCompleted`.
2. [IGalleryViewModel](../Contracts/Gallery.cs) describes the command, keyed appointments and remaining minutes. [Gallery](../Shared/Gallery.Planner.cs) selects the current board. The board ignores keys that no longer belong to that workspace.
3. [ProjectTask](../Shared/Planner/Schedule.cs) replaces the committed task. [TaskBoard](../Shared/Planner/TaskBoard.cs) reconciles the agenda by key and publishes the new total. A completion leaves the task in its project and preserves its favorite flag.
4. [Agenda.Build](../Shared/Planner/Planner.cs) orders open appointments by instant and uses the latest previous end to detect overlap. Adjacent intervals can touch. Completed appointments contribute neither conflicts nor workload. The total counts effort, so two simultaneous one-hour tasks still require 120 minutes. The example starts tasks together to make conflicts visible.
5. Each native screen formats dates in the device time zone. Open a task’s [Schedule](schedule.md) to choose another start or inspect the same instant in New York and London. Neither client recalculates the workload.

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

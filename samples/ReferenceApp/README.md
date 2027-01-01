# Oahu reference app

The native iOS, Android and experimental GNOME, KDE and WinUI 3 planners use one [shared C# application](Shared/Shared.csproj).

On iOS and Android, open **Projects** to create and schedule tasks and track the remaining work. In **Favorites**, open the same tasks with a separate navigation history. **Explore** has smaller examples you can try individually.

[Try the native previews](#try-the-native-previews) · [Run on iOS](#run-the-example) · [Run on Android](#run-on-android) · [Run on GNOME](#run-on-gnome) · [Run on KDE](#run-on-kde) · [Run on Windows](#run-on-windows) · [Test the planner without a mobile SDK](Guides/architecture.md#test-without-a-mobile-sdk)

## Start with the planner

1. On a fresh installation, open **Projects → Agenda** in the **Studio** workspace. Three one-hour tasks start at the same time. They conflict, but each still takes an hour of work. The total is **180 min remaining**.
2. Complete **Check the proof** using the circle or checkbox beside its title. The task moves below the open appointments. The two remaining tasks still conflict and the total drops to **120 min remaining**.
3. Wait for **Changes saved**, then quit and relaunch the app. Return to Agenda. The total is still 120 minutes. Tap the task title, choose **Reopen task** and go back. The total returns to 180 minutes.

Each installation saves its own planner locally. Changes stay on that device.

## Run on GNOME

On the experimental `gnome` branch, the [GTK 4 and libadwaita planner](GNOME)
uses the same [contracts](Contracts/Gallery.cs), [view models](Shared/Gallery.cs)
and [local store](Shared/Planner/PlannerStore.cs) as the mobile apps.
Install the [GTK build tools](../../docs/getting-started-gtk.md#install-the-tools)
and [libadwaita](../../docs/getting-started-gtk.md#run-the-gnome-planner).
Run this command from the repository root on a GNOME desktop. The script
builds and restores matching local packages for the core, GTK host and generator.

```sh
bash tests/gtk/planner.sh Debug --run
```

The window opens on **Studio → Agenda**. Mark **Check the proof** complete and
wait for **Changes saved** in the sidebar. Close the window and run the command
again. Select the task title, choose **Reopen Task** and close the dialog. The
total returns to 180 minutes. On a narrow window, use the sidebar button to
switch workspaces or sections.

**All Tasks** lets you search by title, change the order and star tasks.
**Favorites** opens the same task editor. Save a draft to commit its title
and duration. Start time, completion and favorites save immediately. After
deleting a task, choose **Undo Deletion** in the sidebar to restore it.
**Inbox** offers a simulated suggestion for the current workspace.

The app keeps `oahu/planner/planner.json` under the local application data
directory, usually `~/.local/share`. If the file is unreadable, **Restore Example
Tasks** asks for confirmation and saves the original beside it as a `.bak` file.
The [automated journey](../../tests/gtk/README.md#verify-the-gnome-planner)
runs in an isolated data directory.

## Run on KDE

The [KDE app](KDE/KDE.csproj) opens directly in **Studio → Agenda**. Use the checkbox
beside **Check the proof** and follow the [planner steps](#start-with-the-planner).
Click a title to edit the task. The sidebar also has **All tasks**, **Favorites** and
**Inbox**. The mobile Explore examples and external task links have no desktop UI yet.

On Linux, install the [Qt and .NET build tools](../../tests/qt/README.md#try-the-kde-counter).
On Fedora 45 the desktop packages are `kf6-kirigami`, `kf6-qqc2-desktop-style` and
`breeze-icon-theme`. From the repository root, run

```sh
bash tests/qt/planner.sh Debug --run
```

The script packs the core, the Qt host and the generator into a local NuGet feed.
The [first screen guide](../../docs/getting-started-qt.md) explains how to consume
those packages in your own project.
The desktop app uses the original [Contracts](Contracts/Contracts.csproj) and
[Shared](Shared/Shared.csproj) projects. It saves changes in
`$XDG_DATA_HOME/oahu/planner/planner.json`, normally `~/.local/share/oahu/planner/planner.json`.
If the stored data is invalid, **Recover planner** asks for confirmation and keeps a backup
beside the original before restoring the examples.

To [test the planner](../../tests/qt/README.md#try-the-kde-planner) without touching your
tasks, omit `--run`. Each command checks the UI across separate launches using temporary files.

```sh
bash tests/qt/planner.sh Debug
bash tests/qt/planner.sh Release
```

Release publishes a Native AOT executable in `artifacts/qt/Planner/app`. Keep
`OahuPlanner` and `liboahu-qt.so` together. The target machine needs compatible system
Qt libraries including Qt Test, the Quick Controls and Kirigami QML modules, KDE's
desktop style and a Qt platform plugin for the display.

## Run on Windows

On a signed-in Windows 11 desktop with the [WinUI and Native AOT tools](../../tests/windows/README.md#run-the-winui-conformance-app), run the following from the repository root.

```powershell
.\tests\windows\run-reference.ps1
```

The [runner](../../tests/windows/README.md#run-the-winui-reference-app) prints the output directory. Open `Debug\ReferenceApp.WinUI.exe` or `NativeAOT\ReferenceApp.WinUI.exe` there. Both open directly in **Studio → Agenda**. Try the steps above, then switch to **Home**, search for a task, star it and open it from **Favorites**. In the editor, change the title or minutes, select **Fail next save** and press **Save**. The draft stays open so you can choose **Retry**.

The Windows sample focuses on the planner. The [window](WinUI/PlannerWindow.xaml) uses WinUI compiled bindings and passes each task key to its controls through `Tag`. Whichever list you use, the window resolves the same mounted task. The [editor](WinUI/TaskEditor.xaml.cs) listens to that task only while the dialog is open. The mobile apps also include scheduling controls, independent navigation histories and **Explore**.

To follow a change through the Windows code, switch workspaces. [PlannerWindow](WinUI/PlannerWindow.xaml.cs) groups changes to selection, project and remaining time with `OahuObservations`. Search and section changes come from WinUI. Open a task and compare its title and minutes in [TaskEditor](WinUI/TaskEditor.xaml.cs). The title uses `OahuTextBox` for text and composition. The minutes still use an ordinary `NumberBox.ValueChanged` handler. See [how to adopt either helper](../../docs/getting-started-winui.md#adopt-a-helper-in-one-view) and the [measured refresh counts](../../tests/windows/README.md#compare-planner-refreshes).

## One action in two native screens

Both controls send the task’s key through the generated `GalleryViewModel`. These excerpts from [SwiftUI](iOS/Screens/Sources/Screens/AgendaView.swift) and [Compose](Android/Screens/src/main/kotlin/Agenda.kt) omit styling and accessibility modifiers.

<table>
<thead>
<tr>
<th>SwiftUI · AgendaView.swift</th>
<th>Compose · Agenda.kt</th>
</tr>
</thead>
<tbody>
<tr>
<td valign="top">

```swift
Button {
    model.toggleCompleted(row.key)
} label: {
    Image(systemName: row.completed
        ? "checkmark.circle.fill"
        : "circle")
}
```

</td>
<td valign="top">

```kotlin
Checkbox(
    checked = row.completed,
    onCheckedChange = {
        model.toggleCompleted(row.key)
    },
)
```

</td>
</tr>
</tbody>
</table>

The [C# contract](Contracts/Gallery.cs) exposes `ToggleCompleted(string key)`, the agenda rows, and the remaining minutes. [Gallery](Shared/Gallery.Planner.cs) routes the key to the selected workspace.

```csharp
public void ToggleCompleted(string key) => Current.ToggleCompleted(key);
```

The board finds the task by key, so moving the row doesn’t change which task the user tapped. [ProjectTask](Shared/Planner/ProjectTask.cs) handles completion from both Agenda and task detail.

```csharp
public void ToggleCompleted() => Commit(Saved with { Completed = !Saved.Completed });
```

On each committed edit, [TaskBoard](Shared/Planner/TaskBoard.cs) runs the [scheduling rules](Shared/Planner/Planner.cs) and publishes the updated rows and total.

```csharp
private void RefreshAgenda()
{
    var agenda = Agenda.Build(Snapshot());
    _agenda.Reconcile(agenda.Items.Select(a => new AgendaRow(a.Task.Key, a.Task.Title,
        a.Task.Start, a.Task.Minutes, a.Task.Completed, a.Conflict)));
    _openMinutes.Set(agenda.OpenMinutes);
}
```

The screens read `row.conflict` and `model.openMinutes`. SwiftUI shows a warning label with an icon. Compose uses the Material theme’s error color for the warning text. You can change how overlaps are calculated in C# and [test the rule on the desktop](Shared.Tests/PlannerTests.cs) without editing either screen.

## Planner guides

- [Follow the change from the contract to local storage](Guides/architecture.md) and see where each project fits.
- [Recover an unreadable planner](Guides/architecture.md#recover-an-unreadable-planner) with a native confirmation and a backup of the original file.
- [Walk through the full planner journey](Guides/journey.md) from scheduling to a failed save, retry, rename, and deletion.
- [Use tabs](Guides/tabs.md) and [switch workspaces](Guides/workspaces.md) with a menu, sidebar, or drawer.
- [Search, reorder, and undo deletion](Guides/collections.md) or [refresh the task inbox](Guides/refresh.md).
- [Schedule a task](Guides/schedule.md), [protect a draft in a sheet](Guides/sheets.md), and [handle an incoming task link](Guides/links.md).

## Explore one technique

Open **Explore** for focused examples. Start with [Counter](Guides/counter.md) to show a first screen, then try [text editing and settlement](Guides/editing.md), [password confirmation](Guides/password.md), [dependent controls](Guides/controls.md), [view cancellation](Guides/cancellation.md), or [adapting an existing .NET view model](Guides/adapters.md).

## Try the native previews

The [weekly alerts fixture](Previews/AlertPreviews.cs) sets up the [Controls view model](Shared/Examples/Controls.cs) once for both IDEs. Pick a platform below. Run the command from the repository root with the .NET 11 SDK. The script packs Oahu from source and builds the native screens in Debug. It leaves the generated models in this checkout and the local packages they use under `artifacts/previews.*`. You don’t need to install or launch the app.

### Xcode

Use an Apple silicon Mac with the .NET iOS workload, the matching Xcode, and an iOS 17 or newer simulator runtime.

```sh
bash tests/ReferenceApp/preview.sh ios
```

Open [iOS/Screens/Package.swift](iOS/Screens/Package.swift) in Xcode. Choose an iPhone simulator and open [ControlsViewModelScreen.swift](iOS/Screens/Sources/Screens/ControlsViewModelScreen.swift). Show **Editor → Canvas** and resume **Weekly alerts** if the canvas is paused. Choose **Color Scheme Variants** to compare appearances.

### Android Studio

Use the .NET Android workload, JDK 21, Android SDK platform 37, and Android Studio. Set `JAVA_HOME` and `ANDROID_HOME` before running the command.

```sh
bash tests/ReferenceApp/preview.sh android
```

Open the [Android](Android) folder in Android Studio. After Gradle sync, select the debug variant and open [WeeklyAlerts.kt](Android/Screens/src/preview/kotlin/WeeklyAlerts.kt). Choose **Split**, then **Build & Refresh** if prompted. The two previews show light and dark themes.

### Change the shared state

Find **Weekly · 75% · 3x** in the summary. In [AlertPreviews.cs](Previews/AlertPreviews.cs), change `alerts.Volume.Edit(75)` to `alerts.Volume.Edit(73)`. Rebuild and the summary still says **75%**. Now try `72` and it says **70%**. The C# view model rounds to the nearest five before Oahu captures what the screen will see.

After editing the fixture, run the corresponding command below for each IDE you’re using, then refresh the preview. These commands reuse the packages restored by the setup scripts. Rerun setup if you build Release, clean the package cache, or change Oahu itself.

```sh
dotnet build samples/ReferenceApp/iOS -c Debug -r iossimulator-arm64 --no-restore -t:OahuBuildSwiftPackage
dotnet build samples/ReferenceApp/Android -c Debug -r android-arm64 --no-restore -t:OahuBuildGradleModule
```

While editing just Swift or Kotlin, refresh in the IDE. The previews use captured state, so tapping Reset in a preview won’t run C#. Open **Explore → Dependent controls** in the running app to try the [live interaction](Guides/controls.md).

## Run the example

To build and launch the app on a booted iPhone simulator without running the release checks, use an Apple silicon Mac with the .NET 11 SDK, the iOS workload, the matching Xcode, and an iOS simulator runtime. From the repository root, run:

```sh
bash tests/ReferenceApp/preview.sh ios --run
```

This builds the local packages and opens the app on the booted simulator. Edit `samples/ReferenceApp` in this checkout to make changes.

### Run the release checks

Use an Apple silicon Mac with the .NET 11 SDK, its iOS workload and the matching Xcode and simulator runtime. From the repository root, run

```sh
bash tests/ios/ReferenceApp/check.sh
```

This packs four local NuGet packages (`AdamE.Oahu`, `AdamE.Oahu.Testing`, `AdamE.Oahu.Build` and `AdamE.Oahu.iOS`), builds an independent copy of the sample, publishes an unsigned Native AOT device build, and runs the UI tests on a temporary simulator. The first line names the workspace containing the editable copy under `app/`. The script removes its simulator on exit and keeps the copy for you.

To interact with the app, start one iPhone in Simulator and run these commands from that workspace. They install the app on the booted simulator, replacing any previous installation of this sample.

```sh
xcrun simctl install booted app/iOS/bin/Release/net11.0-ios/iossimulator-arm64/ReferenceApp.app
xcrun simctl launch booted com.adamessenmacher.oahu.referenceapp
```

To try a change, edit the copy in `app/`, rebuild from the workspace with the command below and install again. The copy has its own NuGet configuration. Keep the adjacent candidate feed and package cache with it.

```sh
NUGET_PACKAGES="$PWD/packages" dotnet build app/iOS -c Release -r iossimulator-arm64
```

The [test instructions](../../tests/ios/README.md#reference-app) explain how to supply existing packages.

## Run on Android

Install the .NET 11 SDK with the Android workload, JDK 21, Android SDK platform 37, Build Tools 36.0.0, and Platform-Tools. Set `JAVA_HOME` and `ANDROID_HOME` and put `adb` on your path. Start an arm64 or x86_64 emulator running API 28 or later. From the repository root, substitute its serial from `adb devices`.

```sh
bash tests/android/ReferenceApp/run.sh emulator-5554
```

The script packs four Oahu packages (`AdamE.Oahu`, `AdamE.Oahu.Testing`, `AdamE.Oahu.Build` and `AdamE.Oahu.Android`) and builds an isolated copy with its own NuGet cache. It checks the restored archives against the feed, replaces the sample APK on that emulator, and opens Explore. To reuse a candidate feed that holds these four at one version, append the feed directory and version to the command. The first output line gives the workspace. Open `app/Android` there to inspect the Gradle project and generated Kotlin.

Switch to **Projects → Agenda** to [try the planner](#start-with-the-planner). For automated checks, use the same emulator serial. Each check restarts the installed sample.

| Interaction | Command |
| --- | --- |
| Agenda completion and relaunch | `python3 tests/android/ReferenceApp/check_agenda.py emulator-5554` |
| [Planner recovery](Guides/architecture.md#recover-an-unreadable-planner) | `python3 tests/android/ReferenceApp/check_recovery.py emulator-5554` |
| Counter and navigation | `python3 tests/android/ReferenceApp/check_counter.py emulator-5554` |
| View cancellation and cleanup | `python3 tests/android/ReferenceApp/check_cancellation.py emulator-5554` |
| Text settlement, saving, and search | `python3 tests/android/ReferenceApp/check_editing.py emulator-5554` |
| Password confirmation with disposable input | `python3 tests/android/ReferenceApp/check_password.py emulator-5554` |
| Alert permission, delivery, and volume | `python3 tests/android/ReferenceApp/check_controls.py emulator-5554` |
| Digest settings and device replacement | `python3 tests/android/ReferenceApp/check_digest.py emulator-5554` |
| [Complete planner journey](Guides/journey.md) in one launch | `python3 tests/android/ReferenceApp/check_planner_journey.py emulator-5554` |
| Task detail and gallery favorite state | `python3 tests/android/ReferenceApp/check_favorites.py emulator-5554` |
| New task drafts, filters, and swipe deletion | `python3 tests/android/ReferenceApp/check_task_creation.py emulator-5554` |
| Keyed moves, multiple selection, and undo | `python3 tests/android/ReferenceApp/check_task_list.py emulator-5554` |
| Workspace drafts and duplicate task titles | `python3 tests/android/ReferenceApp/check_task_identity.py emulator-5554` |
| Task editing, dismissal, and retry | `python3 tests/android/ReferenceApp/check_task_editor.py emulator-5554` |
| Task scheduling and temporal controls | `python3 tests/android/ReferenceApp/check_task_schedule.py emulator-5554` |
| Inline rename and guarded navigation | `python3 tests/android/ReferenceApp/check_task_rename.py emulator-5554` |
| Cold and warm task links, Back and missing tasks | `python3 tests/android/ReferenceApp/check_task_links.py emulator-5554` |
| Deferred task links during editing and saving | `python3 tests/android/ReferenceApp/check_task_deferred.py emulator-5554` |
| Inbox refresh, import, cancellation, and tab history | `python3 tests/android/ReferenceApp/check_inbox.py emulator-5554` |
| Workspace menu, drawer, and favorites | `python3 tests/android/ReferenceApp/check_workspaces.py emulator-5554` |
| [Rotation, backgrounding, and activity replacement](Guides/workspaces.md#rotate-and-resume-a-live-workspace) | `python3 tests/android/ReferenceApp/check_adaptive.py emulator-5554` |
| Sidebar and resizing | `python3 tests/android/ReferenceApp/check_workspace_resize.py emulator-5554` |

Start the workspace checks on a portrait phone emulator. The resize and rotation checks temporarily change the emulated display and restore its original settings on exit.

The gallery belongs to the activity. Rotation and window resizing update the Compose layout in place. Recreating the activity loads the saved planner into a new gallery.

## Try a screen reader

Use VoiceOver or TalkBack on an English device. Choose the largest text setting. Use sample text only.

1. Move through Explore by heading and then by control. Check that the selected tab and each destination have meaningful names.
2. Open Counter. Find Count and its value together. Activate Increment and check for 42. Reset should return to 41. Confirm each action is a separate focus stop.
3. Open Text editing. Select Uppercase and check that you can identify the active policy without color. Enter `abc`, save and compare the field, Managed and Saved. Replace the title from C# and check that Saved still reads `ABC`.
4. Open Password form. Check the two secure fields by name, reveal and hide the first and verify that the second stays secure. Check that Submit is disabled when the entries are empty.
5. Open the workspace drawer, select Home and return. Check that focus stays inside the open drawer and returns to the content when it closes.

The [iOS checks](../../tests/ios/ReferenceApp/acceptance.md) and [Android checks](../../tests/android/ReferenceApp/acceptance.md) inspect accessibility elements. Listening to announcements and following focus through transitions still need a screen reader.

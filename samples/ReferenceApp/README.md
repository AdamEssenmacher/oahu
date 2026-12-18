# Oahu reference app

[Run on Android](#run-on-android) or [run on iOS](#run-the-example). Both hosts reference the same [contracts](Contracts/Contracts.csproj) and [shared application](Shared/Shared.csproj). The [Compose gallery](Android/Screens/src/main/kotlin/GalleryViewModelScreen.kt) includes [Counter](Guides/counter.md), [View cancellation](Guides/cancellation.md), [Text editing](Guides/editing.md), [Password form](Guides/password.md), [Dependent controls](Guides/controls.md) and [Digest settings](Guides/adapters.md). On Android, open **Projects** for the [task inbox](Guides/refresh.md) and the current project’s [task list](Guides/collections.md). Change [workspaces](Guides/workspaces.md) in Projects or in **Explore → Workspace drawer**. Add tasks, search, filter, reorder, delete and undo. Star a task to see it in **Favorites**. Open a task to [edit its title and duration or rename it in place](Guides/sheets.md). Choose [Schedule](Guides/schedule.md) to edit the appointment, due date and daily reminder. [Open a task link](Guides/links.md) while editing to try guarded navigation.

[How do I share an application between SwiftUI and Compose?](Guides/architecture.md) Start with Projects → Agenda. Follow a change from a native control to shared scheduling rules, storage and desktop tests. The planner saves changes locally. Examples that use the original tasks assume a new installation.

[How do I show my first screen?](Guides/counter.md) Start with a counter whose value lives in C# and whose buttons and label use SwiftUI or Compose.

[How do I put Oahu screens in tabs?](Guides/tabs.md) Share one task across two navigation stacks while preserving each tab's history.

[How do I settle typed text?](Guides/editing.md) Accept, transform and refuse proposals in title, multiline and search fields.

[How do I validate two secure fields?](Guides/password.md) Derive submit availability from two editables and keep focus and visibility native.

[How do I add a flyout or sidebar?](Guides/workspaces.md) Use a menu in compact windows, a sidebar in wide windows and a custom drawer in Explore.

[How do I schedule a task?](Guides/schedule.md) Bind optional dates, clock times and elapsed durations across a daylight-saving change.

[How do I guard a draft in a sheet?](Guides/sheets.md) Compare a managed editor with a local filter sheet.

[How do I bind dependent controls?](Guides/controls.md) Refuse a toggle, round slider edits and reset a form from C#.

[How do I search and reorder a list?](Guides/collections.md) Share keyed rows with a favorites grid, drag to reorder, delete a selection and undo the deletion.

[How do I stop work when a view disappears?](Guides/cancellation.md) Cancel one awaited call while another finishes on the same screen.

[How do I refresh, cancel and report errors?](Guides/refresh.md) Await a specific refresh, handle late replies and count successful events independently.

[How do I reuse an existing view model?](Guides/adapters.md) Bind .NET properties, command availability and a replaceable observable collection to a settings form.

[How do I open a task from a link?](Guides/links.md) Open a workspace by key, guard a dirty edit and handle a missing task.

[How do I combine these pieces?](Guides/journey.md) Schedule a task, recover from a failed save, edit it from Favorites and delete it from Projects.

## Run the example

Use an Apple silicon Mac with the .NET 11 SDK, its iOS workload and the matching Xcode and simulator runtime. From the repository root, run

```sh
bash tests/ios/ReferenceApp/check.sh
```

This packs three local NuGet packages, builds an independent copy of the sample, publishes an unsigned Native AOT device build and runs the UI tests on a temporary simulator. The first line names the workspace containing the editable copy under `app/`. The script removes its simulator on exit and keeps the copy for you.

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

Install the .NET 11 SDK with the Android workload, JDK 21 and the Android SDK with API 37 and platform tools. Set `JAVA_HOME` and `ANDROID_HOME` and put `adb` on your path. Start an arm64 or x86_64 emulator running API 28 or later. From the repository root, substitute its serial from `adb devices`.

```sh
bash tests/android/ReferenceApp/run.sh emulator-5554
```

The script packs the three Oahu packages and builds an isolated copy with its own NuGet cache. It checks the restored archives against the feed, replaces the sample APK on that emulator and opens Explore. To reuse a candidate feed, append the feed directory and version to the command. The first output line gives the workspace. Open `app/Android` there to inspect the Gradle project and generated Kotlin.

Open **Counter** and increment 41 to 42. Press Android Back, reopen Counter and check that 42 survived. Reset returns to 41. Each of these checks restarts the installed sample.

| Interaction | Command |
| --- | --- |
| Counter and navigation | `python3 tests/android/ReferenceApp/check_counter.py emulator-5554` |
| View cancellation and cleanup | `python3 tests/android/ReferenceApp/check_cancellation.py emulator-5554` |
| Text settlement, saving and search | `python3 tests/android/ReferenceApp/check_editing.py emulator-5554` |
| Password confirmation with disposable input | `python3 tests/android/ReferenceApp/check_password.py emulator-5554` |
| Alert permission, delivery and volume | `python3 tests/android/ReferenceApp/check_controls.py emulator-5554` |
| Digest settings and device replacement | `python3 tests/android/ReferenceApp/check_digest.py emulator-5554` |
| [Complete planner journey](Guides/journey.md) in one launch | `python3 tests/android/ReferenceApp/check_planner_journey.py emulator-5554` |
| Task detail and gallery favorite state | `python3 tests/android/ReferenceApp/check_favorites.py emulator-5554` |
| New task drafts, filters and swipe deletion | `python3 tests/android/ReferenceApp/check_task_creation.py emulator-5554` |
| Keyed moves, multiple selection and undo | `python3 tests/android/ReferenceApp/check_task_list.py emulator-5554` |
| Workspace drafts and duplicate task titles | `python3 tests/android/ReferenceApp/check_task_identity.py emulator-5554` |
| Task editing, dismissal and retry | `python3 tests/android/ReferenceApp/check_task_editor.py emulator-5554` |
| Task scheduling and temporal controls | `python3 tests/android/ReferenceApp/check_task_schedule.py emulator-5554` |
| Inline rename and guarded navigation | `python3 tests/android/ReferenceApp/check_task_rename.py emulator-5554` |
| Cold and warm task links, Back and missing tasks | `python3 tests/android/ReferenceApp/check_task_links.py emulator-5554` |
| Deferred task links during editing and saving | `python3 tests/android/ReferenceApp/check_task_deferred.py emulator-5554` |
| Agenda completion and relaunch | `python3 tests/android/ReferenceApp/check_agenda.py emulator-5554` |
| Inbox refresh, import, cancellation and tab history | `python3 tests/android/ReferenceApp/check_inbox.py emulator-5554` |
| Workspace menu, drawer and favorites | `python3 tests/android/ReferenceApp/check_workspaces.py emulator-5554` |
| [Rotation, backgrounding and activity replacement](Guides/workspaces.md#rotate-and-resume-a-live-workspace) | `python3 tests/android/ReferenceApp/check_adaptive.py emulator-5554` |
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

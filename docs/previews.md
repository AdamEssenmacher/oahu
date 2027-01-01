# Previews

A preview shows a native screen with a view model in a chosen state, without running the app. You write the state once in C#, as a **preview fixture**. The app's build runs each fixture, captures what its screen would first receive, and generates a [catalog](architecture.md#preview-catalogs) of the captures for SwiftUI, Compose and Qt Quick. A native preview builds its model from a catalog, so it shows the captured values without running .NET, and its actions do not run the view model.

The first part of this page says how to add and write previews. The [reference](#reference) at its end says how the capture and the build work. The reference app has previews to run first: [Try the native previews](../samples/ReferenceApp/README.md#try-the-native-previews).

On the `gnome` branch, the [Alerts preview](../tests/gtk/README.md#preview-alerts-on-gnome)
uses the same fixture in a standalone GTK 4 viewer. A Debug build generates a
Vala catalog and compiles it with the native screen. The viewer can run without .NET.

## Add a preview

1. **Reference a preview project from the app.** Keep the fixtures in a project of their own, a `net11.0` library that references `AdamE.Oahu.Testing` and the app's contracts. Reference it from the app's project, marked as its preview project:

    ```xml
    <ItemGroup>
      <ProjectReference Include="../App.Previews/App.Previews.csproj" OahuPreview="true" ReferenceOutputAssembly="false" />
    </ItemGroup>
    ```

    Write `ReferenceOutputAssembly="false"` in the project file. A preview reference without it is a build error, `OAHU261`, that gives the line to write. The project is restored and built with the app, and [nothing of it is the app's](#in-an-apps-build).

2. **Write a fixture.** A fixture is a public static method marked `[OahuPreview]`. It makes a view model, brings it to the state to show, and returns it typed as its contract interface:

    ```csharp
    [OahuPreview("tasks-seeded", Title = "Two tasks")]
    public static ITasksViewModel Seeded()
    {
        var model = new TasksViewModel();
        model.Tasks.Reconcile([new TaskRow("a", "Write"), new TaskRow("b", "Test")]);
        return model;
    }
    ```

3. **Build the app.** Each build of the app that generates native code, as an iOS, Android or Qt build does, captures the fixtures and writes their catalogs.

4. **Name the fixture in a native preview.** In SwiftUI, the fixture `Seeded` above is the case `seeded` of the catalog `TasksViewModelPreviews`:

    ```swift
    #if DEBUG
    #Preview("Two tasks") {
        TasksViewModelScreen(model: TasksViewModelPreviews.seeded.model())
    }
    #endif
    ```

    In Compose it is the entry `Seeded`, in a file under the module's `src/debug/kotlin`:

    ```kotlin
    @Preview(name = "Two tasks")
    @Composable
    private fun TasksViewModelSeeded() {
        val model = remember { TasksViewModelPreviews.Seeded.model() }
        TasksViewModelScreen(model)
    }
    ```

    In Qt Quick, include the generated header in the native preview executable. The
    [Alerts example](../tests/qt/README.md#preview-the-alerts-screen) opens the same
    QML component as the app.

    ```cpp
    #include "TasksViewModelPreviews.h"

    auto model = OahuGenerated::TasksViewModelPreviews::seeded.model();
    ```

    Keep the model alive for the window's lifetime. Keep the Swift `#if DEBUG` and the Kotlin debug source folder. [Keep preview code out of Release builds](#keep-preview-code-out-of-release-builds) says why.

## Write a fixture

A fixture drives the real view model, so its preview shows a state the app can reach. It is a public static method marked `[OahuPreview]`, in a `net11.0` library that references `AdamE.Oahu.Testing`. Neither the method nor the type that declares it is generic. It returns a view model typed as its contract interface, or a [fixed model](#set-values-by-hand) of it.

- **ID.** The attribute's argument is the preview's ID. Without one, the ID is the contract's [native name](contract-model.md#native-names), a dot and the method's name, such as `TasksViewModel.Seeded`. IDs are unique in an assembly, compared ordinally. The native code generator compares the IDs of an app's Swift preview catalogs as Swift compares strings, by canonical equivalence. It refuses two that are one Swift string, such as `"\u00E9"` and `"e\u0301"`. With invariant globalization that comparison is ordinal only. Kotlin and Qt compare IDs ordinally.
- **Title.** `Title` is what a gallery shows. Without one, it is the method's name with each underscore as a space, so `Nothing_yet` is `Nothing yet`.
- **Parameters.** A fixture takes no parameter, one `OahuTestLoop`, one `OahuScope`, or one of each in either order.
    - Without the loop, the fixture is called inside a run of a new [test loop](loop.md#testing-a-view-model). So code after an `await` in the view model, its constructor included, resumes on the loop.
    - With the loop, the fixture is called as a test body is, outside a run, and can call `Run`, `RunAsNativeCall` and `Mount` itself.
    - The scope is for a view model that [composes child screens](#preview-a-screen-that-has-child-screens).
- **The same each time.** Fix the clock, the IDs and the random values a fixture uses, so that every capture of it is the same. The culture and the time zone are the caller's to fix, and [In an app's build](#in-an-apps-build) says what a build runs with.

## Set values by hand

Where the state is better written by hand, as for a text longer than the app's data has, or a state that is hard to reach, the fixture returns a **fixed model**. `OahuPreviews.Fixed<TContract>` makes an implementation of the contract that holds the values it is given, with no view model behind it.

```csharp
[OahuPreview(Title = "A long note")]
public static ITasksViewModel Long_note() => OahuPreviews.Fixed<ITasksViewModel>(values => values
    .Set(model => model.Note, "Due today, and again tomorrow, and every day after that until it is done")
    .Set(model => model.Draft, "")
    .Rows(model => model.Tasks, [new TaskRow("a", "Write"), new TaskRow("b", "Test")]));
```

- **Values.** `Set` gives a state or an editable its value, and `Rows` gives a keyed list its rows. Each selects its stream from the model, as `Received` of a [screen in a test](loop.md#a-screen-in-a-test) does, and each stream is given once. The values are given inside the closure: once `Fixed` has returned the model, `Set` and `Rows` throw.
- **Defaults.** A state or an editable whose value is nullable is null unless it is given, one whose value is a list is empty, and a keyed list has no rows. Those are the values that a generated Swift model's `preview` takes with a default. Every other state and editable must be given: `Fixed` throws an `InvalidOperationException` that names each one that was not, which in an app's build is the fixture's `OAHU260`.
- **Nothing runs.** An editable accepts each edit as proposed, events never occur, a method does nothing, and a method that returns a `Task` returns one already complete. So a value is what the fixture gave, whatever the view model would have made of it: where the view model rounds a volume of 73 to 75, a fixed model given 73 has 73. Nothing checks that the values agree with each other, or that the app can reach them.
- **What it refuses.** Each of these throws an `ArgumentException` as it is given: null for a value that is not nullable, a value that is not of the stream's type, a stream given twice, a selector that returns something other than a stream of the model, and rows that a [keyed list](contracts.md#rows-and-keys) refuses. A null inside a value, where its type has none, is refused by the exporter as the capture writes it, as a view model's is.
- **As any view model.** The model's streams are Oahu's own sources, so it is exported and captured as a view model is, and the capture and the catalogs are the same. A test can open one too, with `Open<TContract>`.
- **No loop of its own.** `Fixed` needs no loop, and takes neither the fixture's loop nor its scope. Each source is made with its value and not changed, so the model is bound to no loop until a screen subscribes to it, as a view model just made is. A value is held as it was given, a negative zero with its sign. From the first subscription on, the model is that loop's, as a view model is, so a fixture makes its own model each time it is called.
- **On a JIT only.** `Fixed` makes the model by reflection, as `Capture` finds fixtures, so it runs on a JIT and not in an app.

## Preview a screen that has child screens

A view model that [composes child screens](child-screens.md) takes an `OahuScope`, and its fixture takes one to give it. This one is of the [shelf that opens a book](loop.md#testing-a-view-model) as a child screen:

```csharp
[OahuPreview]
public static IShelfViewModel A_book_open(OahuTestLoop loop, OahuScope scope)
{
    var shelf = new Shelf(scope, book => loop.Mount<IBookViewModel>(book));
    loop.RunAsNativeCall(() => shelf.Open(new Book("Emma")));
    return shelf;
}
```

- **The fixture owns nothing.** The capture builds the view model as a host does: the view model belongs to the scope, and the preview's screen owns the scope and closes it. The fixture creates no `OahuScopeOwner` and disposes nothing.
- **A child's place draws nothing.** The fixture does not fix the mount IDs that `OahuTestLoop.Mount` issues. In a capture, each fixture's test loop issues them from one fixed start, above where the Swift and Kotlin mount registries issue theirs. So they name no screen of the app, and a child's place draws nothing in a preview.

## Keep preview code out of Release builds

Keep every reference to a catalog in code that only builds for previews. For configurations other than `Debug`, the build skips the Qt preview target and selects the Swift package's Release configuration and the Gradle module's release variant.

- **In Qt,** in the standalone executable declared with `oahu_add_preview(preview.cpp)`. The Qt build enables this target for Debug with captures. It links the app's native library. Only the executable compiles the catalog.
- **In Swift,** inside `#if DEBUG`.
- **In Kotlin,** in the Gradle module's source folder that holds the Kotlin previews folder, `src/debug/kotlin` unless `OahuKotlinPreviewsFolder` names another.

Only the Qt preview target defines `OAHU_QT_PREVIEWS`, so references to a catalog in the live library fail even in Debug. In Swift and Kotlin, references outside the gate compile in Debug and fail in Release. The Swift and Kotlin gates follow the configuration. See [Builds without captures](#builds-without-captures) if the app also builds with captures turned off.

## When a fixture fails

In an app's build, a fixture that fails is a build error, `OAHU260`, that names it by its type and method and its ID, and the build stops before the generator. A failed or ended capture leaves no capture, staged or whole, so the next build captures again.

A fixture fails when:

- it is not of the shape that [Write a fixture](#write-a-fixture) gives;
- its attributes or its signature cannot be read, as when an attribute's or its return type's assembly is missing;
- its ID is empty or another fixture's;
- its contract has no registration or several, or they cannot be read, or the signature recorded cannot be read;
- it returns null;
- it or its screen throws;
- its exporter's hash is not the signature's;
- a state, editable or keyed list sends no value when subscribed;
- a keyed list's replay is not a clear followed by an insert of each row at the end, each with a key of its own, as a [screen in a test](loop.md#a-screen-in-a-test) checks it;
- the loop faults;
- the loop reports a [failure](loop.md#failures-in-a-test) that nothing took.

Every fixture that fails is reported, not only the first, and a fixture whose ID is known is checked against the others' whatever else is wrong with it. `OahuPreviews.Capture` throws an `InvalidOperationException` with a line for each, which names it by its type and method and its ID when known, and gives every reason. What was thrown is kept as the inner exception. `Capture` then writes nothing.

## Reference

### How a fixture is captured

`OahuPreviews.Capture(Assembly fixtures, Stream output)` runs each fixture of the assembly, in ordinal order of their IDs, on the calling thread. That thread must have no loop: if it has one, `Capture` throws before any fixture runs. `Capture` finds fixtures and creates exporters by reflection, so it runs on a JIT, as tests do, and not in an app.

For each fixture, the capture:

1. creates a new test loop, calls the fixture, and runs the posted work;
2. creates the exporter registered for the method's return type, as `OahuExporter.Create` finds it;
3. opens the exporter as a screen whose stand-in native side subscribes every stream once in order during screen creation, before the loop delivers any queued updates.
4. keeps the message each state, editable and keyed list replays when subscribed, and leaves out an event stream, which replays nothing;
5. closes the screen and disposes the view model if it is `IDisposable`, each inside a run of the test loop, so code after an `await` in them resumes on the loop;
6. ends the test loop.

Work still posted and a task still running at the end are allowed.

The streams' numbers and kinds are those of the [canonical signature](contract-model.md#the-canonical-signature) the contract's registration records, read with the contract model's own reader.

For a fixture that takes an `OahuScope`, the capture creates an `OahuScopeOwner`, calls the fixture inside the owner's `Build`, and gives the owner to the screen as its owned resource. The screen's close then closes the scope last: the scope disposes the view model first, if it is `IDisposable`, and then each resource it holds, newest first, a child's mount among them. The capture disposes nothing itself. If the fixture throws or returns null, or the capture fails before the screen exists, the capture closes the scope. A resource that throws as the scope closes with the screen fails the fixture, as a [failure](loop.md#failures-in-a-test) the loop reports.

### The capture file

The capture is UTF-8 JSON, with a line feed at its end. Each stream's value is the replayed message's bytes in base64, in the [wire format](wire-format.md). Here stream 3 is a keyed list of two rows:

```json
{"version":1,"previews":[{"id":"tasks-seeded","title":"Two tasks","name":"Seeded","source":"App.Previews.TasksPreviews.Seeded","contract":{"name":"App.ITasksViewModel","assembly":"App.Contracts","hash":"0123456789abcdef"},"streams":[{"number":3,"value":"AwQAAAFhBVdyaXRlAAEBYgRUZXN0"}]}]}
```

The contract is named by its full metadata name and its assembly's name, with its [hash](contract-model.md#the-contract-hash) in 16 hexadecimal digits, so that what reads the capture can tell it was made from another version of the contract.

### In an app's build

The preview project is restored and built with the app, and nothing of it is the app's. It is no reference of the app's compiler. None of its assemblies, `AdamE.Oahu.Testing` among them, and none of its content files is in the app's output, publish folder or package. It builds without the app's runtime identifier and self-contained settings.

`ReferenceOutputAssembly="false"` is written in the project file so that the app's restore brings none of the preview project's packages into the app. That holds even for the app's first restore, before the build package's targets are there.

Each build of the app that generates native code, as an iOS, Android or Qt build does, captures the fixtures of each preview project before the generator runs, and the generator writes their catalogs:

- **The Swift ones** go in the Swift folder, inside `#if DEBUG`.
- **The Qt ones** are headers beside the generated model headers, inside `#ifdef OAHU_QT_PREVIEWS`.
- **The Kotlin ones** go in the Gradle module's `src/debug/kotlin/generated`, which only its debug variant compiles, or in the folder `OahuKotlinPreviewsFolder` names.

Debug and Release builds write the same files. The capture is `oahu/previews/<assembly>.json` in the app's intermediate folder.

The capture runs in a process of its own, with the preview project's dependencies, so a fixture loads what its project references, at its versions. It runs with the invariant culture, and with the time zone UTC on macOS and Linux; on Windows the time zone is the machine's. A capture that takes longer than `OahuPreviewTimeout` milliseconds, five minutes unless set, is ended. Its process ends once the capture is written or has failed, even when a fixture left a thread running.

### When a build captures again

A build captures again only in one of these cases:

- **A file of the preview project's output folder is newer than the capture.** So a change to a library the fixtures use, or to a data file copied there, is seen.
- **A file of that folder is added, removed or replaced by an older one.** The build records each file's path and modification time, so a file added with a time older than the capture is seen too.
- **The preview project's assembly is at another path,** as when the reference changes to another project of the same assembly name.
- **The build package's runner, or the runtime settings file beside it, is newer than the capture.** So a new version of the runner is seen.

### Builds without captures

`OahuPreviews` set to `false` turns captures off, and the preview project is not built, though the app's restore still restores it. A design-time build captures nothing.

A build without captures, so turned off or once the app has no preview reference, deletes the catalogs the generator wrote, in the Swift and Qt output folders and in the Kotlin previews folder. The Qt build also retires the preview executable. An app that never had previews gets no Kotlin previews folder.

The catalogs stay deleted until a build of the app runs the generator with captures, whether it captured again or uses the captures an earlier build kept. Each configuration's captures are in a folder of its own. So after a Release build with `OahuPreviews` set to `false`, the next Debug build writes the catalogs again from Debug's captures, even when it captures nothing.

Until then, the Swift and Kotlin examples in [Add a preview](#add-a-preview) fail to compile whenever their [gate](#keep-preview-code-out-of-release-builds) is open. That is a Debug build of the app without captures, and Xcode's and Android Studio's own builds of the Swift package and the Gradle module, which do not run the generator. The build gives the Swift package and the Gradle module no condition or source folder that follows captures. So an app that builds with captures off must leave the code that names a catalog out of every compile some other way, as long as the catalogs are gone.

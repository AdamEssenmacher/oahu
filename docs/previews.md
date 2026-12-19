# Previews

A preview shows a native screen with a view model in a chosen state, without running the app. The state comes from a preview fixture, written in C#, and Oahu captures what the screen would first receive from it. This page describes fixtures, the capture, how an app's build captures its fixtures and generates a [catalog](architecture.md#preview-catalogs) of them for SwiftUI and for Compose, and how a native preview uses a catalog.

## Preview fixtures

A preview fixture is a public static method marked `[OahuPreview]`, in a `net11.0` library that references `AdamE.Oahu.Testing`. It returns a view model typed as its contract interface, or a [fixed model](#fixed-values) of it:

```csharp
[OahuPreview("tasks-seeded", Title = "Two tasks")]
public static ITasksViewModel Seeded()
{
    var model = new TasksViewModel();
    model.Tasks.Reconcile([new TaskRow("a", "Write"), new TaskRow("b", "Test")]);
    return model;
}
```

- **ID.** The attribute's argument is the preview's ID. Without one, the ID is the contract's [native name](contract-model.md#native-names), a dot and the method's name, such as `TasksViewModel.Seeded`. IDs are unique in an assembly, compared ordinally. The native code generator compares the IDs of an app's Swift preview catalogs as Swift compares strings, by canonical equivalence, and refuses two that are one Swift string, such as `"\u00E9"` and `"e\u0301"`; with invariant globalization the comparison is ordinal only. Kotlin's catalogs compare IDs ordinally.
- **Title.** `Title` is what a gallery shows. Without one, it is the method's name with each underscore as a space, so `Nothing_yet` is `Nothing yet`.
- **Parameters.** A fixture takes no parameter, one `OahuTestLoop`, one `OahuScope`, or one of each in either order. Without the loop, it is called inside a run of a new [test loop](loop.md#testing-a-view-model), so code after an `await` in the view model, its constructor included, resumes on the loop. With the loop, it is called as a test body is, outside a run, and can call `Run`, `RunAsNativeCall` and `Mount` itself.
- **A scope.** A view model that [composes child screens](child-screens.md) takes an `OahuScope`, and its fixture takes one to give it. The capture then builds the view model as a host does: the view model belongs to the scope, and the preview's screen owns the scope and closes it. The fixture creates no `OahuScopeOwner` and disposes nothing. This one is of the [shelf that opens a book](loop.md#testing-a-view-model) as a child screen:

    ```csharp
    [OahuPreview]
    public static IShelfViewModel A_book_open(OahuTestLoop loop, OahuScope scope)
    {
        var shelf = new Shelf(scope, book => loop.Mount<IBookViewModel>(book));
        loop.RunAsNativeCall(() => shelf.Open(new Book("Emma")));
        return shelf;
    }
    ```

- **The same each time.** A fixture fixes its own clock, IDs and random values, so that every capture of it is the same. The culture and the time zone are the caller's to fix. The mount IDs that `OahuTestLoop.Mount` issues are fixed for it: in a capture, each fixture's test loop issues them from one fixed start, above where the Swift and Kotlin mount registries issue theirs, so they name no screen of the app and a child's place draws nothing in a preview.

## Fixed values

A fixture drives the real view model, so its preview shows a state the app can reach. Where the state is better written by hand, as for a text longer than the app's data has, or a state that is hard to reach, the fixture returns a **fixed model**: `OahuPreviews.Fixed<TContract>` makes an implementation of the contract that holds the values it is given, with no view model behind it.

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
- **What it refuses.** Null for a value that is not nullable, a value that is not of the stream's type, a stream given twice, a selector that returns something other than a stream of the model, and rows that a [keyed list](contracts.md#rows-and-keys) refuses, each throw an `ArgumentException` as they are given. A null inside a value, where its type has none, is refused by the exporter as the capture writes it, as a view model's is.
- **As any view model.** The model's streams are Oahu's own sources, so it is exported and captured as a view model is, and the capture and the catalogs are the same. A test can open one too, with `Open<TContract>`. `Fixed` needs no loop, and takes neither the fixture's loop nor its scope: each source is made with its value and not changed, so the model is bound to no loop until a screen subscribes to it, as a view model just made is, and a value is held as it was given, a negative zero with its sign. From then on it is that loop's, as a view model is, so a fixture makes its own model each time it is called. It makes the model by reflection, as `Capture` finds fixtures, so it runs on a JIT and not in an app.

## Capture

`OahuPreviews.Capture(Assembly fixtures, Stream output)` runs each fixture of the assembly, in ordinal order of their IDs, on the calling thread, which must have no loop: if it has one, `Capture` throws before any fixture runs. For each, it creates a new test loop and calls the fixture, then runs the posted work. It creates the exporter registered for the method's return type, as `OahuExporter.Create` finds it, and opens it as a screen whose stand-in native side subscribes every stream once, each in a native call of its own. It keeps the message each state, editable and keyed list replays when subscribed. An event stream replays nothing and is left out. Then it closes the screen and disposes the view model if it is `IDisposable`, each inside a run of the test loop, so code after an `await` in them resumes on the loop, and ends the test loop. Work still posted and a task still running at the end are allowed.

For a fixture that takes an `OahuScope`, the capture creates an `OahuScopeOwner`, calls the fixture inside the owner's `Build`, and gives the owner to the screen as its owned resource. The screen's close then closes the scope last: the scope disposes the view model first, if it is `IDisposable`, and then each resource it holds, newest first, a child's mount among them. The capture disposes nothing itself. If the fixture throws or returns null, or the capture fails before the screen exists, the capture closes the scope. A resource that throws as the scope closes with the screen fails the fixture, as a [failure](loop.md#failures-in-a-test) the loop reports.

The streams' numbers and kinds are those of the [canonical signature](contract-model.md#the-canonical-signature) the contract's registration records, read with the contract model's own reader.

A fixture fails when it is not of the shape above, when its attributes or its signature cannot be read, as when an attribute's or its return type's assembly is missing, when its ID is empty or another fixture's, when its contract has no registration or several, or they cannot be read, or the signature recorded cannot be read, when it returns null, when it or its screen throws, when its exporter's hash is not the signature's, when a state, editable or keyed list sends no value when subscribed, when a keyed list's replay is not a clear followed by an insert of each row at the end, each with a key of its own, as a [screen in a test](loop.md#a-screen-in-a-test) checks it, when the loop faults, or when the loop reports a [failure](loop.md#failures-in-a-test) that nothing took. Every fixture that fails is reported, not only the first, and a fixture whose ID is known is checked against the others' whatever else is wrong with it: `Capture` throws an `InvalidOperationException` with a line for each, which names it by its type and method and its ID when known, and gives every reason. What was thrown is kept as the inner exception. It then writes nothing.

The capture is UTF-8 JSON, with a line feed at its end. Each stream's value is the replayed message's bytes in base64, in the [wire format](wire-format.md). Here stream 3 is a keyed list of two rows:

```json
{"version":1,"previews":[{"id":"tasks-seeded","title":"Two tasks","name":"Seeded","source":"App.Previews.TasksPreviews.Seeded","contract":{"name":"App.ITasksViewModel","assembly":"App.Contracts","hash":"0123456789abcdef"},"streams":[{"number":3,"value":"AwQAAAFhBVdyaXRlAAEBYgRUZXN0"}]}]}
```

The contract is named by its full metadata name and its assembly's name, with its [hash](contract-model.md#the-contract-hash) in 16 hexadecimal digits, so that what reads the capture can tell it was made from another version of the contract. `Capture` finds fixtures and creates exporters by reflection, so it runs on a JIT, as tests do, and not in an app.

## In an app's build

An app keeps its fixtures in a project of their own, a `net11.0` library that references `AdamE.Oahu.Testing` and the app's contracts, and references it from the app's project, marked as its preview project:

```xml
<ItemGroup>
  <ProjectReference Include="../App.Previews/App.Previews.csproj" OahuPreview="true" ReferenceOutputAssembly="false" />
</ItemGroup>
```

`ReferenceOutputAssembly="false"` is written in the project file so that the app's restore, even its first, before the build package's targets are there, brings none of the preview project's packages into the app; a preview reference without it is a build error, `OAHU261`, that gives the line to write. The project is restored and built with the app, and nothing of it is the app's: it is no reference of the app's compiler, and none of its assemblies, `AdamE.Oahu.Testing` among them, and none of its content files is in the app's output, publish folder or package. It builds without the app's runtime identifier and self-contained settings.

Each build of the app that generates native code, as an iOS or Android build does, captures the fixtures of each preview project before the generator runs, and the generator writes their catalogs: the Swift ones in the Swift folder, inside `#if DEBUG`, and the Kotlin ones in the Gradle module's `src/debug/kotlin/generated`, which only its debug variant compiles, or in the folder `OahuKotlinPreviewsFolder` names. Debug and Release builds write the same files. The capture is `oahu/previews/<assembly>.json` in the app's intermediate folder.

A build captures again only when a file in the preview project's output folder is newer than the capture, so a change to a library the fixtures use or to a data file copied there is seen, as is a new version of the build package's runner; or when a file of that folder is removed or replaced by an older one; or when the preview project's assembly is at another path, as when the reference changes to another project of the same assembly name. The capture runs in a process of its own, with the preview project's dependencies, so a fixture loads what its project references, at its versions. It runs with the invariant culture, and with the time zone UTC on macOS and Linux; on Windows the time zone is the machine's. A capture that takes longer than `OahuPreviewTimeout` milliseconds, five minutes unless set, is ended. Its process ends once the capture is written or has failed, even when a fixture left a thread running.

A fixture that fails is a build error, `OAHU260`, that names it by its type and method and its ID, and the build stops before the generator. A failed or ended capture leaves no capture, staged or whole, so the next build captures again.

`OahuPreviews` set to `false` turns captures off, and the preview project is not built, though the app's restore still restores it. A build without captures, so turned off or once the app has no preview reference, deletes the catalogs the generator wrote, in the Swift folder and in the Kotlin previews folder. An app that never had previews gets no Kotlin previews folder. A design-time build captures nothing.

## Using a catalog

A build of the app in any configuration other than `Debug` builds the Swift package's Release configuration and the Gradle module's release variant, and with the default Kotlin previews folder it compiles no catalog. So code that names a catalog must sit behind the catalog's gate: in Swift inside `#if DEBUG`, and in Kotlin in the Gradle module's source folder that holds the Kotlin previews folder, `src/debug/kotlin` unless `OahuKotlinPreviewsFolder` names another. Outside the gate, it compiles in a Debug build and fails a Release build.

In SwiftUI, the fixture `Seeded` above is the case `seeded` of the catalog `TasksViewModelPreviews`:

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

The gate follows the configuration, not captures. A build without captures, as with `OahuPreviews` set to `false` or once the app has no preview reference, deletes the catalogs, as above. They stay deleted until a build of the app runs the generator with captures, whether it captured again or uses the captures an earlier build kept. Each configuration's captures are in a folder of its own, so after a Release build with `OahuPreviews` set to `false`, the next Debug build writes the catalogs again from Debug's captures, even when it captures nothing. Until then, every compile of the code behind the gate fails to build both examples: a Debug build of the app without captures, and Xcode's and Android Studio's own builds of the Swift package and the Gradle module, which do not run the generator. The build gives the Swift package and the Gradle module no condition or source folder that follows captures, so an app that builds with captures off must leave the code that names a catalog out of every compile some other way, as long as the catalogs are gone.

# Previews

A preview shows a native screen with a view model in a chosen state, without running the app. The state comes from a preview fixture, written in C#, and Oahu captures what the screen would first receive from it. This page describes fixtures and the capture. The native code generator's `--previews` option generates Swift and Kotlin preview catalogs from a capture, as [Preview catalogs](architecture.md#preview-catalogs) describes.

## Preview fixtures

A preview fixture is a public static method marked `[OahuPreview]`, in a `net11.0` library that references `AdamE.Oahu.Testing`. It returns a view model typed as its contract interface:

```csharp
[OahuPreview("tasks-seeded", Title = "Two tasks")]
public static ITasksViewModel Seeded()
{
    var model = new TasksViewModel();
    model.Tasks.Reconcile([new TaskRow("a", "Write"), new TaskRow("b", "Test")]);
    return model;
}
```

- **ID.** The attribute's argument is the preview's ID. Without one, the ID is the contract's [native name](contract-model.md#native-names), a dot and the method's name, such as `TasksViewModel.Seeded`. IDs are unique in an assembly, compared ordinally. The native code generator compares the IDs of an app's Swift preview catalogs as Swift compares strings, by canonical equivalence, and refuses two that are one Swift string, such as `"\u00E9"` and `"e\u0301"`; with invariant globalization, or for an ID .NET cannot normalize, as one with a noncharacter, the comparison is ordinal only. Kotlin's catalogs compare IDs ordinally.
- **Title.** `Title` is what a gallery shows. Without one, it is the method's name with each underscore as a space, so `Nothing_yet` is `Nothing yet`.
- **Parameters.** A fixture takes no parameter, or one `OahuTestLoop`. Without one, it is called inside a run of a new [test loop](loop.md#testing-a-view-model), so code after an `await` in the view model, its constructor included, resumes on the loop. With the loop, it is called as a test body is, outside a run, and can call `Run`, `RunAsNativeCall` and `Mount` itself.
- **The same each time.** A fixture fixes its own clock, IDs and random values, so that every capture of it is the same. The culture and the time zone are the caller's to fix. The mount IDs that `OahuTestLoop.Mount` issues are fixed for it: in a capture, each fixture's test loop issues them from one fixed start, above where the Swift and Kotlin mount registries issue theirs, so they name no screen of the app and a child's place draws nothing in a preview.

## Capture

`OahuPreviews.Capture(Assembly fixtures, Stream output)` runs each fixture of the assembly, in ordinal order of their IDs, on the calling thread, which must have no loop: if it has one, `Capture` throws before any fixture runs. For each, it creates a new test loop and calls the fixture, then runs the posted work. It creates the exporter registered for the method's return type, as `OahuExporter.Create` finds it, and opens it as a screen whose stand-in native side subscribes every stream once, each in a native call of its own. It keeps the message each state, editable and keyed list replays when subscribed. An event stream replays nothing and is left out. Then it closes the screen and disposes the view model if it is `IDisposable`, each inside a run of the test loop, so code after an `await` in them resumes on the loop, and ends the test loop. Work still posted and a task still running at the end are allowed.

The streams' numbers and kinds are those of the [canonical signature](contract-model.md#the-canonical-signature) the contract's registration records, read with the contract model's own reader.

A fixture fails when it is not of the shape above, when its attributes or its signature cannot be read, as when an attribute's or its return type's assembly is missing, when its ID is empty or another fixture's, when its contract has no registration or several, or they cannot be read, or the signature recorded cannot be read, when it returns null, when it or its screen throws, when its exporter's hash is not the signature's, when a state, editable or keyed list sends no value when subscribed, when the loop faults, or when the loop reports a [failure](loop.md#failures-in-a-test) that nothing took. Every fixture that fails is reported, not only the first, and a fixture whose ID is known is checked against the others' whatever else is wrong with it: `Capture` throws an `InvalidOperationException` with a line for each, which names it by its type and method and its ID when known, and gives every reason. What was thrown is kept as the inner exception. It then writes nothing.

The capture is UTF-8 JSON, with a line feed at its end. Each stream's value is the replayed message's bytes in base64, in the [wire format](wire-format.md). Here stream 3 is a keyed list of two rows:

```json
{"version":1,"previews":[{"id":"tasks-seeded","title":"Two tasks","name":"Seeded","source":"App.Previews.TasksPreviews.Seeded","contract":{"name":"App.ITasksViewModel","assembly":"App.Contracts","hash":"0123456789abcdef"},"streams":[{"number":3,"value":"AwQAAAFhBVdyaXRlAAEBYgRUZXN0"}]}]}
```

The contract is named by its full metadata name and its assembly's name, with its [hash](contract-model.md#the-contract-hash) in 16 hexadecimal digits, so that what reads the capture can tell it was made from another version of the contract. `Capture` finds fixtures and creates exporters by reflection, so it runs on a JIT, as tests do, and not in an app.

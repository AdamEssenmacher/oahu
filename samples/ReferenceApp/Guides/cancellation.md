# How do I stop work when a view disappears?

[Run on Android](../README.md#run-on-android) or [run on iOS](../README.md#run-the-example) and open **Explore → View cancellation**. The screen loads details. A smaller view on the same screen loads a preview. Both use simulated replies so you can choose when each call finishes.

1. Tap **Show preview**. Both loads say **Loading**.
2. Tap **Hide preview**. The preview changes to **Cleaning up**, details keeps loading and **Preview calls returned** stays at zero.
3. Tap **Finish details**. Details changes to **Loaded**, the preview changes to **Cancelled** and the count reaches one.
4. Tap **Show preview** again and then **Finish preview**. The preview shows **Coastal trail** and the count reaches two.

## Attach the await to the view that needs the result

[Loads.cs](../Contracts/Loads.cs) declares `Task LoadPreview(CancellationToken cancellation)`. Oahu generates an async Swift overload and supplies the token. [LoadsViewModelScreen.swift](../iOS/Screens/Sources/Screens/LoadsViewModelScreen.swift) puts this modifier on the conditional preview.

```swift
.task {
    await model.loadPreview()
    returns += 1
}
```

Hiding the preview removes that view. SwiftUI cancels its task and Oahu requests cancellation of that invocation on the main actor. C# observes the token in `WaitAsync(cancellation)`. The parent owns the counter and the details task, so both survive. [Gallery.cs](../Shared/Gallery.cs) keeps the mount alive throughout.

The example pauses preview cleanup until the details reply is released. This makes it easy to see that Swift still waits for the managed method to finish while the screen is open. Leaving the whole view also cancels the details task, which releases the pause in `finally`. In a real loader, pass the token to your I/O and finish any required cleanup before returning.

## Give the preview its own Compose effect

[LoadsViewModelScreen.kt](../Android/Screens/src/main/kotlin/LoadsViewModelScreen.kt) calls `model.awaitLoadDetails()` in a screen-level `LaunchedEffect(model)`. Put a second effect **inside** the conditional preview.

```kotlin
if (showingPreview) {
    LaunchedEffect(model) {
        try {
            model.awaitLoadPreview()
        } finally {
            returns++
        }
    }
    // Render the preview here.
}
```

Hiding the preview removes its effect from the composition. Compose cancels that coroutine and Oahu requests cancellation of its C# call. Keep the effect keyed to the model. Keying it to the load phase would restart the call when the phase changes to Loading.

While the mount stays open, the cancelled coroutine waits for C# cleanup and then throws `CancellationException`. The parent remembers the counter, so the `finally` block counts both cancellation and normal completion. Read `model.preview` to decide whether to show the result.

Try leaving with Android Back while the preview says **Cleaning up**. The details effect also leaves, releasing cleanup. Reopen the example. The gallery still owns the model, so the preview says **Cancelled**. The new visit starts loading details and counts from zero.

## Choose which work should stop

Await directly in `.task` or `LaunchedEffect` for work tied to that view. In Kotlin, use the generated `awaitLoadPreview()` here. The plain `loadPreview()` returns immediately and uses the screen’s token. Wrapping the call in a new `Task { … }` gives it an independent lifetime, as in the [save example](journey.md). A method without a token cannot observe cancellation through Oahu. Closing the mount ends outstanding waits and requests cancellation for all token-taking calls on that screen.

Cancellation is cooperative and can arrive after a result. Keep request identity checks when calls overlap. The [inbox](refresh.md) also shows how to support an explicit Cancel button.

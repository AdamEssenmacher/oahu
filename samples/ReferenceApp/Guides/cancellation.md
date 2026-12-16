# How do I stop work when a view disappears?

[Run the app](../README.md#run-the-example) and open **Explore → View cancellation**. The screen loads details. A smaller view on the same screen loads a preview. Both use simulated replies so you can choose when each call finishes.

1. Tap **Show preview**. Both loads say **Loading**.
2. Tap **Hide preview**. The preview changes to **Cleaning up**, details keeps loading and **Preview calls returned** stays at zero.
3. Tap **Finish details**. Details changes to **Loaded**, the preview changes to **Cancelled** and the count reaches one.
4. Tap **Show preview** again and then **Finish preview**. The new preview loads normally and the count reaches two.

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

## Choose which work should stop

Await directly in `.task` for work tied to that view. Wrapping the call in a new `Task { … }` gives it an independent lifetime, as in the [save example](journey.md). A method without a token cannot observe cancellation through Oahu. Closing the mount ends outstanding waits and requests cancellation for all token-taking calls on that screen.

Cancellation is cooperative and can arrive after a result. Keep request identity checks when calls overlap. The [inbox](refresh.md) also shows how to support an explicit Cancel button.

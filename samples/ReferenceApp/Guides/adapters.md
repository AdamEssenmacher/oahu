# How do I reuse an existing view model?

[Run on Android](../README.md#run-on-android) or [run on iOS](../README.md#run-the-example) and choose **Explore → Digest settings**. This example saves a frequency in memory. It never sends a digest.

1. Turn on **Daily digest**. The saved frequency still says weekly. **Save frequency** becomes available. Tap it and check that the saved frequency becomes daily and the button disables.
2. Tap **Apply preset** below the form. The gallery changes the same .NET object from outside the editor. The toggle switches off and Save becomes available again. Desktop and Work phone replace Personal phone and Tablet.
3. Tap **Update previous devices**. The Previous line shows Old phone, Tablet and Old watch. The current list should still show Desktop and Work phone.
4. Tap **Update current devices**. Work phone becomes New phone and New watch appears. The Previous line stays unchanged.

## Map the existing notifications

[DigestSettings.cs](../Shared/Digest/DigestSettings.cs) uses ordinary .NET interfaces. [DigestAdapter.cs](../Shared/Digest/DigestAdapter.cs) implements [the Oahu contract](../Contracts/DigestAdapter.cs) over that object. Create each adapter source once, as a property of the adapter. The original model owns the values.

| Existing member | Oahu adapter | Native form |
| --- | --- | --- |
| Writable `Daily` | `OahuEditable.FromProperty` | Bind the SwiftUI toggle to `$model.daily`. In Compose, read `model.daily` and assign the proposed value in `onValueChange`. The setter runs and the adapter reads back the accepted value. |
| Read-only `Summary` | `OahuState.FromProperty` | Display `model.summary`. Raise `PropertyChanged` for the computed property when saving. |
| `Save` command | `OahuState.FromCanExecute` | Disable the button when `model.canSave` is false. A separate method executes the command. |
| Replaceable `Devices` | `OahuKeyedList.FromCollection` | Map each device to a record with a stable key. Use `ForEach(model.devices)` in SwiftUI or `key(device.key)` in a Compose loop. |

The command here accepts a null parameter. The adapter checks `CanExecute(null)` again on `CanExecuteChanged`. Keep the guard inside the command too, so it can reject a stale tap. Raise notifications on the UI thread.

## Follow a replacement

Pass the owner, property name, getter and row mapping to `FromCollection`. Passing only the original collection would leave the form watching that instance after a preset replaces it.

Both phones have the key `phone`. The new phone is a different object in a different position. The adapter reconciles rows by key and follows notifications from the new objects. Renaming the previous phone tests item notifications. Adding a watch tests collection notifications.

[Gallery.cs](../Shared/Gallery.cs) mounts the adapter. The [SwiftUI form](../iOS/Screens/Sources/Screens/DigestViewModelScreen.swift) and [Compose form](../Android/Screens/src/main/kotlin/DigestViewModelScreen.kt) both take only the generated digest model. The [Compose gallery](../Android/Screens/src/main/kotlin/GalleryViewModelScreen.kt) places the demo actions below the mounted form. Read `model.devices` directly during composition so replacement and later changes are visible. Only the [gallery controls](../Shared/Gallery.Digest.cs) retain the previous collection so you can change it deliberately. You can omit those controls in your app.

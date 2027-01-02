# How do I show my first screen?

[Run on iOS](../README.md#run-the-example) or [run on Android](../README.md#run-on-android). Choose **Explore → Counter**. The first value is 41. Tap **Increment** for 42, then **Reset** for 41. Tap Reset again. The value stays at 41 because setting a state to its current value publishes no change.

## Give C# the count

The [contracts library](../Contracts/Contracts.csproj) references `AdamE.Oahu`. In [Counter.cs](../Contracts/Counter.cs), mark `ICounterViewModel` with `[OahuContract]`. Expose a read-only `IOahuState<int>` and two methods. [The implementation](../Shared/Examples/Counter.cs) keeps a private `StateSource<int>`. Only the implementation needs to know the initial value or how an increment works.

## Add the SwiftUI screen

The [iOS project](../iOS/ReferenceApp.csproj) references that library, `AdamE.Oahu.iOS` and `AdamE.Oahu.Build`. The `OahuSwiftPackage` property names the folder of [Screens](../iOS/Screens/Package.swift), relative to the project, and needs no platform condition. The build generates the managed exporter and the Swift model and provider. It also supplies the runtime frameworks used by the Swift package. Leave the generated sources to the build.

Write [CounterViewModelScreen.swift](../iOS/Screens/Sources/Screens/CounterViewModelScreen.swift) beside the generated directory. SwiftUI reads `model.count` in the view body. The button calls `model.increment()`. C# sets the new state, the generated model receives it and SwiftUI redraws the label. There is no second count to synchronize in Swift. The navigation title, spacing and button style belong to the native view.

## Host the iOS screen

Create the container on the main thread. The host initializes Oahu for you. For a single-screen app, create the root with `OahuScreens.CreateContainer<ICounterViewModel>(new Counter())`. Present its view controller as the window root, retain the container and dispose it when the scene disconnects.

The reference app hosts a gallery instead. [Gallery.cs](../Shared/Gallery.cs) mounts the same counter with `children.Mount<ICounterViewModel>`. The [Explore stack](../iOS/Screens/Sources/Screens/GalleryViewModelScreen.swift) places it with `OahuMountView(id: model.counterId)`. Navigate back and open Counter again. The count survives because the gallery still owns the mount. [See how the tabs work](tabs.md).

Try changing the initial value in the C# implementation and rebuilding. The first label and the reset value should change together. If the Swift model is missing, check the contracts project reference and the path from `OahuSwiftPackage` to the manifest.

For device publishing, the app enables Native AOT for Release on `ios-arm64`. Keep that property in the iOS project. Passing `-p:PublishAot=true` to the entire build can also target the portable contracts project and cause NETSDK1203.

## Host the Compose screen

The [Android project](../Android/ReferenceApp.csproj) references the same contracts. `OahuGradleModule` tells the build where to generate the Kotlin models and compile the [Screens module](../Android/Screens/build.gradle.kts). The screen package uses the app's namespace. Oahu reserves `com.adamessenmacher.oahu` and its subpackages for runtime and generated provider code.

[MainActivity.cs](../Android/MainActivity.cs) creates the gallery container and installs its view. [Explore](../Android/Screens/src/main/kotlin/GalleryViewModelScreen.kt) opens the counter with `OahuMount(model.counterId)`. [CounterViewModelScreen.kt](../Android/Screens/src/main/kotlin/CounterViewModelScreen.kt) reads `model.count` directly and passes `model::increment` and `model::reset` to the buttons. Compose observes changes to the generated model. The screen keeps no copy of the count.

Back removes the counter from composition. The gallery keeps its registration until the activity disposes the container, so reopening the counter within that activity shows the same count.

## Expose the count as one reading

SwiftUI groups the caption and number into one accessibility element. Its label stays Count and its value reads directly from the model. Compose merges the caption and number and marks the group as a polite live region. Keep Increment and Reset outside the group so each remains a separate action.

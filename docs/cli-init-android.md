# Integrate Compose in an existing Android application

Install the tool using the [CLI setup guide](cli.md#plan-adoption-in-an-existing-application). From your solution directory, use your runtime version and application name.

```sh
dotnet tool run oahu init --platform android --project Shop.Android --version "$OAHU_VERSION" --kotlin-package org.example.screens --dry-run
dotnet tool run oahu init --platform android --project Shop.Android --version "$OAHU_VERSION" --kotlin-package org.example.screens
dotnet tool run oahu generate --project Shop.Android
dotnet tool run oahu versions --project Shop.Android --align-android --dry-run
```

To accept a proposed increase to API 28, add `--raise-minimum` when applying. Use `--contracts`, `--shared` and `--previews` to select projects outside the naming convention.

The CLI reuses an existing OahuGradleModule or creates a separate Gradle build under OahuAndroid. Commit the wrapper, settings, catalog, build scripts and new screen sources. Choose a Kotlin package on the first run or keep the default derived from the project name. Changing the package later requires migrating your Kotlin sources. The CLI preserves the existing activity and Gradle scripts.

For IOrdersViewModel, add an OrdersViewModelScreen composable taking `model: OrdersViewModel` in the configured Kotlin package under OahuAndroid/Screens/src/main/kotlin. After reviewing the alignment plan you can apply it by omitting `--dry-run`. Build the .NET app before opening the new Gradle root in Android Studio.

Use a ComponentActivity to create a container with `OahuScreens.CreateContainer<IOrdersViewModel>(activity, model)`. Mount its View and dispose the container on teardown. See the [Android walkthrough](getting-started-android.md) for a working example.

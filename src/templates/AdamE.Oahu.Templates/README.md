# OAHU templates

Create an application with shared C# logic and native screens in SwiftUI and Jetpack Compose.

```sh
dotnet new oahu-app -n MyApp --platform ios android
cd MyApp
dotnet test --project MyApp.Tests
```

Select just `ios` or `android` for a single platform. See the generated README for build and launch instructions.
To add a platform later, run `dotnet new oahu-host -n MyApp --platform ios` from the solution directory. Implement the screens for the existing contracts before the first full build.

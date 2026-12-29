# Integrate SwiftUI in an existing iOS application

Use the [CLI setup guide](cli.md#plan-adoption-in-an-existing-application) to install the tool. Start from the app's solution directory. Substitute your OAHU runtime package version and project names.

```sh
dotnet tool run oahu init --project Shop.iOS --platform ios --version "$OAHU_VERSION" --dry-run
dotnet tool run oahu init --project Shop.iOS --platform ios --version "$OAHU_VERSION"
dotnet tool run oahu generate --project Shop.iOS
```

Add `--raise-minimum` to the apply command if you accept a proposed increase to iOS 17. Supply `--contracts`, `--shared` and `--previews` for projects outside the sibling naming convention.

The CLI reuses an existing OahuSwiftPackage or seeds Screens/Package.swift with the build package's runtime wrapper. It preserves your application delegate, scenes and screen sources. Commit the Swift package and its .gitignore. The build creates the local runtime wrapper. You can edit the package manifest after setup. Rerunning setup preserves edits and restores missing starter files.

For an IOrdersViewModel contract, implement OrdersViewModelScreen as a SwiftUI view accepting `let model: OrdersViewModel` in Screens/Sources/Screens. Keep it outside Generated. See the [iOS walkthrough](getting-started-ios.md) for screen code. Create the container using `OahuScreens.CreateContainer<IOrdersViewModel>(model)`, present its ViewController and keep the container alive until the screen is dismissed. Dispose it when finished.

Build the app after implementing screens. Use `dotnet tool run oahu preview list --project Shop.iOS` for available fixture IDs.

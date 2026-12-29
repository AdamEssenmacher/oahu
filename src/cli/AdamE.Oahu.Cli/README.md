# AdamE.Oahu.Cli

Install this optional .NET 11 tool using a local tool manifest. Use it only with trusted projects. Evaluation loads the project's SDK and imports. Generation builds the inputs and can run C# preview fixtures.

```sh
dotnet tool run oahu -- --help
dotnet tool run oahu init --platform ios --project MyApp.iOS --version "$OAHU_VERSION" --dry-run
dotnet tool run oahu doctor --platform android
dotnet tool run oahu versions
dotnet tool run oahu versions --check --json
dotnet tool run oahu versions --why androidx.compose.ui:ui
dotnet tool run oahu versions --align-android --dry-run
dotnet tool run oahu inspect --project MyApp.iOS --json
dotnet tool run oahu generate --project MyApp.iOS
dotnet tool run oahu generate --project MyApp.iOS --check --no-restore
dotnet tool run oahu generate native --assembly MyApp.Contracts.dll --swift-out Generated/Swift
dotnet tool run oahu preview list --json
dotnet tool run oahu preview run CounterViewModel.Incremented --platform ios --out counter.png
dotnet tool run oahu preview run --all --appearance both --out artifacts/previews
dotnet tool run oahu preview gallery --from artifacts/previews
```

For an existing app, review the `init` plan before omitting `--dry-run`. Select an explicit platform, use the app's runtime package version and add `--agent-instructions` only to opt into a managed guide. Your application entry points and screens remain yours.

Build first to check versions. Android dependency traces run the project's Gradle wrapper offline. Review the dry run before using `versions --align-android` to write Gradle constraints. Rebuild after applying changes.

Select a project, solution or directory with `--project`. Use `--platform`, `--framework` and `--configuration` to narrow the selection. Project generation requires one host. Use `generate native` with dedicated output folders for compiled contracts without a host. The check compares generated sources without rewriting them. All commands accept `--json`. Exit codes are 0 for success including warnings, 1 for failure and 2 for usage errors.

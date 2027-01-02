# AdamE.Oahu.Cli

The `oahu` command-line tool sets up [Oahu](https://github.com/AdamEssenmacher/oahu) in an existing iOS or Android app.

```sh
dotnet tool run oahu init --project MyApp.iOS --platform ios --dry-run
dotnet tool run oahu init --project MyApp.iOS --platform ios
```

The first command lists the files it would change and writes nothing. The second adds the Oahu packages and your contract projects to the app's project file, and a starter Swift package or Gradle module for the screens if the app has none. It does not restore, build or change the app's startup code.

The tool's version is the Oahu version it sets up. Install the tool of the version your app uses.

Run it only in projects you trust: it evaluates the project with MSBuild, which loads the project's SDK and imports.

See the [guide](https://github.com/AdamEssenmacher/oahu/blob/main/docs/cli.md).

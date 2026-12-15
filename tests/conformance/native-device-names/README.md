# Compile types with portable source filenames

Swift compiles a type for each name covered by the [source filename suffix rule](../../../docs/contracts.md#names) and a type with a 200-character filename stem, the longest the core writes, with a consumer that constructs every type and checks its value. The consumer prints `Loaded 24 types` on success. Kotlin compiles the emitter's output at the longest names it accepts. The files are written outside the repository: a path that long does not check out on Windows without `core.longpaths`.

Run the commands from the repository root with the .NET SDK specified in `global.json`.

## Swift on macOS

The Swift types are the Swift emitter's own output: a contract with a record of each of those names. The build tool's test [`SwiftStemLimitFixture`](../../build/AdamE.Oahu.Build.Tests/Emitters/Swift/SwiftStemLimitFixture.cs) checks the files the emitter plans, and that one more character is refused on its type, on every system. With `OAHU_SWIFT_STEM_LIMIT_OUT` set to a folder that is empty or does not exist, it also writes them there as a package that depends on this checkout's runtime and SwiftUI library. With Swift on the path, build and run it. Building the package also exercises the compiler's intermediate and index filenames for the longest source filename.

```sh
out=$(mktemp -d)/package
OAHU_SWIFT_STEM_LIMIT_OUT="$out" dotnet test --project tests/build/AdamE.Oahu.Build.Tests -c Release -- \
  --filter-class AdamE.Oahu.Build.Tests.Emitters.Swift.SwiftStemLimitFixture &&
  swift run --package-path "$out" Probe
```

## Kotlin on Windows

The Kotlin emitter refuses a type or a model named for a Windows device as `OAHU402`, so it never writes a source file of these names. Its fixture is its own output at the longest names it accepts, which [Kotlin longest names](../kotlin/longest-names/README.md) describes: CI checks it out into an Android project layout as deep as an app's and compiles it to loose class files on each supported Windows build. The [loose-class experiment](../kotlin/windows-device-name/README.md) records how writing `Aux.class` to a directory behaved on Windows Server 2022 and 2025, and the Android build of all 23 names.

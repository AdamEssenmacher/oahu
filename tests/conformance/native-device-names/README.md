# Compile types with portable source filenames

Each language compiles a type for each name covered by the [source filename suffix rule](../../../docs/contracts.md#names) and a type with a 200-character filename stem, the longest the core writes, with a consumer that constructs every type and checks its value. Both consumers print `Loaded 24 types` on success. The files are written outside the repository: a path that long does not check out on Windows without `core.longpaths`.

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

`Generate.cs` passes a minimal declaration for each of the names to the production source writer, checks each expected filename and writes the consumer. It creates the output directory if needed and requires it to be empty before writing any files. Use PowerShell 7 with a JDK and the Kotlin command-line tools on the path. CI clones the generated sources into equally deep Android project layouts with `core.longpaths` explicitly disabled and enabled. It checks that Git reports a filename length error for the longest Kotlin source when the setting is disabled and checks out that source at an absolute path of at least 260 characters when enabled. To run the compiler and consumer locally, compile directly to a JAR, then use that JAR as the classpath.

```powershell
$out = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
$sources = Join-Path $out src
$jar = Join-Path $out probe.jar
dotnet run --file tests/conformance/native-device-names/Generate.cs -- kotlin $sources
if ($LASTEXITCODE -ne 0) { throw "Generating the Kotlin sources failed." }
$files = (Get-ChildItem $sources -Filter '*.kt' -File).FullName
kotlinc @files -d $jar
if ($LASTEXITCODE -ne 0) { throw "Compiling the Kotlin sources failed." }
kotlin -classpath $jar devicecheck.ProbeKt
```

The direct JAR contains entries such as `devicecheck/Nul.class`. The [loose-class experiment](../kotlin/windows-device-name/README.md) records how writing `Aux.class` to a directory behaved on Windows Server 2022 and 2025. [Milestone 16](../../../docs/roadmap.md#android) covers compiling declarations from the Kotlin emitter through the Android build, including its intermediate directories, and consuming the final output.

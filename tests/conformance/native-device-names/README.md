# Compile types with portable source filenames

`Generate.cs` passes a minimal declaration for each name covered by the [source filename suffix rule](../../../docs/contracts.md#names) and a type with a 200-character filename stem to the production source writer. It checks each expected filename and writes a consumer that constructs every type and checks its value. Both consumers print `Loaded 24 types` on success.

Run the commands from the repository root with the .NET SDK specified in `global.json`. The generator creates the output directory if needed and requires it to be empty before writing any files.

## Swift on macOS

With Swift on the path, generate into a fresh package and run the consumer. Building the package also exercises the compiler's intermediate and index filenames for the longest source filename.

```sh
out=$(mktemp -d)
cp tests/conformance/native-device-names/Package.swift "$out/" &&
  dotnet run --file tests/conformance/native-device-names/Generate.cs -- swift "$out/sources" &&
  swift run --package-path "$out" Probe
```

## Kotlin on Windows

Use PowerShell 7 with a JDK and the Kotlin command-line tools on the path. CI clones the generated sources into equally deep Android project layouts with `core.longpaths` explicitly disabled and enabled. It checks that Git reports a filename length error for the longest Kotlin source when the setting is disabled and checks out that source at an absolute path of at least 260 characters when enabled. To run the compiler and consumer locally, compile directly to a JAR, then use that JAR as the classpath.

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

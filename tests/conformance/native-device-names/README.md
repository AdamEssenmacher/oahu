# Compile types with portable source filenames

`Generate.cs` passes a minimal declaration for each [reserved device name](../../../docs/contracts.md#names) and a type with a 200-character filename stem to the production source writer. It checks each expected filename and writes a consumer that constructs every type and checks its value. Both consumers print `Loaded 22 device names` on success.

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

Use PowerShell 7 with a JDK and the Kotlin command-line tools on the path. Compile directly to a JAR, then run the consumer using that JAR as the classpath.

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

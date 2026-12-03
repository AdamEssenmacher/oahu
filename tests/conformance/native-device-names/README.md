# Compile and use types with suffixed source filenames

`Generate.cs` passes a minimal declaration for each name covered by the [source filename suffix rule](../../../docs/contracts.md#names) to the production source writer. It checks for each expected filename, such as `Aux_.swift` or `Lpt0_.kt`, and writes a consumer that constructs every type and checks its value. Both consumers print `Loaded 23 types` on success.

Run the commands from the repository root with the .NET SDK specified in `global.json`. The generator creates the output directory if needed and requires it to be empty before writing any files.

## Swift on macOS

With `swiftc` on the path, generate into a fresh directory, compile the declarations and run the consumer.

```sh
out=$(mktemp -d)
dotnet run --file tests/conformance/native-device-names/Generate.cs -- swift "$out/src" &&
  swiftc "$out"/src/*.swift -o "$out/probe" &&
  "$out/probe"
```

## Kotlin on Windows

Use PowerShell 7 with a JDK and the Kotlin command-line tools on the path. CI checks out the generated sources with Git for Windows before compiling and running the consumer. To run the compiler and consumer locally, compile directly to a JAR, then use that JAR as the classpath.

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

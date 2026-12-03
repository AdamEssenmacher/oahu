# Compile and load `Aux` on Windows

`Aux_.kt` is a hand-written example of the Kotlin source specified by the contract naming rule. `Probe.kt` constructs `Aux(42)`, checks its value and prints its JVM name, `devicecheck.Aux`. Loading the class checks that the compiler produced usable output.

## Results

These results cover only `Aux`. The check used `kotlinc-jvm` 2.4.21 and OpenJDK 17.0.21.1 on two GitHub-hosted Windows runners on December 1, 2026. Each output was built and run in its own clean checkout. [Windows run and compiler logs](https://github.com/AdamEssenmacher/oahu/actions/runs/46744807143)

| Windows Server | Output directory | Direct JAR output |
| --- | --- | --- |
| 2022 (build 20348) | Compilation failed while writing `classes\devicecheck\Aux.class` with `Permission denied` | Loaded `devicecheck.Aux` |
| 2025 (build 26100) | Loaded `devicecheck.Aux` | Loaded `devicecheck.Aux` |

## Reproduce

Test each output in a clean checkout with the Kotlin command-line tools on `PATH`. From this fixture directory, create the ignored output directory first.

```powershell
New-Item -ItemType Directory -Force artifacts | Out-Null
```

For loose class files, run the loader after the compiler succeeds.

```powershell
kotlinc Aux_.kt Probe.kt -d artifacts/classes
kotlin -classpath artifacts/classes devicecheck.ProbeKt
```

For direct JAR output, use the JAR as the classpath.

```powershell
kotlinc Aux_.kt Probe.kt -d artifacts/probe.jar
kotlin -classpath artifacts/probe.jar devicecheck.ProbeKt
```

With direct JAR output, `devicecheck/Aux.class` is an archive entry. A build that writes class files before packaging them still needs its output directory to accept `Aux.class`. [Milestone 16](../../../../docs/roadmap.md#android) extends the check to all types covered by the source filename suffix rule, including `Nul`, and verifies that the Android build produces classes a consumer can load.

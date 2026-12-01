# Compile and load `Aux` on Windows

`Aux_.kt` is a hand-written example of the Kotlin source specified by the contract naming rule. `Probe.kt` constructs `Aux(42)`, checks its value and prints its JVM name, `devicecheck.Aux`. Loading the class checks that the compiler produced usable output.

## Results

The check used `kotlinc-jvm` 2.4.21 and OpenJDK 17.0.21.1 on two GitHub-hosted Windows runners on December 1, 2026. Each output was built and run in its own clean checkout. [Windows run and compiler logs](https://github.com/AdamEssenmacher/oahu/actions/runs/46744807143)

| Windows Server | Output directory | Direct JAR output |
| --- | --- | --- |
| 2022 (build 20348) | Compilation failed while writing `classes\devicecheck\Aux.class` with `Permission denied` | Loaded `devicecheck.Aux` |
| 2025 (build 26100) | Loaded `devicecheck.Aux` | Loaded `devicecheck.Aux` |

## Reproduce

Run each pair of commands from this directory in a clean checkout with the Kotlin command-line tools on `PATH`. Run the loader after the compiler succeeds.

```powershell
kotlinc Aux_.kt Probe.kt -d classes
kotlin -classpath classes devicecheck.ProbeKt
```

```powershell
kotlinc Aux_.kt Probe.kt -d probe.jar
kotlin -classpath probe.jar devicecheck.ProbeKt
```

With direct JAR output, `devicecheck/Aux.class` is an archive entry. A build that writes class files before packaging them still needs its output directory to accept `Aux.class`. The Kotlin emitter’s conformance suite should repeat the check with generated source through the actual Android build when that integration lands.

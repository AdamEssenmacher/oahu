# Generated device names through the Android build on Windows

This module compiles generated types and models named as each of the 23 names that the [source filename suffix rule](../../../docs/contracts.md#names) covers: AUX, CON, NUL, PRN, COM1–COM9 and LPT0–LPT9. Each name appears five ways, each in its own package:

- a record, an enum, a union with a case, and a model;
- a record spelled in capitals.

That gives 115 declarations. Their 315 class files are predicted in [`class-files.txt`](../oahu-device-names-load/src/test/resources/class-files.txt). Each source file is `<Name>_.kt`. The class files keep the declared name, so `<Name>.class` is the only class file whose stem is reserved; the codecs, a union's case and a model's nested classes end in `Codec` or `$…`.

The Android Gradle plugin builds this module as a library. [`oahu-device-names-load`](../oahu-device-names-load) checks each class at each stage of the build:

1. **Compile:** `compileReleaseKotlin` succeeds.
2. **Class folder:** the class file is listed in the compiler's folder, `build/intermediates/built_in_kotlinc/release/compileReleaseKotlin/classes`.
3. **AAR:** the class file is an entry of the AAR's `classes.jar`.
4. **Load:** the class loads, with initialization, from that jar.
5. **Use:** `devices.use.Use`, loaded from the same jar, builds each contract's model over a preview port and reads back a value of each type through its codec.

## Results

These results come from the hosted runners on December 12, 2026, with each runner's JDK 17, the Android Gradle plugin 9.5.2 and Kotlin 2.4.0. [Windows run and logs](https://github.com/AdamEssenmacher/oahu/actions/runs/49049993682)

| Windows Server | Compile | Class folder | AAR | Load | Use |
| --- | --- | --- | --- | --- | --- |
| 2022 Datacenter (build 20348.5870) | Failed at its first write, `devices\capitals\AUX.class (Permission denied)` | None of the 315 class files | Not run | Not run | Not run |
| 2025 Datacenter (build 26100.33828) | Succeeded | All 315 | All 315 | All 315 | All 115 types and models |

The results are the same for every name and declaration kind on each system. On Windows Server 2025, each of the 115 class files with a reserved stem passed every stage, including `Nul.class` and `NUL.class`. On Windows Server 2022, the compiler stopped at the first class file it could not write and wrote no class files. That run therefore shows the failure only for `AUX.class`. It does not test each of the other names separately.

## Reproduce

The temporary workflow that produced these results ran this check, after a separate `:oahu-device-names:compileReleaseKotlin`, from `src/android`:

```powershell
.\gradlew.bat --no-daemon --continue :oahu-device-names-load:test
```

Each stage writes one line per class to `oahu-device-names-load/build/device-names/<stage>.tsv`, even when the test fails.

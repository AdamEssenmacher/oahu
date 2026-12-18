# Compile the Kotlin emitter's longest names

The Kotlin emitter's output for one contract whose names are each the longest the emitter accepts, compiled to loose class files and loaded and used from them. The build tool's test [`KotlinLongestNamesFixture`](../../../build/AdamE.Oahu.Build.Tests/Emitters/Kotlin/KotlinLongestNamesFixture.cs) checks the files and class files the emitter plans, and that one more character is refused on each name. The Gradle module [`oahu-emitter-longest`](../../../../src/android/oahu-emitter-longest) compiles the sources with the Kotlin JVM plugin, which writes each class to its own file under `build/classes`, as a build does before it packages them.

| Name | Characters | Its limit | Longest file it causes | One more character | Test at one more |
| --- | --- | --- | --- | --- | --- |
| A record | 200 | the source file stem, `OAHU232` | its codec's class file, 211 | `OAHU232` | `KotlinLongestNamesFixture.One_character_more_is_refused` |
| An enum | 200 | the source file stem, `OAHU232` | its codec's class file, 211 | `OAHU232` | `KotlinLongestNamesFixture.One_character_more_is_refused` |
| A union, with a case of 48 | 200 | the source file stem, `OAHU232` | the case's class file, 255 | `OAHU232` on the union; `OAHU400` on a case of 49 | `KotlinEmitterTests.A_type_whose_source_file_name_is_too_long_is_not_also_a_class_file_name_too_long`; `KotlinEmitterTests.A_case_whose_class_file_name_is_too_long_is_reported` |
| A case of the union `L` | 247 | the case's class file, 255, `OAHU400` | the case's class file, 255 | `OAHU400` | `KotlinLongestNamesFixture.One_character_more_is_refused` |
| A model | 186 | its screen provider's source file stem, 200, `OAHU232` | the provider's class file `NScreenProvider$createScreen$2.class`, 221; in the run's package, `N$Companion.class` and `N$_Editable.class`, 202 | `OAHU232` on the provider's file | `KotlinLongestNamesFixture.One_character_more_is_refused` |

The model has a preview catalog of 300 previews, the most a test makes, so a catalog's class is compiled and used near the size an app's largest is. The model has a state of each type, an editable, a keyed list, events and a `Task` method, so it has each of its nested classes, and the method's suspend form, `awaitPing`, which compiles to no class of its own. The module compiles the files of the run's package. The fixture neither writes nor compiles the screen provider's file at its 200-character stem: `KotlinLongestNamesFixture.Each_name_at_its_limit_is_generated_and_each_class_file_name_fits` checks only the length of its name, and its longest class file, of 221 characters, is under the limit of 255.

The module's test checks four things:

1. The class files under the module's class folder are those the emitter predicts, which the build tool's test writes to `class-files.txt` beside the sources. Two of them have names of 255 characters.
2. Each predicted class loads by its name.
3. The model, built on the preview port, reads back each value its preview wrote through the generated codecs, settles an edit, and calls its method, in both forms.
4. Each of the model's 300 previews, in one preview catalog, builds its model with the values of its own number.

So a class the compiler could not write, or wrote under another name, fails the test even though the compile succeeded.

## Run it

The files are written outside the repository: a source file of a 200-character stem does not check out on Windows without `core.longpaths`. From the repository root, with the .NET SDK that `global.json` names and JDK 17 or 21, set `OAHU_KOTLIN_LONGEST_NAMES_OUT` to a folder that is empty or does not exist, and pass the same folder to Gradle:

```sh
out=$(mktemp -d)/longest-names
OAHU_KOTLIN_LONGEST_NAMES_OUT="$out" dotnet test --project tests/build/AdamE.Oahu.Build.Tests -c Release -- \
  --filter-class AdamE.Oahu.Build.Tests.Emitters.Kotlin.KotlinLongestNamesFixture &&
  ./src/android/gradlew -p src/android :oahu-emitter-longest:build -PoahuLongestNames="$out"
```

In PowerShell:

```powershell
$out = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
$env:OAHU_KOTLIN_LONGEST_NAMES_OUT = $out
dotnet test --project tests/build/AdamE.Oahu.Build.Tests -c Release -- --filter-class AdamE.Oahu.Build.Tests.Emitters.Kotlin.KotlinLongestNamesFixture
Remove-Item Env:OAHU_KOTLIN_LONGEST_NAMES_OUT
.\src\android\gradlew.bat -p src/android :oahu-emitter-longest:build "-PoahuLongestNames=$out"
```

Without `-PoahuLongestNames` the Gradle build does not include the module, so a build of every project needs no .NET.

## In CI

The `Build and test the Kotlin runtime` job of `ci.yml` builds the module on Linux. The `Build Kotlin source filenames` jobs of `native-source-filenames.yml` build it on Windows Server 2022 and 2025. They write the sources into an Android project layout as deep as an app's and commit them. Git must refuse each source of a 200-character stem with `core.longpaths=false`. With `core.longpaths=true` it must check each one out at an absolute path of at least 260 characters. The module then compiles that checkout. Both class files of 255-character names must be at paths of at least 260 characters in the module's build folder.

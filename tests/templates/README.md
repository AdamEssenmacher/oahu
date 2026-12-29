# Qualify the two templates

Use .NET SDK 11.0.101 or newer and Python 3.9 or newer. Run these checks from the root of the templates worktree. They use the installed nupkg, an isolated template hive, an empty package cache and a temporary directory outside the checkout. They never install templates in the user's normal collection.

## Build independent local packages

The template project is separate from `Oahu.slnx`. The existing preview validator expects exactly five packages and four symbol archives. Keep template output in its own folder. To create local packages for testing, use the release pack helper with a **new empty output directory**. Use the native toolchains in the [iOS](../../docs/getting-started-ios.md) and [Android](../../docs/getting-started-android.md) guides. Android needs JAVA_HOME set to JDK 21.

```sh
cd -P .
out=$(mktemp -d)
version=0.1.0-template.1
sha=$(git rev-parse HEAD)
for part in shared android ios; do
    bash tests/release/pack.sh "$part" "$version" "$sha" "$out"
done
dotnet pack src/templates/AdamE.Oahu.Templates -c Release -o "$out/templates" -p:Version="$version"
TEMPLATE="$out/templates/AdamE.Oahu.Templates.$version.nupkg"
```

Use `-p:Python=python` if Python 3 is named python. Set `-p:OahuVersion=...` when testing a different version of the runtime packages. The template pack does not need a mobile workload.

## Run the checks

```sh
python3 tests/templates/check.py "$TEMPLATE" --feed "$out/feed" --native android ios
```

Omit `--native` for the SDK-only checks. They need the shared packages and cover template options, project and solution contents, custom reference paths, duplicate hosts, multiple solutions and the two desktop tests. Each selected native platform also needs its host package. It builds its standalone app in Debug and Release and checks compiled preview support. It adds a host twice in separate solutions, first with the default layout, then with renamed projects. These builds generate models for a replacement contract before the test supplies a screen and startup code.

For device acceptance, follow [Create an Oahu app](../../docs/templates.md) outside the checkout. Generate both platforms, verify 41 → 42 → 41 on each and open the incremented preview in each IDE. Use a dedicated simulator and emulator. The automated builds do not start devices.

## Add a platform

1. Add the option and host suffix to `PLATFORMS` in [stage.py](../../src/templates/AdamE.Oahu.Templates/stage.py). This controls the accepted choices, source selection, solution entries and primary outputs.
2. Under `templates/platforms/<option>`, put the host project and native dependencies in `common`. Use `TemplateApp.<suffix>.csproj`, insert `__REFERENCES__` in an item group, and reference `$(OahuVersion)`. The pack step copies the host's ignore rules from the matching reference app folder.
3. Add the counter UI, preview and startup in `app`. Supply the empty startup and native source location in `host`. A host added later must have no dependency on the counter. Keep generated code, native build outputs and local package paths out of the package.
4. Add conditional instructions to the generated README. Extend `check.py` with the new toolchain, runtime identifier and preview check. Test that selecting only an older platform needs none of the new files or workloads.

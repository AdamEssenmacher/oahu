# Verify a preview from a local feed

For a local rehearsal, set `FEED` to the absolute path of the directory containing all five packages and four symbol archives. From the revision used to pack them, record the toolchain and create the manifest.

```sh
dotnet --info > sdk.txt
python3 tests/release/candidate.py "$FEED" create 0.1.0-preview.1 "$(git rev-parse HEAD)" sdk.txt
```

Set `DIGEST` to the SHA-256 printed by that command. For a shared candidate use the extracted feed and the digest recorded by its producer. Never regenerate the manifest for a downloaded feed. Use .NET 11 for symbol verification and the prerequisites for each [platform](index.md).

```sh
version=$(python3 tests/release/candidate.py "$FEED" verify "$DIGEST")
python3 tests/release/consumer.py Testing "$version" --feed "$FEED" --digest "$DIGEST"
python3 tests/release/consumer.py Android "$version" --feed "$FEED" --digest "$DIGEST"
python3 tests/release/consumer.py iOS "$version" --feed "$FEED" --digest "$DIGEST"
```

The script copies the files linked by each setup guide into an empty folder, writes the C# example from the guide, and restores into a fresh cache.

## Windows preview

The experimental WinUI host has a [separate package and desktop check](../tests/windows/README.md#qualify-a-windows-build).
Keep it out of the five-package mobile candidate. Before a separate Windows preview, complete the iOS
and Android release gates, check the [first-screen guide](getting-started-winui.md) from packed dependencies
and retain native Arm64 and native x64 results from the same revision. The local Windows runners do
not publish packages.

## Follow a setup guide with unpublished packages

To try a revision that is not on NuGet.org, pack it from a checkout. Keep the version the setup guides name, `0.1.0-preview.1`, so that their commands need no change. Set `FEED` to the absolute path of an empty folder and run these commands from the repository root. The first three packages need only the .NET 11 SDK, and the [testing guide](getting-started-testing.md) needs no others. `cd -P .` moves to the checkout's physical path: packed through a symbolic link, such as `/tmp` on macOS, a package loses its dependency on `AdamE.Oahu` without a warning.

```sh
cd -P .
for package in core/AdamE.Oahu testing/AdamE.Oahu.Testing build/AdamE.Oahu.Build; do
    dotnet pack "src/$package" -c Release -o "$FEED" -p:Version=0.1.0-preview.1
done
```

For the [iOS guide](getting-started-ios.md), add the host package on a Mac with that guide's prerequisites. Set `XC` to the absolute path of a second folder, which receives the two runtime frameworks.

```sh
cd -P .
bash src/swift/build-xcframeworks.sh "$XC" 0.1.0-preview.1
dotnet pack src/ios/AdamE.Oahu.iOS -c Release -o "$FEED" -p:Version=0.1.0-preview.1 "-p:OahuXCFrameworksFolder=$XC"
```

For the [Android guide](getting-started-android.md), add its host package with that guide's prerequisites, `JAVA_HOME` and `ANDROID_HOME` included.

```sh
cd -P .
dotnet pack src/android/AdamE.Oahu.Android -c Release -o "$FEED" -p:Version=0.1.0-preview.1
```

Put this `NuGet.config` next to the new project or solution, with your folder's path in place of the candidate's. Set `NUGET_PACKAGES` to a new empty directory, so that the published package or an earlier pack, which have the same version, cannot be restored from the package cache in place of this one.

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="/absolute/path/to/feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="candidate"><package pattern="AdamE.Oahu*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
```

## Build and qualify one candidate

Before starting **Qualify a coordinated preview**, move the entries in each project's `PublicAPI.Unshipped.txt` to its `PublicAPI.Shipped.txt` on main. For a `*REMOVED*` entry, delete the line it names from the shipped file and drop the entry. Each unshipped file keeps only its `#nullable enable` line. This cannot be done after the run has started: only the evidence file and the release script `tests/release/promote.py` may differ between the candidate and main at approval, and the release tag goes on the candidate's commit. The workflow's first job fails, and lists the entries, while any is still waiting.

On the intended main revision, run **Qualify a coordinated preview** with `0.1.0-preview.1`. This workflow has no publish step. It also serves as the rehearsal. For a later preview, update the version in the guides and add its prerelease notes before starting.

The preview runs the CI, Compose and filename checks. Android uses the standard Release configuration with trimming and ReadyToRun. Only the preview workflow omits the Android Native AOT smoke APK. Ordinary CI still builds and runs it. The three release pack jobs separately produce the five release archives and four symbol packages. The Build tool embeds its symbols. The assemble job records the source revision, tools, run and attempt in the manifest. Only these archives go to the installation and reference app jobs.

Require a successful **Qualified preview**, every job completed successfully, and no missing runtime. Run the full iPhone suite on a Pro Max for both 17.5 and the newest runtime so rotation exercises the sidebar transition. On the newest runtime, tests that only timed out on a launch, a quit or a query of the screen run once more, and the job carries a warning that names them. Read these warnings: an app that hangs now and then can pass the second time. Inspect the package and build logs for trim, native linkage and AOT warnings. Copy the manifest SHA-256 from the **Assemble candidate** job summary into `DIGEST`. Download the candidate using the successful run ID. Use an empty directory.

```sh
gh run download "$RUN_ID" -n candidate -D "$FEED"
version=$(python3 tests/release/candidate.py "$FEED" verify "$DIGEST")
```

Start a fresh run if main changes before the evidence lands, unless the change is a correction to `tests/release/promote.py`. At approval main must differ from the candidate revision by the evidence file. It may also differ by that script, which always runs from main and belongs to no package. Nothing else may differ. You can rerun failed jobs if the successful assembly and digest are unchanged. A copied job keeps the original start and finish times even when GitHub assigns it a new attempt number. A new assembly requires fresh evidence. For an artifact or source change, start a complete new run. Use a new version once any different bytes have been published. Keep the candidate and sanitized results for 90 days. Do not attach raw Xcode results, screenshots, video, secure input, device IDs or signing material to an issue, PR or release.

## Exercise both phones

Use the exact candidate checkout on a Mac. Check the two phones are approved for development. Sign the iPhone build locally with a development profile and the Android build with the local SDK signing key. These are test installs. They can replace an existing reference app with the same ID. Choose a dedicated test device or back up its sample data first.

```sh
# Set CodesignKey, CodesignProvision and ApplicationId in the local environment when needed.
python3 -B tests/release/consumer.py iOS "$version" --feed "$FEED" --digest "$DIGEST" --gallery --device "$IPHONE"
python3 -B tests/release/consumer.py Android "$version" --feed "$FEED" --digest "$DIGEST" --gallery --device "$ANDROID_SERIAL"
python3 -B tests/release/evidence.py "$DIGEST" > "docs/releases/$version.json"
```

Keep both phone records together. Enter the tester’s local date (YYYY-MM-DD), model and OS version. Test the assembled candidate. Promotion checks each date against the original assembly completion and the current day, allowing one calendar day on either side for time zones. Set `physical` to true only for actual hardware. For every check, write the observed result and set `pass` to true only after seeing the expected behavior. Record unresolved problems in `defects`. A failure blocks publication until corrected and retested. Use disposable data throughout.

| Check | Expected result on each phone |
| --- | --- |
| counter | Cold launch, open Counter and increment from 41 to 42, then reset to 41. |
| editing | Paste two lines, insert in the middle, compose with a Japanese keyboard and immediately submit an uppercase edit. Field, caret and saved value settle correctly. |
| autofill | Use disposable AutoFill credentials. Mismatch disables submission. Leaving clears both fields. Record no values. |
| navigation | Open a task link while editing. Keep editing preserves the draft. Discard reaches the other task. Back or swipe dismissal respects the guard. |
| planner | Complete the [continuous journey](../samples/ReferenceApp/Guides/journey.md) from creation through scheduling, failed save, retry, editing from Favorites and deletion. Check the other visit and final list. |
| cancellation | Leave a live preview while loading, then finish the independent request. Background and foreground a held inbox refresh and release it once. |
| accessibility | Use VoiceOver or TalkBack to find a failed save and retry. Enlarge text and verify scrolling, Schedule, Save and Cancel remain reachable. |
| motion | Reduce motion or disable animations. Open and partially dismiss the drawer, rotate with a dirty sheet, then save. Workspace and draft survive. |

Merge only the reviewed evidence record into main. Never add signing values or a phone's serial. Run **Publish an approved preview** in `verify` mode with the run ID and manifest digest. It rejects stale evidence and checks every candidate job. Rerun in `publish` mode only after reviewing the evidence.

## Configure publication and recover interruptions

Configure [NuGet trusted publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing) for owner `AdamEssenmacher`, repository `oahu`, workflow `publish.yml` and environment `nuget`. The GitHub `nuget` environment uses the `NUGET_USER` variable for the NuGet profile name. Grant new-package and new-version access only for the five package IDs. Confirm the policy is active before approval. The environment is restricted to main and requires the maintainer's approval.

Review the manifest again in GitHub. After approval, the job checks that live main still matches the reviewed checkout and any existing release tag resolves to the candidate commit. A new main revision requires another dispatch. Investigate a conflicting tag before publishing. The publication job obtains a short-lived credential and pushes the original archives. NuGet.org [repository-signs packages](https://learn.microsoft.com/en-us/nuget/reference/signed-packages-reference). Verification compares every entry except the repository signature. On a partial push, wait for indexing and repeat promotion with the original run and digest. Different public contents stop all remaining uploads. A failed consumer restore after publication requires investigation before closure.

Once the public installations pass, the release job creates the tag if missing and checks its commit again before publishing notes. Verify public package listings and symbols, three public installations and the GitHub prerelease tag at the manifest commit. Only then check off 12A, 13 and 18 in the roadmap, link the release from the README and documentation index and update the supported versions in SECURITY.md. Leave the gates open on failure. Once those checks pass, also remove "nothing is published yet" from the opening of CONTRIBUTING.md, and "No package is published yet, and a type's name may change before the first preview" from the status note of docs/architecture.md.

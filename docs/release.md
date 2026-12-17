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

The script copies the files linked by each setup guide into an empty folder, writes the C# example from the guide, and restores into a fresh cache. To follow a guide by hand before publication, put this `NuGet.config` next to the new project or solution. Replace the candidate path with your own. Set `NUGET_PACKAGES` to a new empty directory.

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

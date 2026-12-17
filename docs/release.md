# Verify a preview from a local feed

Use the extracted candidate directory containing the NuGet archives and `manifest.json`. Set `FEED` to its absolute path and `DIGEST` to the SHA-256 printed by the candidate workflow. From the same revision run the following checks with the prerequisites for each [platform](index.md).

```sh
version=$(python3 tests/release/candidate.py "$FEED" verify "$DIGEST")
python3 tests/release/consumer.py Testing "$version" --feed "$FEED"
python3 tests/release/consumer.py Android "$version" --feed "$FEED"
python3 tests/release/consumer.py iOS "$version" --feed "$FEED"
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

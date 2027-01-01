#!/usr/bin/env bash
# Builds samples/FirstTerminal as the getting-started guide describes, from packages and outside the checkout, and
# uses it in a pseudo-terminal: tests/terminal/drive.py presses the keys and reads what the app draws.
#
#   bash tests/terminal/run-guide.sh [a new directory outside the checkout]
#
# Needs bash, python3, the .NET SDK that global.json names and the C toolchain Native AOT uses, on Linux or macOS.
set -euo pipefail

cd -P "$(dirname "$0")/../.."
out=${1:-$(mktemp -d "${TMPDIR:-/tmp}/oahu-terminal-guide.XXXXXX")}
mkdir -p "$out"
out=$(cd "$out" && pwd -P)
if [[ -e $out/FirstTerminal ]]; then
    echo "$out already holds a copy of the sample. Pass a new directory." >&2
    exit 2
fi
echo "Guide results: $out"

# A version of its own, so that no package from an earlier run is taken from a cache.
version="0.0.0-guide.$(date +%s)"
for project in core/AdamE.Oahu terminal/AdamE.Oahu.TerminalGui; do
    dotnet pack "src/$project" -c Release -o "$out/feed" "-p:Version=$version" "-p:PackageVersion=$version"
done

# The sample's five files, with no build defaults of the repository. Both Oahu packages come from the feed just
# packed, and everything else from NuGet.org.
cp -R samples/FirstTerminal "$out/FirstTerminal"
cp global.json "$out/"
cat > "$out/NuGet.config" <<'CONFIG'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
    <packageSources>
        <clear />
        <add key="packed" value="./feed" />
        <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    </packageSources>
    <packageSourceMapping>
        <packageSource key="packed">
            <package pattern="AdamE.Oahu" />
            <package pattern="AdamE.Oahu.TerminalGui" />
        </packageSource>
        <packageSource key="nuget.org">
            <package pattern="*" />
        </packageSource>
    </packageSourceMapping>
</configuration>
CONFIG
cat > "$out/Directory.Build.props" <<PROPS
<Project>
    <PropertyGroup>
        <OahuVersion>$version</OahuVersion>
        <RestoreConfigFile>\$(MSBuildThisFileDirectory)NuGet.config</RestoreConfigFile>
        <RestorePackagesPath>\$(MSBuildThisFileDirectory)packages</RestorePackagesPath>
    </PropertyGroup>
</Project>
PROPS

strict="$PWD/tests/consumer/strict-dotnet.sh"
driver="$PWD/tests/terminal/drive.py"
cd "$out"
bash "$strict" build FirstTerminal -c Debug -o "$out/Debug"
python3 -I "$driver" "$out/Debug/FirstTerminal"

# Release is published with Native AOT. Its trim and AOT warnings are errors. The platform's linker can add notes of
# its own to the console, which the stricter script above would take for warnings.
dotnet publish FirstTerminal -c Release -o "$out/NativeAOT" --tl:off -warnaserror \
    -p:TreatWarningsAsErrors=true -p:ILLinkTreatWarningsAsErrors=true -p:IlcTreatWarningsAsErrors=true
test ! -e "$out/NativeAOT/FirstTerminal.dll"
python3 -I "$driver" "$out/NativeAOT/FirstTerminal"

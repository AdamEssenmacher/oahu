#!/usr/bin/env bash
set -euo pipefail

# Builds the app of docs/getting-started-blazor.md from the packed packages alone, as a reader does, and runs it:
# - the packages are AdamE.Oahu and AdamE.Oahu.Blazor, and the app references only the second;
# - the app builds with warnings as errors, and the core's generator has written the exporters of its contracts;
# - a build with WasmEnableThreads=true is OAHU267, and nothing is compiled, while a Razor class library that references
#   the package builds with it, for the app's runtime identifier too;
# - the app is published, trimmed, and its two pages are worked in headless Google Chrome.
# FEED is a folder that holds the two packages at the version a checkout packs, which is the one the guide gives.
# Without it the script packs them. OAHU_CHROME names another Chromium executable, as for run-conformance.sh. Needs
# Python 3.
# The physical path: a checkout reached through a symbolic link packs the host without its dependency on the core.
repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd -P)
cd "$repo"
work=$(mktemp -d)
work=$(cd "$work" && pwd -P)
trap 'rm -rf -- "$work"' EXIT
version=0.0.0-local
case $# in
    0)
        feed=$work/packed
        for project in core/AdamE.Oahu blazor/AdamE.Oahu.Blazor; do
            dotnet pack "src/$project" -c Release -o "$feed"
        done ;;
    1) feed=$(cd "$1" && pwd) ;;
    *) echo "Usage: $0 [FEED]" >&2; exit 2 ;;
esac
python3 -B tests/blazor/package/check_package.py "$feed/AdamE.Oahu.Blazor.$version.nupkg"

mkdir "$work/feed" "$work/guide"
for name in AdamE.Oahu AdamE.Oahu.Blazor; do
    cp "$feed/$name.$version.nupkg" "$work/feed/"
done
cp global.json "$work/guide/"
cat > "$work/guide/NuGet.config" <<'XML'
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="../feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="candidate"><package pattern="AdamE.Oahu*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
# A cache of its own, so that a package of this version from an earlier run is not reused. The driver below restores
# into the usual one.
guide_dotnet() {
    NUGET_PACKAGES="$work/packages" dotnet "$@"
}
NUGET_PACKAGES="$work/packages" python3 -B tests/blazor/package/guide_app.py "$work/guide"
cd "$work/guide/ReferenceApp"

if guide_dotnet build -c Release -p:WasmEnableThreads=true > threads.log 2>&1; then
    cat threads.log
    echo "::error::An app that sets WasmEnableThreads built." >&2
    exit 1
fi
grep -F 'error OAHU267: ReferenceApp sets WasmEnableThreads to true' threads.log || { cat threads.log; exit 1; }
if [[ -n $(find obj bin -name ReferenceApp.dll 2>/dev/null) ]]; then
    echo "::error::The build compiled the app before OAHU267." >&2
    exit 1
fi
# Off, and in an IDE's design-time build, the check says nothing.
guide_dotnet msbuild -t:_OahuCheckWebAssemblyThreads -p:WasmEnableThreads=false -v:q
guide_dotnet msbuild -t:_OahuCheckWebAssemblyThreads -p:WasmEnableThreads=true -p:DesignTimeBuild=true -v:q
# A library does not choose the runtime, so its build is not refused, whatever runtime identifier it is given.
guide_dotnet new razorclasslib -n Library -o "$work/guide/Library"
guide_dotnet add "$work/guide/Library" package AdamE.Oahu.Blazor --version "$version"
guide_dotnet build "$work/guide/Library" -c Release -warnaserror -p:RuntimeIdentifier=browser-wasm -p:WasmEnableThreads=true

guide_dotnet build -c Release -warnaserror -p:EmitCompilerGeneratedFiles=true
for contract in CounterViewModel ShoppingListViewModel; do
    if [[ -z $(find obj -path '*AdamE.Oahu.Analyzers*' -name "*$contract*.cs") ]]; then
        echo "::error::The packed generator wrote no exporter of $contract." >&2
        find obj -path '*generated*' >&2
        exit 1
    fi
done
for name in AdamE.Oahu AdamE.Oahu.Blazor; do
    file="$name.$version.nupkg"
    cmp "$feed/$file" "$work/packages/$(echo "$name/$version/$file" | tr '[:upper:]' '[:lower:]')"
done
guide_dotnet publish -c Release -warnaserror -o "$work/published"

cd "$repo"
OAHU_CONFORMANCE_WWWROOT=$work/published/wwwroot \
    dotnet test --project tests/blazor/AdamE.Oahu.Blazor.Conformance.Tests -c Release --output Detailed -- \
    --explicit only --filter-class AdamE.Oahu.Blazor.Conformance.Tests.GuideAppTests
echo "PASS the app of the Blazor guide, from the packages"

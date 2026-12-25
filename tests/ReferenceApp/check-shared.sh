#!/usr/bin/env bash
set -euo pipefail
# A checkout reached through a symbolic link packs a package without its dependency on the core.
repo=$(cd "$(dirname "$0")/../.." && pwd -P)
cd "$repo"
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
version=${2:-0.0.0-local}
case $# in
    0)
        feed="$work/packed"
        for project in core/AdamE.Oahu testing/AdamE.Oahu.Testing; do
            dotnet pack "src/$project" -c Release -o "$feed" "-p:Version=$version"
        done ;;
    2) feed=$1 ;;
    *) echo "Usage: $0 [FEED VERSION]" >&2; exit 2 ;;
esac
mkdir "$work/feed" "$work/app"
for name in AdamE.Oahu AdamE.Oahu.Testing; do
    cp "$feed/$name.$version.nupkg" "$work/feed/"
done
cp global.json "$work/"
cd samples/ReferenceApp
rsync -r --exclude bin/ --exclude obj/ Contracts Shared Previews Shared.Tests Directory.Build.props Directory.Packages.props "$work/app/"
cd "$work/app"
cat >NuGet.config <<'XML'
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="../feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="candidate"><package pattern="AdamE.Oahu*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
export NUGET_PACKAGES="$work/packages"
export OahuVersion="$version"
dotnet test --project Shared.Tests
for name in AdamE.Oahu AdamE.Oahu.Testing; do
    file="$name.$version.nupkg"
    cmp "../feed/$file" "$NUGET_PACKAGES/$(echo "$name/$version/$file" | tr '[:upper:]' '[:lower:]')"
done

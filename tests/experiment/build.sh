#!/usr/bin/env bash
# Experiment, not for main: build the reference app for the simulator from a candidate's packages.
# build.sh FEED VERSION WORK_FOLDER
set -euo pipefail
feed=$(cd "$1" && pwd) version=$2
mkdir -p "$3"
work=$(cd "$3" && pwd -P)
rsync -r --exclude bin/ --exclude obj/ --exclude Generated/ --exclude .oahu/ --exclude .swiftpm/ --exclude .build/ \
    samples/ReferenceApp/ "$work/app/"
mkdir "$work/feed"
cp "$feed"/*.nupkg "$work/feed/"
cat > "$work/app/NuGet.config" <<'XML'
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
cd "$work/app"
export NUGET_PACKAGES="$work/packages"
dotnet build iOS -c Release -r iossimulator-arm64 "-p:OahuVersion=$version"
ditto -c -k --keepParent iOS/bin/Release/net11.0-ios/iossimulator-arm64/ReferenceApp.app "$work/ReferenceApp.zip"

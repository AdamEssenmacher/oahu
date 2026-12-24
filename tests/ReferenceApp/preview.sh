#!/usr/bin/env bash
# Build the sample's native screens in place, so the IDE opens the files in this checkout.
set -euo pipefail
# A checkout reached through a symbolic link packs a package without its dependency on the core.
cd -P "$(dirname "$0")/../.."
if [[ $# -gt 2 || ( $# -eq 2 && ( $1 != ios || $2 != --run ) ) ]]; then
    echo "Usage: bash tests/ReferenceApp/preview.sh ios [--run] | android" >&2
    exit 2
fi
if [[ ${2:-} == --run ]]; then
    # Check that a simulator is booted before doing the native build.
    xcrun simctl getenv booted HOME >/dev/null
fi
case "${1:-}" in
    ios)
        project=iOS
        host=ios/AdamE.Oahu.iOS
        target=OahuBuildSwiftPackage
        rid=iossimulator-arm64
        open=iOS/Screens/Package.swift
        ;;
    android)
        project=Android
        host=android/AdamE.Oahu.Android
        target=OahuBuildGradleModule
        rid=android-arm64
        open=Android
        ;;
    *) echo "Usage: bash tests/ReferenceApp/preview.sh ios|android" >&2; exit 2 ;;
esac

# Native projects keep references into the package cache. Use a fresh cache for each local
# pack so a previous build of the same version can't supply the runtime or generator.
mkdir -p artifacts
work=$(mktemp -d "$PWD/artifacts/previews.XXXXXXXX")
version=0.0.0-local
if [[ $project == iOS ]]; then
    bash src/swift/build-xcframeworks.sh "$work/xc" "$version"
fi
for package in core/AdamE.Oahu testing/AdamE.Oahu.Testing build/AdamE.Oahu.Build "$host"; do
    dotnet pack "src/$package" -c Release -o "$work/feed" "-p:Version=$version" "-p:OahuXCFrameworksFolder=$work/xc"
done
cat > "$work/NuGet.config" <<'XML'
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="./feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="AdamE.Oahu*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
cd samples/ReferenceApp
NUGET_PACKAGES="$work/packages" dotnet build "$project" -c Debug -r "$rid" "-t:$target" \
    "-p:RestoreConfigFile=$work/NuGet.config" "-p:OahuVersion=$version"
if [[ ${2:-} == --run ]]; then
    NUGET_PACKAGES="$work/packages" dotnet build iOS -c Debug -r "$rid" --no-restore "-p:OahuVersion=$version"
    xcrun simctl install booted iOS/bin/Debug/net11.0-ios/iossimulator-arm64/ReferenceApp.app
    xcrun simctl launch booted com.adamessenmacher.oahu.referenceapp
else
    echo "Open $PWD/$open"
fi

#!/usr/bin/env bash
set -euo pipefail

rid=${1:?Pass a runtime identifier}
out=${2:?Pass a new directory outside the checkout}
case "$rid" in
    linux-x64|linux-arm64|android-x64|android-arm64|iossimulator-arm64|ios-arm64) ;;
    *) echo "Unsupported consumer runtime $rid" >&2; exit 2 ;;
esac

# A new feed and restore cache on every run, even when every build has the same local version.
mkdir "$out"
out=$(cd "$out" && pwd -P)
cd -P "$(dirname "$0")/../.."
strict="$PWD/tests/consumer/strict-dotnet.sh"

# Building Testing also builds its core dependency and the analyzer.
dotnet pack src/testing/AdamE.Oahu.Testing -c Release -o "$out/feed"
dotnet pack src/core/AdamE.Oahu -c Release --no-build -o "$out/feed"

# Preserve the probe's separate contract assembly, platform entry points and expected signature.
# NuGet alone supplies Oahu and its analyzer.
cp global.json tests/consumer/{Directory.Build.props,NuGet.config} "$out/"
probe=tests/analyzers/RegistrationProbe
vectors=tests/analyzers/AdamE.Oahu.Generated.Vectors
mkdir -p "$out/$probe" "$out/$vectors" "$out/tests/conformance"
cp "$probe"/{RegistrationProbe.csproj,Program.cs,Info.plist} "$out/$probe/"
cp "$vectors/AdamE.Oahu.Generated.Vectors.csproj" "$out/$vectors/"
cp -R tests/conformance/contract-model "$out/tests/conformance/"

cd "$out"
consumer() {
    local command=$1
    shift
    bash "$strict" "$command" "$probe" -c Release "$@"
}

case "$rid" in
    linux-*)
        consumer build
        # Exporter registration can succeed even if the packed props never enabled contract discovery.
        if ! find "$vectors/obj" -name '*.editorconfig' -exec cat {} + |
            grep -E '^build_property\.OahuCheckContractDiscovery[[:space:]]*=[[:space:]]*true[[:space:]]*$'; then
            echo "The packed buildTransitive/AdamE.Oahu.props did not enable OahuCheckContractDiscovery in $vectors." >&2
            exit 1
        fi
        consumer publish -r "$rid" --self-contained -o trimmed
        ./trimmed/RegistrationProbe | grep -Fx 'PASS registered ItemViewModel'
        consumer publish -r "$rid" -p:ProbeAot=true -o aot
        test ! -e aot/RegistrationProbe.dll
        ./aot/RegistrationProbe | grep -Fx 'PASS registered ItemViewModel'
        ;;
    android-*)
        consumer publish -p:ProbePlatform=-android -r "$rid" -p:AndroidPackageFormats=apk \
            -p:JavaSdkDirectory="${JAVA_HOME:?Select JDK 21}" -o apk
        test -s apk/com.adamessenmacher.oahu.registrationprobe-Signed.apk
        ;;
    iossimulator-arm64)
        consumer build -p:ProbePlatform=-ios -r "$rid"
        test -s "$probe/bin/Release/net11.0-ios/$rid/RegistrationProbe.app/RegistrationProbe"
        ;;
    ios-arm64)
        consumer publish -p:ProbePlatform=-ios -r "$rid" -p:ProbeAot=true \
            -p:EnableCodeSigning=false -p:BuildIpa=false
        test -s "$probe/bin/Release/net11.0-ios/$rid/RegistrationProbe.app/RegistrationProbe"
        ;;
esac

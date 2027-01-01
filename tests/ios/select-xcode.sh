#!/usr/bin/env bash
# Selects the Xcode that the .NET iOS or macOS workload requires, for a CI job.
#
# Usage: select-xcode.sh <project> [<platform>]
#
# The workload refuses to build an app with any Xcode whose major and minor version differ from the one it
# recommends (error E0191), and the image's default Xcode need not be that one. <project> is a project that builds
# for iOS when ProbePlatform is -ios; the recommended version is read from it. <platform> is ios, the default, or
# macos, whose workload must then be installed in its place. The script fails if the machine has no such Xcode. It
# changes the machine's selected Xcode with sudo, so it is for a hosted runner.
set -euo pipefail

if [ "$#" -lt 1 ] || [ "$#" -gt 2 ]; then
  echo "usage: select-xcode.sh <project> [<platform>]" >&2
  exit 2
fi
project=$1
platform=${2:-ios}

version=$(dotnet msbuild "$project" "-p:ProbePlatform=-$platform" -getProperty:RecommendedXcodeVersion)
if [[ ! $version =~ ^[0-9]+\.[0-9]+$ ]]; then
  echo "::error::Unexpected recommended Xcode version '$version'"
  exit 1
fi
# Releases only, such as Xcode_27.2.app or Xcode_27.2.1.app; the newest patch wins.
xcode=$(find /Applications -maxdepth 1 -name 'Xcode_*.app' | grep -E "/Xcode_${version//./\\.}(\.[0-9]+)?\.app$" | sort -V | tail -n 1 || true)
if [ -z "$xcode" ]; then
  ls -d /Applications/Xcode*.app
  echo "::error::The runner has no Xcode $version, which the $platform workload requires"
  exit 1
fi
sudo xcode-select -s "$xcode/Contents/Developer"
xcodebuild -version
xcodebuild -version | grep -E "^Xcode ${version//./\\.}(\.[0-9]+)?$"

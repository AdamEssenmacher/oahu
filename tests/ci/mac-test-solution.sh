#!/usr/bin/env bash
set -euo pipefail

# Linux and Windows always run both suites. On macOS keep them whenever a PR
# could affect either suite, including new or unrecognized top-level paths.
# The analyzer tests also read docs/contracts.md, and the build integration tests
# run the build targets of the two Apple host packages, with the file those share
# and the script that AdamE.Oahu.macOS's run.
# They read no other file of src/ios, src/macos and src/hosts.
# Disabling rename detection catches moves out of a watched directory.
if git diff --quiet --no-renames "$1" HEAD -- . \
    ':(exclude)src/android/' ':(exclude)src/hosts/' ':(exclude)src/ios/' ':(exclude)src/macos/' ':(exclude)src/swift/' \
    ':(exclude)tests/android/' ':(exclude)tests/ios/' ':(exclude)tests/macos/' ':(exclude)tests/swift/' \
    ':(exclude)samples/' ':(exclude)docs/' ':(exclude)README.md' ':(exclude)CONTRIBUTING.md' &&
    git diff --quiet --no-renames "$1" HEAD -- docs/contracts.md \
        src/hosts/apple/AdamE.Oahu.Apple.targets \
        src/ios/AdamE.Oahu.iOS/buildTransitive/AdamE.Oahu.iOS.targets \
        src/macos/AdamE.Oahu.macOS/buildTransitive/AdamE.Oahu.macOS.targets \
        src/macos/AdamE.Oahu.macOS/buildTransitive/oahu-extract-runtime.sh; then
    cp Oahu.slnx MacPullRequest.slnx
    dotnet sln MacPullRequest.slnx remove \
        tests/analyzers/AdamE.Oahu.Analyzers.Tests/AdamE.Oahu.Analyzers.Tests.csproj \
        tests/build/AdamE.Oahu.Build.Integration.Tests/AdamE.Oahu.Build.Integration.Tests.csproj >&2
    echo solution=MacPullRequest.slnx
    exit 0
fi
echo solution=Oahu.slnx

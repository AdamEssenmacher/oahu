#!/usr/bin/env bash
set -euo pipefail

# Linux and Windows always run both suites. On macOS keep them whenever a PR
# could affect either suite, including new or unrecognized top-level paths.
# The analyzer tests also read docs/contracts.md, and the build integration tests
# run AdamE.Oahu.iOS.targets, the one file of src/ios that they read.
# Disabling rename detection catches moves out of a watched directory.
if git diff --quiet --no-renames "$1" HEAD -- . \
    ':(exclude)src/android/' ':(exclude)src/hosts/' ':(exclude)src/ios/' ':(exclude)src/macos/' ':(exclude)src/swift/' \
    ':(exclude)tests/android/' ':(exclude)tests/ios/' ':(exclude)tests/macos/' ':(exclude)tests/swift/' \
    ':(exclude)samples/' ':(exclude)docs/' ':(exclude)README.md' ':(exclude)CONTRIBUTING.md' &&
    git diff --quiet --no-renames "$1" HEAD -- docs/contracts.md \
        src/ios/AdamE.Oahu.iOS/buildTransitive/AdamE.Oahu.iOS.targets; then
    cp Oahu.slnx MacPullRequest.slnx
    dotnet sln MacPullRequest.slnx remove \
        tests/analyzers/AdamE.Oahu.Analyzers.Tests/AdamE.Oahu.Analyzers.Tests.csproj \
        tests/build/AdamE.Oahu.Build.Integration.Tests/AdamE.Oahu.Build.Integration.Tests.csproj >&2
    echo solution=MacPullRequest.slnx
    exit 0
fi
echo solution=Oahu.slnx

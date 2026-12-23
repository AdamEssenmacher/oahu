#!/usr/bin/env bash
set -euo pipefail

# Publishes the Blazor host's conformance app, trimmed, and checks it in headless Google Chrome. OAHU_CHROME names
# another Chromium executable to use in place of the installed Google Chrome.
cd "$(dirname "${BASH_SOURCE[0]}")/../.."
publish=$PWD/artifacts/blazor-conformance
# A publish leaves files of an earlier one in place.
rm -rf "$publish"
dotnet publish tests/blazor/AdamE.Oahu.Blazor.Conformance -c Release -o "$publish"
OAHU_CONFORMANCE_WWWROOT=$publish/wwwroot \
    dotnet test --project tests/blazor/AdamE.Oahu.Blazor.Conformance.Tests -c Release --output Detailed

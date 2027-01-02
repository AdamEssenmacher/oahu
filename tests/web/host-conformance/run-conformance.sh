#!/usr/bin/env bash
set -euo pipefail

# Publishes the web host's conformance app, trimmed, builds its page, and checks it in headless Google Chrome.
# OAHU_CHROME names another Chromium executable to use in place of the installed Google Chrome.
cd "$(dirname "${BASH_SOURCE[0]}")/../../.."
publish=$PWD/artifacts/web-host-conformance
# A publish leaves files of an earlier one in place.
rm -rf "$publish"
# The build writes the page's generated models, which the page's TypeScript build then compiles.
dotnet publish tests/web/host-conformance/App -c Release -o "$publish"

(cd src/web/runtime && npm ci && npm run build)
cd tests/web/host-conformance
npm ci
npm run format:check
rm -rf build
npm run build:page
npm run build:test
npm run assemble -- "$publish/wwwroot"
npm test

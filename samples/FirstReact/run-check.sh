#!/usr/bin/env bash
set -euo pipefail

# Builds the FirstReact sample from this checkout and works its page in headless Google Chrome.
# OAHU_CHROME names another Chromium executable to use in place of the installed Google Chrome.
cd "$(dirname "${BASH_SOURCE[0]}")/../.."

(cd src/web/runtime && npm ci && npm run build)
(cd src/web/react && npm ci && npm run build)

cd samples/FirstReact/web
npm ci
npm run format:check
npm run dotnet
npm run build
npm run test:e2e

# A build with WebAssembly threads is refused, by the targets the web host's package brings.
cd ..
if output=$(dotnet build App -c Release -p:WasmEnableThreads=true 2>&1); then
    echo "A build with WasmEnableThreads succeeded, and OAHU268 should have refused it." >&2
    exit 1
fi
if ! grep -q "error OAHU268" <<<"$output"; then
    echo "$output" >&2
    echo "A build with WasmEnableThreads failed without OAHU268." >&2
    exit 1
fi
echo "A build with WasmEnableThreads is refused with OAHU268."

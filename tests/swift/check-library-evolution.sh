#!/usr/bin/env bash
set -euo pipefail

# Builds the Swift runtime as it is built for distribution, with library evolution, and checks its module interface:
# - the build rejects an @inlinable body or a frozen type that uses a declaration a codec's module cannot see;
# - -verify-emitted-module-interface rebuilds the module from its interface, which rejects an interface this compiler
#   cannot read back;
# - the interface may name an underscored module only if it imports it: a frozen type that stores, say, a pthread_t
#   names a private module of the SDK, which a compiler without module selectors cannot read;
# - binary-client.swift is compiled from the interface alone, as an app's codecs are against the prebuilt runtime,
#   and run against the runtime's library. Its exhaustive switches reject a public enum that is not @frozen.
# Usage: check-library-evolution.sh [WORK_DIR]
root=$(cd "$(dirname "$0")/../.." && pwd)
work=${1:-$(mktemp -d)}
mkdir -p "$work"

swift build --package-path "$root/src/swift/OahuRuntime" --product OahuRuntime --scratch-path "$work/build" \
    -Xswiftc -enable-library-evolution -Xswiftc -emit-module-interface -Xswiftc -verify-emitted-module-interface
products=$(swift build --package-path "$root/src/swift/OahuRuntime" --scratch-path "$work/build" --show-bin-path)
interface=$(find "$work/build" -name OahuRuntime.swiftinterface -path '*OahuRuntime*' | head -n 1)
[[ -n $interface ]] || { echo "No OahuRuntime.swiftinterface was built." >&2; exit 1; }

imports=$(sed -n 's/^import \([A-Za-z0-9_]*\).*/\1/p' "$interface")
named=$({ grep -oE '\b_[A-Za-z0-9_]*::' "$interface" || true; } | sed 's/::$//' | sort -u)
for module in $named; do
    if ! grep -qx "$module" <<< "$imports"; then
        echo "The interface names $module, which it does not import:" >&2
        grep -n "$module::" "$interface" >&2
        exit 1
    fi
done

# Only the interface, so the compiler builds the module from it as it does for a binary client.
target=$(sed -n 's/^\/\/ swift-module-flags:.* -target \([^ ]*\).*/\1/p' "$interface" | head -n 1)
[[ -n $target ]] || { echo "The interface does not say what target it was built for." >&2; exit 1; }
echo "The interface is for $target."
rm -rf "$work/client"
mkdir -p "$work/client/OahuRuntime.swiftmodule"
# The file is named as in a framework's Modules folder: for the target without its OS version, under both spellings
# of the OS that compilers have looked for, and for the architecture alone, which every compiler falls back to.
unversioned=$(sed -E 's/[0-9.]+$//' <<< "$target")
for name in "$unversioned" "${unversioned/macosx/macos}" "${target%%-*}"; do
    cp "$interface" "$work/client/OahuRuntime.swiftmodule/$name.swiftinterface"
done
xcrun swiftc -swift-version 6 -warnings-as-errors -O -target "$target" -I "$work/client" \
    -module-cache-path "$work/client/cache" -L "$products" -lOahuRuntime -Xlinker -rpath -Xlinker "$products" \
    "$root/tests/swift/binary-client.swift" -o "$work/client/binary-client"
"$work/client/binary-client"

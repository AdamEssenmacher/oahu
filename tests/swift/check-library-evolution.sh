#!/usr/bin/env bash
set -euo pipefail

# Builds the Swift runtime as it is built for distribution, optimized and with library evolution, and checks its
# module interface:
# - the build rejects an @inlinable body or a frozen type that uses a declaration a codec's module cannot see;
# - -verify-emitted-module-interface rebuilds the module from its interface, which rejects an interface this compiler
#   cannot read back;
# - the interface may name an underscored module only if it imports it: a frozen type that stores, say, a pthread_t
#   names a private module of the SDK, which a compiler without module selectors cannot read;
# - every public enum in the interface is @frozen, so a codec's exhaustive switch over it needs no @unknown default;
# - binary-client.swift is compiled from the interface alone with -Ounchecked, as an app's codecs are against the
#   prebuilt runtime, and run against the runtime's library: its exhaustive switches compile, its codecs round-trip,
#   and each fault in a codec that the runtime stops on still stops the process, since the check is in the runtime
#   and not in the client's inlined code.
# Usage: check-library-evolution.sh [PARENT_DIR]
# The work goes in a new directory made for this run, inside PARENT_DIR if given, and is removed when the run ends.
# Nothing else in PARENT_DIR is touched.
if (( $# > 1 )); then
    echo "Usage: check-library-evolution.sh [PARENT_DIR]" >&2
    exit 2
fi
root=$(cd "$(dirname "$0")/../.." && pwd)
if (( $# == 1 )); then
    mkdir -p "$1"
    work=$(mktemp -d "$1/library-evolution.XXXXXX")
else
    work=$(mktemp -d)
fi
trap 'rm -rf "$work"' EXIT

package=(--package-path "$root/src/swift/OahuRuntime" --scratch-path "$work/build" -c release)
swift build "${package[@]}" --product OahuRuntime \
    -Xswiftc -enable-library-evolution -Xswiftc -emit-module-interface -Xswiftc -verify-emitted-module-interface
products=$(swift build "${package[@]}" --show-bin-path)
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

# A declaration's attributes are on its own line or on the attribute-only lines just before it.
unfrozen=$(awk '
    /^[[:space:]]*@[^[:space:]]+([[:space:]]*@[^[:space:]]+)*[[:space:]]*$/ { attributes = attributes " " $0; next }
    /(^|[[:space:]])public[[:space:]]+(indirect[[:space:]]+)?enum[[:space:]]/ {
        if ((attributes " " $0) !~ /@frozen/) print FILENAME ":" FNR ": " $0
    }
    { attributes = "" }
' "$interface")
if [[ -n $unfrozen ]]; then
    echo "A public enum is not @frozen, so a codec's exhaustive switch over it would need @unknown default:" >&2
    echo "$unfrozen" >&2
    exit 1
fi

# Only the interface, so the compiler builds the module from it as it does for a binary client.
target=$(sed -n 's/^\/\/ swift-module-flags:.* -target \([^ ]*\).*/\1/p' "$interface" | head -n 1)
[[ -n $target ]] || { echo "The interface does not say what target it was built for." >&2; exit 1; }
echo "The interface is for $target."
client=$(mktemp -d "$work/client.XXXXXX")
mkdir "$client/OahuRuntime.swiftmodule"
# The file is named as in a framework's Modules folder: for the target without its OS version, under both spellings
# of the OS that compilers have looked for, and for the architecture alone, which every compiler falls back to.
unversioned=$(sed -E 's/[0-9.]+$//' <<< "$target")
for name in "$unversioned" "${unversioned/macosx/macos}" "${target%%-*}"; do
    cp "$interface" "$client/OahuRuntime.swiftmodule/$name.swiftinterface"
done
xcrun swiftc -swift-version 6 -warnings-as-errors -Ounchecked -target "$target" -I "$client" \
    -module-cache-path "$client/cache" -L "$products" -lOahuRuntime -Xlinker -rpath -Xlinker "$products" \
    "$root/tests/swift/binary-client.swift" -o "$client/binary-client"
"$client/binary-client"

# Each fault must end the process with a signal, as a trap does; an exit with a status is the client's own failure.
failed=0
for fault in $("$client/binary-client" faults); do
    status=0
    "$client/binary-client" "$fault" > /dev/null 2>&1 || status=$?
    if (( status <= 128 )); then
        echo "The fault $fault did not stop the process (exit status $status)." >&2
        failed=1
    fi
done
(( failed == 0 )) || exit 1
echo "Every fault stopped the process."

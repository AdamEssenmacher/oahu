#!/usr/bin/env bash
set -euo pipefail

# MSBuild compares the date of the link itself. Record what the compiler reads, including a change
# of destination to an older file. The list comes from the same globs and exclusions as the archive.
while IFS= read -r file; do
    [[ -L $file ]] || continue
    if [[ ! -f $file ]] || ! target=$(/bin/realpath "$file"); then
        echo "Cannot resolve Swift input '$file' to a regular file. Check for a broken or circular symbolic link." >&2
        exit 1
    fi
    hash=$(/usr/bin/openssl dgst -sha256 < "$file")
    printf '%s\t%s\t%s\n' "$file" "$target" "$hash"
done < "$1"

#!/usr/bin/env bash
set -euo pipefail

# Only resolved file links have a content hash. A linked directory that disappears
# changes the archive inputs and can then stay missing, as an editor lock can.
was_file_link() {
    [[ -f settings.txt ]] || return 1
    local name destination hash
    while IFS=$'\t' read -r name destination hash; do
        if [[ $name == "link: $1" && $destination == /* && -n $hash ]]; then
            return 0
        fi
    done < settings.txt
    return 1
}

# A directory link with a trailing slash reaches the folder scan even when its target is gone.
# Resolve both spellings of the link the same way.
record_link() {
    local file=$1 target hash
    if ! target=$(LC_ALL=C /bin/realpath "$file" 2>&1); then
        # The package glob also finds unrelated dangling links, including editor locks. Record
        # their absence so resolving one changes the settings. Losing a file link still fails.
        if [[ $target == *': No such file or directory' ]] && ! was_file_link "$file"; then
            printf '%s\tmissing\n' "$file"
            return 0
        fi
        echo "Cannot resolve Swift input '$file'. Check for a broken or circular symbolic link." >&2
        exit 1
    fi
    if [[ -d $file ]]; then
        printf '%s\t%s\n' "$file" "$target"
    elif [[ -f $file ]]; then
        hash=$(/usr/bin/openssl dgst -sha256 < "$file")
        printf '%s\t%s\t%s\n' "$file" "$target" "$hash"
    fi
}

# MSBuild compares the date of the link itself. Record what the compiler reads, including a change
# of destination to an older file. The list comes from the same globs and exclusions as the archive.
previous= recorded=
while IFS= read -r file; do
    # A linked source folder or subtree can switch to older files with the same names. The
    # source folders have a trailing separator, so this checks even an empty linked folder.
    folder=${file%/*}
    if [[ $folder != "$previous" ]]; then
        previous=$folder
        while [[ $folder == /* && $folder != "$recorded" ]]; do
            if [[ -L $folder ]]; then
                recorded=$folder
                record_link "$folder"
                break
            fi
            folder=${folder%/*}
        done
    fi
    [[ -L $file ]] || continue
    record_link "$file"
done < "$1"

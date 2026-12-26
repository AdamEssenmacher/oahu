#!/usr/bin/env bash
set -euo pipefail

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
                target=$(LC_ALL=C /bin/realpath "$folder")
                printf '%s\t%s\n' "$folder" "$target"
                break
            fi
            folder=${folder%/*}
        done
    fi
    [[ -L $file ]] || continue
    if ! target=$(LC_ALL=C /bin/realpath "$file" 2>&1); then
        # The package glob also finds unrelated dangling links, including editor locks. Record
        # their absence so resolving one changes the settings. A formerly resolved file has an
        # absolute destination in the previous settings. Losing it must still fail the build.
        if [[ $target == *': No such file or directory' ]] &&
            ! { [[ -f settings.txt ]] && grep -Fq "link: $file"$'\t/' settings.txt; }; then
            printf '%s\tmissing\n' "$file"
            continue
        fi
        echo "Cannot resolve Swift input '$file' to a regular file. Check for a broken or circular symbolic link." >&2
        exit 1
    fi
    [[ -f $file ]] || continue
    hash=$(/usr/bin/openssl dgst -sha256 < "$file")
    printf '%s\t%s\t%s\n' "$file" "$target" "$hash"
done < "$1"

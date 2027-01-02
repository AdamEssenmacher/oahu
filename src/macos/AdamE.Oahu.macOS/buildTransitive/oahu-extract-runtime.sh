#!/bin/bash
# Extracts the archives of the Oahu Swift runtime for macOS, OahuRuntime.xcframework.zip and OahuSwiftUI.xcframework.zip,
# for AdamE.Oahu.macOS.targets, which runs it when the folder KEY in EXTRACTED holds no file named complete.
#
# Usage: oahu-extract-runtime.sh ARCHIVES EXTRACTED KEY
#
# ARCHIVES is the folder of the two archives, and KEY the name of their contents. Afterwards EXTRACTED/KEY holds both
# XCFrameworks and the file complete.
#
# Two builds of one project can run this at the same time, and either can be ended at any point. So everything is
# extracted into a new folder of this run's own, .extracting.XXXXXX in EXTRACTED, and only the whole of it, with the file
# complete already in it, is renamed to KEY, in one step. The rename fails where another build's folder is already, whose
# contents are then the same.
#
# A folder KEY that is not complete, which this script never leaves and a Clean that could not delete it does, stays
# where it is: the script moves what it holds out of it, and the rename then replaces the empty folder, in the same one
# step. So no run takes the folder from under the name KEY, and none moves or empties a complete one, also when two runs
# find the folder at the same time. A folder that cannot be emptied is an error, which names it.
#
# Each run that extracts then removes what else is in EXTRACTED and was last used more than an hour ago: the folders of
# other archives, as of the package's last version, and what a run that was killed left. A folder's last use is the date
# of its file complete, which AdamE.Oahu.macOS.targets sets to now in each build that takes the folder, before the build
# reads it; what has no such file has its own date. An hour, and not all of it, because another build that is running
# now may use a folder of its own there, as one of another configuration with another version of the package: it keeps
# its folder for an hour from when it took it, however long ago that folder was extracted. A folder that is still wanted
# and that no build took in that hour is extracted again by its next build. What is removed is renamed into this run's
# folder first, so no folder is ever partly there under its key. The date is read and the folder renamed in two steps,
# so a build that takes a folder between them, after an hour in which none did, finds it gone.
set -uo pipefail
if (( $# != 3 )); then
    echo 'Usage: oahu-extract-runtime.sh ARCHIVES EXTRACTED KEY' >&2
    exit 2
fi
# Without its last slash, so that the paths below are as find prints them.
archives=${1%/} extracted=${2%/} key=$3
# From the root, as one of the moves below is made from inside another folder.
[[ $extracted == /* ]] || extracted=$PWD/$extracted

fail() {
    echo "$1"
    exit 1
}

mkdir -p "$extracted" || fail "Could not make the folder $extracted."
work=$(mktemp -d "$extracted/.extracting.XXXXXX") || fail "Could not make a folder in $extracted."
trap 'rm -rf "$work"' EXIT
mkdir "$work/$key" "$work/removed" "$work/incomplete" || fail "Could not make a folder in $work."
for name in OahuRuntime.xcframework OahuSwiftUI.xcframework; do
    ditto -x -k "$archives/$name.zip" "$work/$key" || fail "ditto could not extract $archives/$name.zip."
    [[ -f $work/$key/$name/Info.plist ]] || fail "The archive $archives/$name.zip holds no $name/Info.plist."
done
touch "$work/$key/complete" || fail "Could not write $work/$key/complete."

# The subshell works inside the folder that has the name KEY now, so it tests and empties that folder and no other. By a
# path through EXTRACTED it would take the files of a complete folder, which another run can put there after the test.
(
    cd "$extracted/$key" 2> /dev/null && [[ ! -e complete ]] &&
        find . -mindepth 1 -maxdepth 1 -exec mv {} "$work/incomplete/" \;
)

# With a slash after the target, mv moves the folder into EXTRACTED under its own name: it replaces an empty folder of
# that name, and fails if a folder with files has it. With the folder's own path as the target, it would move the folder
# into that one.
if ! message=$(mv "$work/$key" "$extracted/" 2>&1) && [[ ! -e $extracted/$key/complete ]]; then
    fail "Could not move the extracted frameworks to $extracted/$key: $message"
fi

find "$extracted" -mindepth 1 -maxdepth 1 ! -name "$key" ! -path "$work" -print0 |
    while IFS= read -r -d '' entry; do
        used=$entry
        [[ -e $entry/complete ]] && used=$entry/complete
        if [[ -n $(find "$used" -maxdepth 0 -mmin +60) ]]; then
            mv "$entry" "$work/removed/"
        fi
    done || true

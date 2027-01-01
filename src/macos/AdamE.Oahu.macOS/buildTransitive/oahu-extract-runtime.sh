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
# contents are then the same. A folder KEY that is not complete, which this script never leaves, is moved out of the way.
#
# Each run that extracts then removes what else is in EXTRACTED and is more than an hour old: the folders of other
# archives, as of the package's last version, and what a run that was killed left. An hour, and not all of it, because
# another build that is running now may use a folder of its own there. A folder that is still wanted, as by another
# configuration with another version of the package, is extracted again by its next build. What is removed is renamed into
# this run's folder first, so no folder is ever partly there under its key.
set -uo pipefail
if (( $# != 3 )); then
    echo 'Usage: oahu-extract-runtime.sh ARCHIVES EXTRACTED KEY' >&2
    exit 2
fi
# Without its last slash, so that the paths below are as find prints them.
archives=${1%/} extracted=${2%/} key=$3

fail() {
    echo "$1"
    exit 1
}

mkdir -p "$extracted" || fail "Could not make the folder $extracted."
work=$(mktemp -d "$extracted/.extracting.XXXXXX") || fail "Could not make a folder in $extracted."
trap 'rm -rf "$work"' EXIT
mkdir "$work/$key" "$work/removed" || fail "Could not make a folder in $work."
for name in OahuRuntime.xcframework OahuSwiftUI.xcframework; do
    ditto -x -k "$archives/$name.zip" "$work/$key" || fail "ditto could not extract $archives/$name.zip."
    [[ -f $work/$key/$name/Info.plist ]] || fail "The archive $archives/$name.zip holds no $name/Info.plist."
done
touch "$work/$key/complete" || fail "Could not write $work/$key/complete."

# With a slash after the target, mv moves the folder into EXTRACTED under its own name, and fails if a folder with files has
# that name; with the folder's own path as the target, it would move the folder into that one.
if [[ -e $extracted/$key && ! -e $extracted/$key/complete ]]; then
    mv "$extracted/$key" "$work/removed/"
fi
if ! message=$(mv "$work/$key" "$extracted/" 2>&1) && [[ ! -e $extracted/$key/complete ]]; then
    fail "Could not move the extracted frameworks to $extracted/$key: $message"
fi

find "$extracted" -mindepth 1 -maxdepth 1 ! -name "$key" ! -path "$work" -mmin +60 -exec mv {} "$work/removed/" \; || true

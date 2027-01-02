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
# find the folder at the same time. A folder that cannot be emptied is an error, which names it. So is a file under the
# name KEY, and a link there to anything but a complete folder: the script leaves both as they are, and what the link
# leads to.
#
# A folder of other archives, as of another version of the package, stays, whatever its age, until Clean removes it: a
# build of another configuration with another version of the package may be using one, and nothing here could tell.
#
# A run that was killed leaves its .extracting folder, which no build reads. That stays too, whatever its age, until Clean
# removes it: nothing here could tell it from the folder of a run that is extracting now and stood still for that long, as
# on a Mac that slept.
#
# A run whose folder is deleted under it, as by a Clean at the same time, is an error, which names the folder: it gives
# KEY nothing, and the next build extracts again.
set -uo pipefail
if (( $# != 3 )); then
    echo 'Usage: oahu-extract-runtime.sh ARCHIVES EXTRACTED KEY' >&2
    exit 2
fi
# Without their last slash, so that the messages below name each path with single slashes.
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
mkdir "$work/$key" "$work/incomplete" || fail "Could not make a folder in $work."
for name in OahuRuntime.xcframework OahuSwiftUI.xcframework; do
    ditto -x -k "$archives/$name.zip" "$work/$key" || fail "ditto could not extract $archives/$name.zip."
    [[ -f $work/$key/$name/Info.plist ]] || fail "The archive $archives/$name.zip holds no $name/Info.plist."
done
# Both once more, after the last: where the folder was deleted under this run, as by a Clean at the same time, ditto made
# it again for the archive it was at, and the folder holds that XCFramework alone.
for name in OahuRuntime.xcframework OahuSwiftUI.xcframework; do
    [[ -f $work/$key/$name/Info.plist ]] || fail "The folder $work was deleted while the archives were extracted into it."
done
touch "$work/$key/complete" || fail "Could not write $work/$key/complete."

# The subshell works inside the folder that has the name KEY now, so it tests and empties that folder and no other. By a
# path through EXTRACTED it would take the files of a complete folder, which another run can put there after the test.
# It empties the folder only where that is EXTRACTED's own entry KEY: under a link of that name it would be inside the
# folder the link leads to, whose files are not the runtime's. The rename below then fails, and names KEY.
(
    cd "$extracted/$key" 2> /dev/null && [[ $(pwd -P) == "$(cd "$extracted" && pwd -P)/$key" && ! -e complete ]] &&
        find . -mindepth 1 -maxdepth 1 -exec mv {} "$work/incomplete/" \;
)

# With a slash after the target, mv moves the folder into EXTRACTED under its own name: it replaces an empty folder of
# that name, and fails if a folder with files has it. With the folder's own path as the target, it would move the folder
# into that one.
if ! message=$(mv "$work/$key" "$extracted/" 2>&1) && [[ ! -e $extracted/$key/complete ]]; then
    fail "Could not move the extracted frameworks to $extracted/$key: $message"
fi

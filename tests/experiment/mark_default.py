"""Distinguish the default planner from the isolated fixture on a newly created simulator."""

import json
from pathlib import Path
import subprocess
import sys
import time


def mark(root, marked):
    files = list(root.rglob("test-*.json"))
    if len(files) != 1:
        return marked, False
    fixture, = files
    # Read the simulator test's own snapshot. Never modify the file under test.
    doc = json.loads(fixture.read_bytes())
    task, = [row for row in doc["Home"] if row["Key"] == "home-seedlings"]
    edited = task["Title"] == "Choose seedlings draft" and task["Minutes"] == 75 and task["Favorite"]
    if not marked:
        task["Title"] = "Default store control"
        # Refuse to overwrite anything. This file can be opened only on the default path.
        with fixture.with_name("planner.json").open("x") as output:
            json.dump(doc, output)
        print("Marked default sibling after first snapshot", flush=True)
    return True, edited


def main(root, log):
    with log.open("w") as output:
        test = subprocess.Popen(["bash", "tests/ios/ReferenceApp/run.sh", "--installed",
                                 "-only-testing:ReferenceAppTests/ReferenceAppTests/testAdaptiveEditorAndSession"],
                                stdout=output, stderr=subprocess.STDOUT)
        marked = edited = False
        try:
            while test.poll() is None:
                if not edited:
                    marked, edited = mark(root, marked)
                    if edited:
                        print("Edited fixture observed on disk", flush=True)
                time.sleep(0.25)
        finally:
            result = test.wait()
    print("Marker created", marked, "edited fixture seen before exit", edited)
    return result or int(not marked or not edited)


if __name__ == "__main__":
    sys.exit(main(Path(sys.argv[1]), Path(sys.argv[2])))

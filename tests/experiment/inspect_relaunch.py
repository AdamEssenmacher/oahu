"""Only report test outcome, source line, fixed labels and comparisons against the sample fixture."""

import json
from pathlib import Path
import re
import sys


def inspect(log, root):
    passed = bool(re.search(r"^Test Case .* testAdaptiveEditorAndSession\]' passed \(", log, re.M))
    print("XCTest passed", passed)
    for event in re.finditer(r"t =\s+([\d.]+)s\s+(Launch|Terminate|Activate) com\.adamessenmacher\.oahu\.referenceapp(?::(\d+))?", log):
        print("APP", event[1], event[2], event[3] or "-")
    for line in re.finditer(r"ReferenceAppTests.swift:(\d+): error: .*?testAdaptiveEditorAndSession\] : ([^\n]*)", log):
        print("Failed line", line[1], "missing button", "No matches found" in line[2])
    # A failed query can include the hierarchy XCTest saw. Missing text is inconclusive.
    _, marker, tail = log.partition("No matches found for Elements matching predicate")
    if marker and "from input {" in tail:
        block = tail.split("from input {", 1)[1].split("}", 1)[0]
        for name in ("Choose seedlings", "Choose seedlings draft", "Default store control",
                     "Prepare the soil", "Garden", "Field guide"):
            print("Mentioned by failed query", name, f"'{name}'" in block or f'"{name}"' in block)
    paths = list(root.rglob("test-*.json"))
    print("Fixture count", len(paths), "pending temp file", any(root.rglob("test-*.json.tmp")))
    if len(paths) != 1:
        return False
    try:
        home = json.loads(paths[0].read_bytes())["Home"]
        task, = [row for row in home if row["Key"] == "home-seedlings"]
        checks = (task["Title"] == "Choose seedlings draft", task["Minutes"] == 75, task["Favorite"] is True)
    except (ValueError, KeyError, TypeError, OSError):
        print("Could not verify the expected Home row")
        return False
    print("Saved edited title, 75 minutes and favorite", *checks)
    return passed and all(checks)


if __name__ == "__main__":
    sys.exit(0 if inspect(Path(sys.argv[1]).read_text(errors="replace"), Path(sys.argv[2])) else 1)

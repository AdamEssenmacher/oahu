"""Only output recognized events from the sample app, ordered by UTC milliseconds."""
from pathlib import Path
import re
import sys


def report(root):
    records = []
    for name in ("managed.log", "row.log"):
        for path in root.rglob(name):
            for line in path.read_text().splitlines():
                if re.fullmatch(r"\d{13} \d+ (?:connect|open|decoded|replaced|board|source|row) [a-zA-Z0-9 =]+", line):
                    records.append(line)
    for line in sorted(records, key=lambda record: record.split()[0]):
        print("TRACE", line)
    return any(" source " in line for line in records) and any(" row " in line for line in records)


if __name__ == "__main__":
    sys.exit(0 if report(Path(sys.argv[1])) else 1)

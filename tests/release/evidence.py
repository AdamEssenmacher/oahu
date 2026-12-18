"""Prepare a blank manual checklist. Observations must be entered by the tester."""
import json
import sys

from promote import CHECKS


def phone(configuration):
    return dict(date="", model="", os="", physical=False, release=configuration, defects=[],
                checks={key: {"pass": False, "observation": ""} for key in CHECKS})


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("Usage: evidence.py MANIFEST_SHA256")
    print(json.dumps(dict(manifest=sys.argv[1], iPhone=phone("Native AOT"),
                          Android=phone("CoreCLR ReadyToRun")), indent=2))

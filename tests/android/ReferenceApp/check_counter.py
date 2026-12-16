"""Exercise the installed Release APK through the emulator's accessibility tree."""

import re
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

package = "com.adamessenmacher.referenceapp"
if len(sys.argv) != 2 or not re.fullmatch(r"emulator-\d+", sys.argv[1]):
    sys.exit("Usage: check_counter.py emulator-PORT")


def adb(*args):
    return subprocess.check_output(["adb", "-s", sys.argv[1], *args], timeout=20, text=True)


def wait_for(label):
    deadline = time.monotonic() + 15
    while time.monotonic() < deadline:
        tree = adb("exec-out", "uiautomator", "dump", "/dev/tty")
        if "</hierarchy>" not in tree:
            time.sleep(0.3)
            continue
        root = ET.fromstring(tree.split("</hierarchy>")[0] + "</hierarchy>")
        for node in root.iter("node"):
            if node.get("package") == package and node.get("text") == label:
                return node
    sys.exit(f"Expected {label!r} in {package}")


def tap(label):
    node = wait_for(label)
    left, top, right, bottom = map(int, re.findall(r"-?\d+", node.attrib["bounds"]))
    adb("shell", "input", "tap", str((left + right) // 2), str((top + bottom) // 2))


activity = adb("shell", "cmd", "package", "resolve-activity", "--brief", package).splitlines()[-1]
if not activity.startswith(package + "/"):
    sys.exit("Install the reference APK first")
adb("shell", "am", "start", "-S", "-W", "-n", activity)
wait_for("Explore")
tap("Counter")
wait_for("41")
tap("Increment")
wait_for("42")
adb("shell", "input", "keyevent", "BACK")
tap("Counter")
wait_for("42")
tap("Reset")
wait_for("41")
adb("shell", "input", "keyevent", "BACK")
wait_for("Explore")
print("PASS Explore → 41 → 42 → Back → reopen at 42 → Reset to 41 → Explore")

"""Exercise the installed Release APK through the emulator's accessibility tree."""

import re
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

package = "com.adamessenmacher.referenceapp"
if len(sys.argv) != 2 or not re.fullmatch(r"emulator-\d+", sys.argv[1]):
    sys.exit(f"Usage: {sys.argv[0]} emulator-PORT")


def adb(*args):
    return subprocess.check_output(["adb", "-s", sys.argv[1], *args], timeout=20, text=True)


def screen():
    tree = adb("exec-out", "uiautomator", "dump", "/dev/tty")
    if "</hierarchy>" not in tree:
        return []
    root = ET.fromstring(tree.split("</hierarchy>")[0] + "</hierarchy>")
    return [node for node in root.iter("node") if node.get("package") == package]


def wait_for(label):
    deadline = time.monotonic() + 15
    while time.monotonic() < deadline:
        for node in screen():
            if node.get("text") == label:
                return node
        time.sleep(0.3)
    sys.exit(f"Expected {label!r} in {package}")


def tap(label):
    tap_node(wait_for(label))


def tap_node(node):
    left, top, right, bottom = map(int, re.findall(r"-?\d+", node.attrib["bounds"]))
    adb("shell", "input", "tap", str((left + right) // 2), str((top + bottom) // 2))


def launch():
    activity = adb("shell", "cmd", "package", "resolve-activity", "--brief", package).splitlines()[-1]
    if not activity.startswith(package + "/"):
        sys.exit("Install the reference APK first")
    adb("shell", "am", "start", "-S", "-W", "-n", activity)
    wait_for("Explore")


def button(nodes, label, enabled=True):
    for node in nodes:
        if node.get("clickable") == "true" and any(child.get("text") == label for child in node.iter()):
            if (node.get("enabled") == "true") != enabled:
                raise AssertionError(f"Expected {label} enabled={enabled}")
            return node
    raise AssertionError(f"Missing control {label}")


def check_selected(nodes, label):
    # A selected Material navigation item need not advertise another click action.
    for node in nodes:
        if node.get("selected") == "true" and any(child.get("text") == label for child in node.iter()):
            return
    raise AssertionError(f"Expected {label} selected")

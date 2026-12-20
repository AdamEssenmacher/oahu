"""Exercise the installed Release APK through the emulator's accessibility tree."""

import os
import re
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

package = "com.adamessenmacher.referenceapp"
if len(sys.argv) != 2 or not re.fullmatch(r"emulator-\d+", sys.argv[1]):
    sys.exit(f"Usage: {sys.argv[0]} emulator-PORT")


def adb(*args):
    return subprocess.check_output(["adb", "-s", sys.argv[1], *args], timeout=60, text=True)


def screen():
    # During a window transition Android may briefly have no root. Only repeat
    # the observation. An input event must always be sent exactly once.
    deadline = time.monotonic() + 10
    while True:
        nodes = read_window()
        if nodes or time.monotonic() >= deadline:
            return nodes


def keep(tree):
    # check.sh names the file and keeps it when the check fails: the last tree the check read is what it saw
    # when it gave up, before any display setting it restores on the way out. Only a tree is kept, without the
    # reader's own output around it, so a read that found none leaves the one before. A file that cannot be
    # written keeps nothing and does not stop the check.
    last = os.environ.get("REFERENCE_LAST_SCREEN")
    if last:
        try:
            with open(last, "w", encoding="utf-8") as file:
                file.write(tree)
        except OSError:
            pass


# On the API 36 emulator Android's "System UI isn't responding" dialog can cover the app from before the first check,
# and it stays until a button is pressed even after System UI answers again (#1004). Every uiautomator read passes it,
# so each check's first read gets past it and so does one that finds it later. Wait is pressed rather than Close app:
# Wait only dismisses the dialog, while Close app kills System UI, whose restart redraws the bars and insets on a runner
# that is already slow. If System UI is still stuck, Android shows the dialog again and a later read presses again, up
# to system_ui_waits times in one check; after that the check fails with its own message.
#
# The rule between presses: after a press, Wait is not pressed again until system_ui_settle seconds have passed,
# however the reads in between end (no tree, an empty tree, the dialog with Wait not yet pressable, an exception, or
# a caller's retry), so a second tap cannot land on the app as the dialog leaves. Only a read that shows a screen
# without the dialog clears the time of the last press. Both the time and the count belong to the module, so a check,
# which is its own process, starts with neither.
system_ui_title = "System UI isn't responding"
system_ui_waits = 3
system_ui_settle = 5
system_ui_pressed = 0
system_ui_pressed_at = None


def system_ui_wait(root):
    # Only Android's own dialog for System UI: the title, Close app and Wait by resource id, all of package android.
    # Returns its Wait button, pressable or not, or None when the tree is not that dialog. Any other dialog, the app's
    # own included, is left alone and reads as it did before.
    ids = {node.get("resource-id"): node for node in root.iter("node") if node.get("package") == "android"}
    title = ids.get("android:id/alertTitle")
    if title is not None and title.get("text") == system_ui_title and "android:id/aerr_close" in ids:
        return ids.get("android:id/aerr_wait")
    return None


def press_wait(wait):
    global system_ui_pressed, system_ui_pressed_at
    if system_ui_pressed >= system_ui_waits:
        sys.exit(f"Android's {system_ui_title!r} dialog still covers the app after Wait was pressed "
                 f"{system_ui_pressed} times in this check")
    system_ui_pressed += 1
    # One line each time, in the check's output and the job's log, so a run shows how often it happened.
    print(f"Pressed Wait on Android's {system_ui_title!r} dialog "
          f"({system_ui_pressed} of at most {system_ui_waits} in this check)", file=sys.stderr, flush=True)
    system_ui_pressed_at = time.monotonic()
    tap_node(wait)


def read_window():
    global system_ui_pressed_at
    while True:
        root = read_tree()
        if root is None or next(root.iter("node"), None) is None:
            # Nothing was seen, so the dialog may still be leaving: the time of the last press stands.
            return []
        wait = system_ui_wait(root)
        if wait is None:
            system_ui_pressed_at = None
            return [node for node in root.iter("node") if node.get("package") == package]
        if wait.get("clickable") != "true":
            # The dialog is up but its Wait cannot be pressed yet: like a read that saw nothing.
            return []
        if system_ui_pressed_at is None or time.monotonic() - system_ui_pressed_at >= system_ui_settle:
            press_wait(wait)
        time.sleep(0.5)


def read_tree():
    if os.environ.get("OAHU_API28_READER") == "1":
        reply = adb("shell", "am", "instrument", "-w", "com.adamessenmacher.testreader/.Snapshot")
        start = reply.find("<hierarchy")
        if start < 0:
            raise AssertionError("Missing API 28 instrumentation snapshot")
        tree = reply[start:]
        if tree.startswith("<hierarchy />"):
            keep("<hierarchy />")
            return None
    else:
        tree = adb("exec-out", "uiautomator", "dump", "/dev/tty")
    if "</hierarchy>" not in tree:
        return None
    tree = tree.split("</hierarchy>")[0] + "</hierarchy>"
    keep(tree)
    return ET.fromstring(tree)


def wait_for(label):
    deadline = time.monotonic() + 45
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


def settled(label):
    # After a resize or a scroll the app can still be moving a control when a read finds it, and a slow read can
    # catch it part way. Only the reading repeats: the node is returned once two reads in a row place it the same,
    # and the caller sends its one input from the second.
    deadline = time.monotonic() + 45
    seen = previous = None
    while time.monotonic() < deadline:
        node = next((node for node in screen() if node.get("text") == label), None)
        bounds = None if node is None else node.get("bounds")
        if bounds is not None and bounds == previous:
            return node
        seen = seen or bounds
        previous = bounds
        time.sleep(0.3)
    sys.exit(f"Expected {label!r} to stay in place in {package}" if seen else f"Expected {label!r} in {package}")


def reveal(label):
    # A label below the fold has no node. When it is missing, send one swipe up the first scrolling panel, as the iOS
    # tests swipe when a control is not hittable. With no panel nothing is sent, and the caller's wait gives the usual
    # message.
    nodes = screen()
    if any(node.get("text") == label for node in nodes):
        return
    panel = next((node for node in nodes if node.get("scrollable") == "true"), None)
    if panel is None:
        return
    left, top, right, bottom = map(int, re.findall(r"-?\d+", panel.get("bounds")))
    x = str((left + right) // 2)
    adb("shell", "input", "swipe", x, str(bottom - 20), x, str(top + 20), "500")


def launch(*extras, planner="memory", expected="Explore"):
    activity = adb("shell", "cmd", "package", "resolve-activity", "--brief", package).splitlines()[-1]
    if not activity.startswith(package + "/"):
        sys.exit("Install the reference APK first")
    adb("shell", "am", "start", "-S", "-W", "-n", activity, "--es", "oahu.planner", planner, *extras)
    wait_for(expected)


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


def open_task_link(key, after_tap=None):
    if not re.fullmatch(r"[A-Za-z0-9/-]+", key):
        raise ValueError("Expected a sample task path")
    # Resolve the BROWSABLE filter through Android. Limit dispatch to the sample on this emulator.
    command = ("am start -W -a android.intent.action.VIEW -c android.intent.category.BROWSABLE "
               f"-d oahu-reference://task/{key} -p {package} --es oahu.planner memory")
    if after_tap is not None:
        # Send the intent on-device immediately after tapping Save, without waiting for UI idle.
        left, top, right, bottom = map(int, re.findall(r"-?\d+", after_tap.attrib["bounds"]))
        command = f"input tap {(left + right) // 2} {(top + bottom) // 2} && {command}"
    result = adb("shell", command)
    if "Status: ok" not in result:
        raise AssertionError(result)

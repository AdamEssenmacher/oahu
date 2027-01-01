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
# The rule between presses: after a press, Wait is not pressed again until system_ui_settle seconds have passed since
# the tap command returned or failed, so a second tap cannot land on the app as the dialog leaves. Each read ends in
# one of three ways:
#   the app:     a tree with nodes of the app's package and no node of package android that carries the dialog's
#                title or either of its button ids. Only this clears the time of the last press.
#   the dialog:  the full match of system_ui_wait(). Only this is pressed, and only once the time allows.
#   unknown:     anything else: no tree, an empty tree, a dialog without one of its parts or with Wait not yet
#                pressable, another window, or an exception. The time stands, nothing is pressed, and the caller gets
#                no nodes, as for a read that saw nothing.
# Both the time and the count belong to the module, so a check, which is its own process, starts with neither.
system_ui_title = "System UI isn't responding"
system_ui_buttons = {"android:id/aerr_close", "android:id/aerr_wait"}
system_ui_waits = 3
system_ui_settle = 5
system_ui_pressed = 0
system_ui_pressed_at = None


def system_ui_wait(root):
    # The full dialog: among nodes of package android, the title, Close app and a pressable Wait by resource id.
    # Returns its Wait button, or None for any other tree.
    ids = {node.get("resource-id"): node for node in root.iter("node") if node.get("package") == "android"}
    title, wait = ids.get("android:id/alertTitle"), ids.get("android:id/aerr_wait")
    if (title is not None and title.get("text") == system_ui_title and "android:id/aerr_close" in ids
            and wait is not None and wait.get("clickable") == "true"):
        return wait
    return None


def shows_app(root):
    # Positive evidence that the app is what the screen shows: some of its nodes, and no part of the dialog.
    if not any(node.get("package") == package for node in root.iter("node")):
        return False
    return not any(node.get("package") == "android"
                   and (node.get("text") == system_ui_title or node.get("resource-id") in system_ui_buttons)
                   for node in root.iter("node"))


def press_wait(wait):
    global system_ui_pressed, system_ui_pressed_at
    if system_ui_pressed >= system_ui_waits:
        sys.exit(f"Android's {system_ui_title!r} dialog still covers the app after Wait was pressed "
                 f"{system_ui_pressed} times in this check")
    system_ui_pressed += 1
    # One line each time, in the check's output and the job's log, so a run shows how often it happened.
    print(f"Pressed Wait on Android's {system_ui_title!r} dialog "
          f"({system_ui_pressed} of at most {system_ui_waits} in this check)", file=sys.stderr, flush=True)
    try:
        tap_node(wait)
    finally:
        # From when the tap was delivered, or may have been: a slow or failed command still counts as a press.
        system_ui_pressed_at = time.monotonic()


def read_window():
    global system_ui_pressed_at
    root = read_past_dialog()
    if root is None or not shows_app(root):
        return []
    system_ui_pressed_at = None
    return [node for node in root.iter("node") if node.get("package") == package]


def read_past_dialog():
    while True:
        root = read_tree()
        wait = None if root is None else system_ui_wait(root)
        if wait is None:
            return root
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


def resume_after_home(activity, pid):
    # The key command can return before Android even starts Home. Wait for the launcher's own window.
    resolved = adb("shell", "cmd", "package", "resolve-activity", "--brief",
                   "-a", "android.intent.action.MAIN", "-c", "android.intent.category.HOME")
    home, _, name = resolved.strip().split("\n")[-1].partition("/")
    if not home or not name:
        raise AssertionError(f"Could not resolve Home: {resolved!r}")
    adb("shell", "input", "keyevent", "HOME")
    deadline = time.monotonic() + 45
    while time.monotonic() < deadline:
        root = read_past_dialog()
        window = None if root is None else root.find("node")
        if window is not None and window.get("package") == home:
            break
        time.sleep(0.3)
    else:
        raise AssertionError(f"Expected Home ({home}) before resuming {package}")

    # Bring the existing launcher task forward, as tapping its launcher icon would.
    adb("shell", "am", "start", "-W", "-a", "android.intent.action.MAIN",
        "-c", "android.intent.category.LAUNCHER", "-f", "0x10200000", "-n", activity)
    if adb("shell", "pidof", package).strip() != pid:
        raise AssertionError("Process restarted on resume")


def showing(label, control, enabled=True):
    # One read of a sheet that is opening or expanding can lack a control the next one has (#1082). So once the label
    # shows, only the reading repeats until one read holds both, and that read decides the control's state.
    wait_for(label)
    deadline = time.monotonic() + 45
    while True:
        nodes = screen()
        labelled = any(node.get("text") == label for node in nodes)
        if labelled and has_button(nodes, control):
            button(nodes, control, enabled=enabled)
            return nodes
        if time.monotonic() >= deadline:
            break
        time.sleep(0.3)
    if not labelled:
        sys.exit(f"Expected {label!r} in {package}")
    raise AssertionError(f"Missing control {control}")


def has_button(nodes, label):
    return any(node.get("clickable") == "true" and any(child.get("text") == label for child in node.iter())
               for node in nodes)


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

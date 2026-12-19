"""Exercise a live gallery across rotation, resizing, Home and activity replacement."""

import re
import time

from emulator import adb, button, launch, package, screen, settled, tap, tap_node, wait_for
from text_entry import type_text


def window(*labels, landscape=False):
    deadline = time.monotonic() + 45
    while time.monotonic() < deadline:
        nodes = screen()
        if nodes:
            _, _, right, bottom = map(int, re.findall(r"-?\d+", nodes[0].get("bounds")))
            if (right > bottom) == landscape and set(labels) <= {n.get("text") for n in nodes}:
                return nodes
        time.sleep(0.3)
    raise AssertionError(f"Expected {labels} with landscape={landscape}")


def rotate(turn):
    adb("shell", "wm", "user-rotation", "lock", str(turn))


def resize(width, height):
    adb("shell", "wm", "size", f"{round(width * density)}x{round(height * density)}")


def resume():
    # Bring the existing launcher task forward, as tapping its launcher icon would.
    adb("shell", "input", "keyevent", "HOME")
    adb("shell", "am", "start", "-W", "-a", "android.intent.action.MAIN",
        "-c", "android.intent.category.LAUNCHER", "-f", "0x10200000", "-n", activity)
    if adb("shell", "pidof", package).strip() != pid:
        raise AssertionError("Process restarted on resume")


rotation = adb("shell", "wm", "user-rotation").strip().split()
original = re.search(r"Override size: (\d+x\d+)", adb("shell", "wm", "size"))
density = int(adb("shell", "wm", "density").split()[-1]) / 160
activity = adb("shell", "cmd", "package", "resolve-activity", "--brief", package).splitlines()[-1]
launch()
pid = adb("shell", "pidof", package).strip()
try:
    rotate(0)
    resize(360, 640)
    tap("Projects")
    tap("Field guide")
    tap("Check the proof")
    tap("Add to Favorites")
    tap("Edit task")
    nodes = window("Minutes: 60", "Save")
    tap_node(next(n for n in nodes if n.get("content-desc") == "Increase minutes"))
    wait_for("Minutes: 75")
    tap("Check the proof")
    # The keyboard once replaced the word as Enter committed it, so the field is checked after Enter, before rotating.
    type_text(screen, adb, " draft", prefix="Check the proof", commit="ENTER")
    rotate(1)
    button(window("Check the proof draft", "Save", landscape=True), "Save")
    resume()
    button(window("Check the proof draft", "Save", landscape=True), "Save")
    print("PASS dirty editor survived compact landscape and Home")
    rotate(0)
    window("Check the proof draft", "Minutes: 75")
    resize(960, 800)
    # The sheet can keep moving after the window widens, while the keyboard comes back. A tap from a tree read in that
    # time once opened nothing, so wait for the wide window and for Cancel to stay in place.
    window("Check the proof draft", "Minutes: 75", landscape=True)
    tap_node(settled("Cancel"))
    tap("Keep editing")
    window("Minutes: 75", "Check the proof draft", landscape=True)
    tap("Save")
    window("Duration: 75 min", "Check the proof draft", "Workspaces", landscape=True)
    tap("Favorites")
    tap("★  Check the proof draft")
    wait_for("Duration: 75 min")
    resize(360, 640)
    window("Check the proof draft", "Remove from Favorites")
    tap("Projects")
    window("Duration: 75 min", "Check the proof draft")
    print("PASS wide guard, save and two independent visits after narrowing")
    adb("shell", "input", "keyevent", "BACK")
    wait_for("Field guide")
    adb("shell", "input", "keyevent", "BACK")
    tap("Task inbox")
    tap("Hold next reply")
    wait_for("Release reply")
    rotate(3)
    # The busy row is below the fold on short landscape displays.
    nodes = window("Task inbox", landscape=True)
    if not any(n.get("text") == "Refreshing inbox" for n in nodes):
        panel = next(n for n in nodes if n.get("scrollable") == "true")
        left, top, right, bottom = map(int, re.findall(r"-?\d+", panel.get("bounds")))
        x = str((left + right) // 2)
        adb("shell", "input", "swipe", x, str(bottom - 20), x, str(top + 20), "500")
    window("Refreshing inbox", landscape=True)
    resume()
    rotate(0)
    window("Refreshing inbox", "Release reply")
    tap("Release reply")
    window("Completed refreshes: 1", "Review delivery 1")
    print("PASS held request survived reverse landscape and Home and completed once")
    # Clear the activity task without force-stopping the process.
    adb("shell", "am", "start", "-W", "-f", "0x10008000", "-n", activity, "--es", "oahu.planner", "memory")
    wait_for("Explore")
    tap("Favorites")
    wait_for("No favorites")
    tap("Projects")
    tap("Field guide")
    tap("Check the proof")
    window("Duration: 60 min", "Add to Favorites")
    if adb("shell", "pidof", package).strip() != pid:
        raise AssertionError("Expected a new activity in the same process")
    print("PASS replacement activity started a fresh gallery in the same process")
finally:
    adb("shell", "wm", "size", original.group(1) if original else "reset")
    adb("shell", "wm", "user-rotation", *rotation)

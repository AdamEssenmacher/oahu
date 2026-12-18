"""Keep workspace drafts isolated and follow an open visit through delete and undo."""

import re
import time

from emulator import adb, button, launch, screen, tap, tap_node, wait_for


def back():
    adb("shell", "input", "keyevent", "BACK")


def showing(label):
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline:
        nodes = screen()
        if any(n.get("text") == label for n in nodes):
            return nodes
        time.sleep(0.3)
    raise AssertionError(f"Expected {label}")


def title_field():
    return next(n for n in showing("Add") if n.get("class") == "android.widget.EditText")


launch()
tap("Projects")
tap("Field guide")
tap("New task")
tap_node(title_field())
adb("shell", "input", "text", "Check%sthe%sproof")
wait_for("Check the proof")
width, height = map(int, re.findall(r"(\d+)x(\d+)", adb("shell", "wm", "size"))[-1])
_, top, _, bottom = map(int, re.findall(r"\d+", wait_for("New task").get("bounds")))
x = str(width // 2)
adb("shell", "input", "swipe", x, str((top + bottom) // 2), x, str(height * 97 // 100), "400")
wait_for("Filters")
back()
tap("Studio")
tap("Home")
tap("Garden")
tap("New task")
button(showing("Add"), "Add", enabled=False)
tap("Cancel")
wait_for("Filters")
back()
tap("Home")
tap("Studio")
tap("Field guide")
tap("New task")
if title_field().get("text") != "Check the proof":
    raise AssertionError("Studio draft did not survive switching workspaces")
tap("Add")
print("PASS Home started blank and Studio retained its own draft")

matches = [n for n in showing("Filters") if n.get("text") == "Check the proof"]
if len(matches) != 2:
    raise AssertionError(f"Expected two identical titles, got {len(matches)}")
tap_node(matches[1])
tap("Add to Favorites")
tap("Favorites")
tap_node(next(n for n in showing("1 favorite") if n.get("content-desc") == "Actions for Check the proof"))
tap("Delete")
wait_for("No favorites")
tap("Projects")
wait_for("Task deleted")
tap("Favorites")
tap("Undo Delete")
wait_for("1 favorite")
tap("Projects")
wait_for("Remove from Favorites")
back()
labels = [n.get("text") for n in showing("Filters")]
if labels.count("Check the proof") != 1 or labels.count("★  Check the proof") != 1:
    raise AssertionError("Expected one favorite among the duplicate titles")
print("PASS deleting the starred duplicate retired the right visit, undo reconnected it")

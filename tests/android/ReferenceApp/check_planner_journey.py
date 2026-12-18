"""Follow one task from creation to deletion in one packed Android app process."""

import re
import time

from emulator import adb, check_selected, launch, package, screen, tap, tap_node, wait_for


def expect(*labels, absent=()):
    deadline = time.monotonic() + 45
    while time.monotonic() < deadline:
        nodes = screen()
        visible = {n.get("text") for n in nodes}
        if visible.issuperset(labels) and visible.isdisjoint(absent):
            return nodes
        time.sleep(0.3)
    raise AssertionError(f"Expected {labels} without {absent}, got {visible}")


def named(nodes, description):
    return next(n for n in nodes if n.get("content-desc") == description)


def bounds(node):
    return tuple(map(int, re.findall(r"-?\d+", node.get("bounds"))))


def event(*args):
    adb("shell", "input", *args)


def append_title(nodes, suffix):
    tap_node(next(n for n in nodes if n.get("class") == "android.widget.EditText"))
    event("keyevent", "KEYCODE_MOVE_END")
    event("text", suffix.replace(" ", "%s"))


def process():
    return adb("shell", "pidof", package).strip()


launch()
original = process()
width, height = map(int, re.findall(r"(\d+)x(\d+)", adb("shell", "wm", "size"))[-1])
title = "Night walk"
draft = title + " outside"
renamed = draft + " today"

tap("Projects")
tap("Field guide")
tap("New task")
append_title(expect("Add", "Cancel"), title)
tap("Add")
wait_for("Field guide")
tap(title)
tap("Schedule")
tap_node(named(expect("01:30 → 03:30 · 60 min"), "Increase minutes"))
wait_for("01:30 → 03:45 · 75 min")
event("keyevent", "BACK")
wait_for("Duration: 75 min")
print("PASS created Night walk and scheduled 75 minutes across the New York clock change")

tap("Edit task")
handle = named(expect("Minutes: 75", "Save"), "Drag handle")
left, top, right, bottom = bounds(handle)
x = str((left + right) // 2)
event("swipe", x, str((top + bottom) // 2), x, str(height // 8), "400")
expanded = expect("Minutes: 75", "Save")
if bounds(named(expanded, "Drag handle"))[1] >= top:
    raise AssertionError("The task sheet did not expand")
tap_node(named(expanded, "Increase minutes"))
tap("Fail next save")
append_title(expect("Minutes: 90"), " outside")
wait_for(draft)
tap("Save")
expect("Save failed. Your draft is here.", "Saved: Night walk · 75 min", draft, "Minutes: 90", "Retry")
tap("Retry")
expect(draft, "Duration: 90 min", "Add to Favorites", absent=("Retry",))
print("PASS failure preserved both saved values and both draft fields, Retry committed the draft")

tap("Add to Favorites")
wait_for("Remove from Favorites")
tap("Favorites")
wait_for("1 favorite")
tap("★  " + draft)
tap("Schedule")
wait_for("01:30 → 04:00 · 90 min")
event("keyevent", "BACK")
tap("Rename in place")
append_title(expect("Save title", draft), " today")
wait_for(renamed)
tap("Save title")
expect(renamed, "Remove from Favorites", absent=("Save title",))
tap("Projects")
check_selected(expect(renamed, "Remove from Favorites"), "Projects")
event("keyevent", "BACK")
row = "★  " + renamed
expect("Field guide", row, absent=("★  " + draft, draft))
print("PASS Favorites showed 90 minutes and its rename updated the open Projects detail and list")

tap("Filters")
tap("Favorites only")
tap("Done")
filtered = expect("Filters (1)", row, absent=("Check the proof", "Review illustrations", "Update references"))
_, top, _, bottom = bounds(next(n for n in filtered if n.get("text") == row))
y = str((top + bottom) // 2)
event("swipe", str(width * 3 // 4), y, str(width // 10), y, "300")
expect("No matching tasks", "Undo Delete", absent=(row,))
tap("Favorites")
check_selected(expect("Task deleted", absent=("Edit task", renamed)), "Favorites")
event("keyevent", "BACK")
expect("No favorites", absent=(row,))
if process() != original:
    raise AssertionError("The planner restarted during the journey")
print("PASS filtered swipe retired the other visit, Back reached empty Favorites in the same process")

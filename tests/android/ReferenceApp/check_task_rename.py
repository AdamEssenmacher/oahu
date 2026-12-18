"""Protect inline renames across system Back, Up and tab changes."""

from emulator import adb, button, launch, screen, tap, tap_node, wait_for


def event(*args):
    adb("shell", "input", *args)


def type_suffix(suffix):
    tap("Check the proof")
    event("keyevent", "KEYCODE_MOVE_END")
    event("text", "%s" + suffix)
    event("keyevent", "ENTER")
    wait_for("Check the proof " + suffix)


launch()
tap("Projects")
tap("Field guide")
tap("Check the proof")
tap("Add to Favorites")
tap("Rename in place")
wait_for("Save title")
button(screen(), "Save title", enabled=False)
type_suffix("draft")
event("keyevent", "BACK")
# The IME can consume the first Back before navigation receives it.
if any(n.get("text") == "Save title" for n in screen()):
    event("keyevent", "BACK")
tap("Keep editing")
print("PASS Back")
wait_for("Check the proof draft")
tap_node(next(n for n in screen() if n.get("content-desc") == "Navigate up"))
tap("Keep editing")
print("PASS Up")
tap("Favorites")
tap("Discard")
tap("★  Check the proof")
print("PASS system Back and Up kept the draft, discard continued to Favorites with the original title")
tap("Rename in place")
type_suffix("published")
tap("Save title")
wait_for("Rename in place")
tap("Projects")
wait_for("Check the proof published")
event("keyevent", "BACK")
wait_for("★  Check the proof published")
print("PASS inline rename updated the other visit and the starred row")

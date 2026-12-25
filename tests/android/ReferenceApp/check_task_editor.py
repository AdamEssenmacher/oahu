"""Drive the task editor through Material sheet gestures and the shared save phases."""

import re

from emulator import adb, button, launch, screen, settled, tap, tap_node, wait_for
from text_entry import type_text, wait_for_focus


def event(*args):
    adb("shell", "input", *args)


def named(nodes, description):
    return next(n for n in nodes if n.get("content-desc") == description)


def handle_y(nodes):
    _, top, _, bottom = map(int, re.findall(r"\d+", named(nodes, "Drag handle").get("bounds")))
    return (top + bottom) // 2


def drag(nodes, fraction):
    event("swipe", str(width // 2), str(handle_y(nodes)), str(width // 2), str(int(height * fraction)), "400")


def editor(minutes=60, enabled=False):
    wait_for(f"Minutes: {minutes}")
    nodes = screen()
    button(nodes, "Save", enabled=enabled)
    return nodes


launch()
tap("Projects")
tap("Field guide")
tap("Check the proof")
width, height = map(int, re.findall(r"(\d+)x(\d+)", adb("shell", "wm", "size"))[-1])
tap("Edit task")
drag(editor(), 0.97)
wait_for("Rename in place")
tap("Edit task")
nodes = editor()
drag(nodes, 0.12)
expanded = editor()
if handle_y(expanded) >= handle_y(nodes):
    raise AssertionError("Sheet did not expand")
tap("Cancel")
wait_for("Rename in place")
print("PASS clean swipe, expansion, disabled Save and clean Cancel")

tap("Edit task")
tap_node(named(editor(), "Increase minutes"))
drag(editor(75, True), 0.97)
tap("Keep editing")
editor(75, True)
tap("Cancel")
tap("Discard")
wait_for("Rename in place")
tap("Edit task")
nodes = editor()
print("PASS dirty swipe, keep editing, Cancel and discard restored 60 minutes")

event("keyevent", "BACK")
wait_for("Rename in place")
tap("Edit task")
tap_node(named(editor(), "Increase minutes"))
event("keyevent", "BACK")
tap("Keep editing")
editor(75, True)
event("tap", str(width // 2), str(height // 8))
tap("Keep editing")
editor(75, True)
print("PASS clean Back, dirty Back and outside tap")

tap("Fail next save")
tap("Check the proof")
type_text(screen, adb, " revised", prefix="Check the proof")
tap("Save")
wait_for("Save failed. Your draft is here.")
wait_for("Saved: Check the proof · 60 min")
wait_for("Check the proof revised")
wait_for("Minutes: 75")
tap("Retry")
wait_for("Duration: 75 min")
wait_for("Check the proof revised")
event("keyevent", "BACK")
tap("Check the proof revised")
tap("Edit task")
editor(75)
tap("Cancel")
wait_for("Rename in place")
print("PASS failed save retained both fields, retry updated the list and reopened at 75 minutes")

tap("Edit task")
editor(75)
tap("Check the proof revised")
# A key sent while the keyboard starts on a newly focused field can be lost, so the keys that empty it wait for focus.
wait_for_focus(screen, "Check the proof revised")
event("keycombination", "KEYCODE_CTRL_LEFT", "KEYCODE_A")
event("keyevent", "DEL")
event("keyevent", "ENTER")
nodes = editor(75)
if not any(n.get("class") == "android.widget.EditText" and not n.get("text") for n in nodes):
    raise AssertionError("Expected empty title")
tap("Cancel")
# The keyboard leaves as the dialog opens, and the dialog then moves down. A tap where it was closes it instead.
tap_node(settled("Discard"))
wait_for("Check the proof revised")
print("PASS empty title prevented Save but still required discard")

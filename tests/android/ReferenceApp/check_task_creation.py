"""Drive the native draft, filters and filtered swipe in the installed task list."""

import re

from emulator import adb, button, launch, screen, tap, tap_node, wait_for


def bounds(node):
    return tuple(map(int, re.findall(r"\d+", node.get("bounds"))))


def field(nodes):
    return next(n for n in nodes if n.get("class") == "android.widget.EditText")


def type_title(title):
    nodes = screen()
    button(nodes, "Add", enabled=False)
    tap_node(field(nodes))
    adb("shell", "input", "text", title.replace(" ", "%s"))


def check_draft(text):
    nodes = screen()
    if field(nodes).get("text") != text:
        raise AssertionError(f"Expected draft {text}")
    button(nodes, "Add")


launch()
tap("Projects")
tap("Field guide")
tap("New task")
type_title("Draft")
check_draft("Draft")
width, height = map(int, re.findall(r"(\d+)x(\d+)", adb("shell", "wm", "size"))[-1])
_, top, _, bottom = bounds(wait_for("New task"))
x = str(width // 2)
adb("shell", "input", "swipe", x, str((top + bottom) // 2), x, str(height * 97 // 100), "400")
tap("New task")
check_draft("Draft")
tap("Cancel")
tap("Keep editing")
check_draft("Draft")
tap("Cancel")
tap("Discard")
tap("New task")
type_title("Print copies")
tap("Add")
wait_for("Print copies")
print("PASS blank guard, swipe to keep draft, keep editing, discard and add")

tap("Filters")
tap("Favorites only")
tap("Cancel")
wait_for("Check the proof")
tap("Filters")
tap("Favorites only")
tap("Done")
wait_for("No matching tasks")
tap("Filters (1)")
tap("Favorites only")
tap("Done")
wait_for("Print copies")
print("PASS filter cancellation, apply, empty state and reset")

tap_node(field(screen()))
adb("shell", "input", "text", "COPIES")
tap("Edit")
nodes = screen()
if any(n.get("content-desc", "").startswith("Move ") or n.get("text") == "Check the proof" for n in nodes):
    raise AssertionError("Filtered results exposed a drag handle or unrelated row")
tap_node(button(nodes, "Done"))
_, top, _, bottom = bounds(wait_for("Print copies"))
y = str((top + bottom) // 2)
adb("shell", "input", "swipe", str(width * 3 // 4), y, str(width // 10), y, "300")
wait_for("No matching tasks")
tap_node(next(n for n in screen() if n.get("content-desc") == "Clear search"))
nodes = screen()
labels = [n.get("text") for n in nodes]
if "Print copies" in labels or not {"Check the proof", "Review illustrations", "Update references"} <= set(labels):
    raise AssertionError(f"Wrong survivors after filtered deletion: {labels}")
tap_node(button(nodes, "Undo Delete"))
tap("Print copies")
wait_for("Share task link")
print("PASS filtered swipe deleted the correct key, undo restored a live task")

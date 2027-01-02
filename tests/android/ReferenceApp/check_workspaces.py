"""Exercise the compact workspace menu, retained boards and native modal drawer."""

import re

from emulator import adb, check_selected, launch, screen, tap, tap_node, wait_for


def back():
    adb("shell", "input", "keyevent", "BACK")


def opened(selected):
    tap("Show workspaces")
    nodes = screen()
    check_selected(nodes, selected)
    return next(n for n in nodes if n.get("content-desc") == "Close workspaces")


def closed(selected):
    nodes = screen()
    labels = [n.get("text") for n in nodes]
    if "Workspaces" in labels or f"Active workspace: {selected}" not in labels:
        raise AssertionError(f"Expected closed drawer at {selected}, got {labels}")


launch()
tap("Projects")
tap("Studio")
tap("Home")
tap("Garden")
tap("Choose seedlings")
tap("Add to Favorites")
wait_for("Remove from Favorites")
tap("Favorites")
tap("★  Choose seedlings")
wait_for("Remove from Favorites")
tap("Projects")
wait_for("Remove from Favorites")
back()
# The gallery ignores a second Back that arrives before it has drawn the page the first one returned to.
wait_for("★  Choose seedlings")
back()
tap("Home")
tap("Studio")
wait_for("Field guide")
tap("Favorites")
wait_for("No favorites")
print("PASS compact menu, independent visits and workspace-scoped favorites")

tap("Explore")
tap("Workspace drawer")
close = opened("Studio")
left, top, right, bottom = map(int, re.findall(r"\d+", close.get("bounds")))
x, y = (left + right) // 2, (top + bottom) // 2
width, height = map(int, re.findall(r"(\d+)x(\d+)", adb("shell", "wm", "size"))[-1])
adb("shell", "input", "swipe", str(x), str(y), str(x - width // 10), str(y), "700")
wait_for("Home")
tap_node(close)
closed("Studio")
opened("Studio")
back()
closed("Studio")
opened("Studio")
adb("shell", "input", "tap", str(width * 95 // 100), str(height // 2))
closed("Studio")
opened("Studio")
adb("shell", "input", "swipe", str(x), str(y), str(width // 10), str(y), "500")
closed("Studio")
print("PASS short drag stayed open, Close, Back, scrim and long drag dismissed")

opened("Studio")
tap("Home")
closed("Home")
tap("Projects")
tap("Garden")
wait_for("★  Choose seedlings")
tap("Favorites")
wait_for("★  Choose seedlings")
tap("Explore")
opened("Home")
tap("Home")
closed("Home")
tap("Projects")
wait_for("★  Choose seedlings")
tap("Explore")
opened("Home")
tap("Studio")
tap("Projects")
wait_for("Field guide")
print("PASS drawer changed both tabs, same workspace retained the project visit, Explore stayed independent")

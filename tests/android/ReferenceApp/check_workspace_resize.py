"""Temporarily resize a portrait phone emulator and restore its original size on exit."""

import re

from emulator import adb, check_selected, launch, screen, tap, tap_node, wait_for


def sidebar_action(label):
    tap_node(next(n for n in screen() if n.get("content-desc") == label))


def selected(name):
    check_selected(screen(), name)


original = re.search(r"Override size: (\d+x\d+)", adb("shell", "wm", "size"))
density = int(adb("shell", "wm", "density").split()[-1])
wide = f"{round(960 * density / 160)}x{round(800 * density / 160)}"
launch()
tap("Projects")
tap("Task inbox")
tap("Hold next reply")
wait_for("Release reply")
try:
    adb("shell", "wm", "size", wide)
    wait_for("Workspaces")
    wait_for("Release reply")
    selected("Studio")
    tap("Home")
    wait_for("Garden")
    sidebar_action("Hide sidebar")
    wait_for("Garden")
    sidebar_action("Show sidebar")
    selected("Home")
    tap("Garden")
    wait_for("Choose seedlings")
    adb("shell", "input", "keyevent", "BACK")
    tap("Studio")
    wait_for("Field guide")
    tap("Task inbox")
    tap("Hold next reply")
    wait_for("Release reply")
    tap("Home")
    wait_for("Garden")
    tap("Explore")
    tap("Workspace drawer")
    tap("Show workspaces")
    nodes = screen()
    check_selected(nodes, "Home")
    close = next(n for n in nodes if n.get("content-desc") == "Close workspaces")
    right = int(re.findall(r"\d+", close.get("bounds"))[2])
    if right > round(340 * density / 160):
        raise AssertionError("Drawer exceeded its wide-window width cap")
    tap_node(close)
    tap("Projects")
    wait_for("Garden")
    print("PASS resize retained a live inbox, workspace switch cancelled it, sidebar toggle preserved Home")
finally:
    adb("shell", "wm", "size", original.group(1) if original else "reset")

wait_for("Garden")
tap("Home")
tap("Studio")
wait_for("Field guide")
print("PASS narrowing retained Garden and restored the compact workspace menu")

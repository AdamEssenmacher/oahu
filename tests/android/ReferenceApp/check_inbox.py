"""Exercise refresh ordering, pull, cancellation and task import in the installed app."""

import re
import time

from emulator import adb, button, launch, screen, tap, tap_node, wait_for


density = int(adb("shell", "wm", "density").split()[-1])
minimum = round(48 * density / 160)


def check_target(nodes, label, enabled=True):
    node = button(nodes, label, enabled)
    left, top, right, bottom = map(int, re.findall(r"-?\d+", node.get("bounds")))
    if min(right - left, bottom - top) < minimum:
        raise AssertionError(f"{label} is smaller than 48 dp: {node.get('bounds')}")


def open_inbox():
    launch()
    tap("Projects")
    tap("Task inbox")
    wait_for("Pull down to fetch a task.")


def check(delivery, successes, returned, *, busy=False, holding=False, offline=False):
    expected = {
        f"Completed refreshes: {successes}",
        f"Held calls returned: {returned}",
        "Release reply" if holding else "Hold next reply",
        "Retry" if offline else "Refresh inbox",
        f"Review delivery {delivery}" if delivery else "Pull down to fetch a task.",
    }
    deadline = time.monotonic() + 15
    while True:
        nodes = screen()
        labels = {n.get("text") for n in nodes}
        if expected <= labels and ("Refreshing inbox" in labels) == busy:
            break
        if time.monotonic() > deadline:
            raise AssertionError(f"Expected {expected} and busy={busy}, got {labels}")
    if ("Cancel" in labels) != busy or ("Inbox is offline." in labels) != offline:
        raise AssertionError(f"Unexpected cancellation or retry state: {labels}")
    if delivery:
        check_target(nodes, "Add to project", enabled=not busy)
    if busy:
        check_target(nodes, "Cancel")
    check_target(nodes, "Retry" if offline else "Refresh inbox")
    check_target(nodes, "Simulate offline")
    check_target(nodes, "Release reply" if holding else "Hold next reply")
    return nodes


open_inbox()
tap("Hold next reply")
nodes = check(None, 0, 0, busy=True, holding=True)
tap_node(button(nodes, "Refresh inbox"))
nodes = check(2, 1, 0, holding=True)
tap_node(button(nodes, "Release reply"))
nodes = check(2, 1, 1)
print("PASS delivery 2 won, releasing 1 resumed only its caller")

tap_node(button(nodes, "Simulate offline"))
nodes = check(2, 1, 1, offline=True)
tap_node(button(nodes, "Retry"))
nodes = check(4, 2, 1)
tap_node(button(nodes, "Add to project"))
check(None, 2, 1)
adb("shell", "input", "keyevent", "BACK")
tap("Field guide")
tap("Review delivery 4")
wait_for("Add to Favorites")
print("PASS offline retained 2, retry counted another success, imported 4 opened as a task")

open_inbox()
width, height = map(int, re.findall(r"(\d+)x(\d+)", adb("shell", "wm", "size"))[-1])
x = str(width // 2)
adb("shell", "input", "swipe", x, str(height // 4), x, str(3 * height // 4), "600")
nodes = check(1, 1, 0)
tap_node(button(nodes, "Hold next reply"))
nodes = check(1, 1, 0, busy=True, holding=True)
tap_node(button(nodes, "Cancel"))
nodes = check(1, 1, 1)
print("PASS pull fetched 1, explicit Cancel preserved it without a second success")

tap_node(button(nodes, "Hold next reply"))
check(1, 1, 1, busy=True, holding=True)
tap("Favorites")
wait_for("No favorites")
tap("Projects")
nodes = check(1, 1, 1)
tap_node(button(nodes, "Hold next reply"))
check(1, 1, 1, busy=True, holding=True)
adb("shell", "input", "keyevent", "BACK")
tap("Task inbox")
check(1, 0, 0)
print("PASS tab switch cancelled work and preserved the visit, Back reset counters but kept 1")

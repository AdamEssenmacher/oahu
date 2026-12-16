"""Exercise stable task identity through drag, multi-delete and undo across two visits."""

import re

from emulator import adb, button, launch, screen, tap, tap_node, wait_for


def center(node):
    left, top, right, bottom = map(int, re.findall(r"\d+", node.get("bounds")))
    return str((left + right) // 2), str((top + bottom) // 2)


def drag(start, end):
    adb("shell", "input", "swipe", *center(start), *center(end), "800")


def handle(nodes, name):
    return next(n for n in nodes if n.get("content-desc") == "Move " + name)


def order(*titles):
    nodes = screen()
    rows = [n.get("text") for n in nodes if n.get("text", "").removeprefix("★  ") in (proof, review, references)]
    if rows != list(titles):
        raise AssertionError(f"Expected {titles}, got {rows}")
    return nodes


proof, review, references = "Check the proof", "Review illustrations", "Update references"
starred, other = "★  " + proof, "★  " + review
launch()
tap("Projects")
tap("Field guide")
row = wait_for(proof)
drag(row, row)
wait_for("Share task link")
tap("Add to Favorites")
wait_for(starred)
tap("Favorites")
wait_for("1 favorite")
row = wait_for(starred)
drag(row, row)
wait_for("Share task link")
adb("shell", "input", "keyevent", "BACK")
tap(starred)
wait_for("Share task link")
tap("Projects")
tap("Edit")
nodes = order(starred, review, references)
button(nodes, "Delete selected", enabled=False)
drag(handle(nodes, proof), handle(nodes, references))
order(review, references, starred)
print("PASS long press, share actions in both lists and detail, keyed drag to last position")

tap("Done")
tap(review)
tap("Add to Favorites")
adb("shell", "input", "keyevent", "BACK")
tap("Favorites")
wait_for(proof)
tap("Projects")
tap("Edit")
tap(other)
tap(starred)
tap("Delete selected")
order(references)
tap("Favorites")
wait_for("Task deleted")
adb("shell", "input", "keyevent", "BACK")
wait_for("No favorites")
print("PASS both selected tasks removed, survivor retained, other visit showed deletion")

tap("Projects")
tap("Undo Delete")
order(other, references, starred)
tap("Favorites")
wait_for("2 favorites")
tap(starred)
tap("Remove from Favorites")
wait_for("Add to Favorites")
adb("shell", "input", "keyevent", "BACK")
wait_for("1 favorite")
tap("Projects")
order(other, references, proof)
print("PASS one undo restored both positions, favorites and a live detail")

tap("Edit")
nodes = screen()
tap_node(handle(nodes, proof))
tap("Move up")
order(other, proof, references)
tap("Done")
print("PASS move without a drag")

"""Locate the live Compose gesture target before sending one swipe."""

import re
import time


def bounds(node):
    return tuple(map(int, re.findall(r"-?\d+", node.get("bounds"))))


def inbox_pull(nodes):
    for panel in nodes:
        if panel.get("class") != "android.widget.ScrollView":
            continue
        for child in panel.iter():
            if child.get("text") == "Pull down to fetch a task.":
                left, top, right, bottom = bounds(panel)
                _, hint_top, _, hint_bottom = bounds(child)
                x = (left + right) // 2
                y = (hint_top + hint_bottom) // 2
                if top < y < (top + bottom) // 2:
                    return x, y, x, bottom - (bottom - top) // 10


def dismiss_task(nodes, title):
    # The edit row has the same title but only the normal card has a long click.
    for card in nodes:
        if card.get("long-clickable") != "true":
            continue
        for child in card.iter():
            if child.get("text") == title:
                left, top, right, bottom = bounds(card)
                start, _, end, _ = bounds(child)
                # Start within the title, clear of the trailing toggle.
                x = end - (end - start) // 10
                y = (top + bottom) // 2
                if (left + right) // 2 < x < right:
                    return x, y, left + (right - left) // 20, y


def swipe_when_ready(screen, adb, target):
    # A snapshot can catch navigation or a row replacement mid-animation.
    # Retry only the observation. Never send a second gesture to repair a failure.
    deadline = time.monotonic() + 45
    previous = None
    while time.monotonic() < deadline:
        points = target(screen())
        if points is not None and points == previous:
            adb("shell", "input", "swipe", *map(str, points), "700")
            return
        previous = points
        time.sleep(0.3)
    raise AssertionError("Expected a stable swipe target")

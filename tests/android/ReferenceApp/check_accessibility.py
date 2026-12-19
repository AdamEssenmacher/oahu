"""Exercise accessibility nodes at 200% text on a compact portrait emulator."""

import re

from emulator import adb, button, check_selected, launch, screen, tap, tap_node, wait_for
from search_delivery import wait_for_title_focus


def bounds(node):
    return tuple(map(int, re.findall(r"-?\d+", node.get("bounds"))))


def target(nodes, label):
    node = button(nodes, label)
    left, top, right, bottom = bounds(node)
    if min(right - left, bottom - top) < round(48 * density):
        raise AssertionError(f"Small touch target for {label}")
    return node


def back():
    adb("shell", "input", "keyevent", "BACK")
    wait_for("Explore")


def check():
    launch()
    check_selected(screen(), "Explore")
    tap("Counter")
    wait_for("41")
    nodes = screen()
    if not any(n.get("content-desc") == "Navigate up" for n in nodes):
        raise AssertionError("Missing navigation label")
    tap_node(target(nodes, "Increment"))
    wait_for("42")
    tap_node(target(screen(), "Reset"))
    wait_for("41")
    back()

    tap("Text editing")
    wait_for("Uppercase")
    nodes = screen()
    labels = ["Accept", "Uppercase", "Refuse", "Letters"]
    choices = [target(nodes, label) for label in labels]
    # Each word should fit on one line, with the group wrapping between choices.
    lines = [bounds(next(c for c in node.iter() if c.get("text") == label))
             for node, label in zip(choices, labels)]
    if len({top for _, top, _, _ in lines}) < 2 or any(b - t > 48 * density for _, t, _, b in lines):
        raise AssertionError("Policy labels did not reflow as whole words")
    tap_node(choices[1])
    nodes = screen()
    if [label for label in labels if button(nodes, label).get("checked") == "true"] != ["Uppercase"]:
        raise AssertionError("Expected exactly one checked policy")
    tap("Title")
    # As "abc\n" does in the iOS check, Enter saves while the field may still be settling "abc" to "ABC". So the keys go
    # once with no read between them and are never typed again: a title that settles wrong is saved wrong and fails.
    # Only focus is waited for first, as the editing check does.
    wait_for_title_focus(screen)
    adb("shell", "input", "text", "abc")
    adb("shell", "input", "keyevent", "ENTER")
    wait_for("Saved: ABC")
    back()

    tap("Password form")
    wait_for("Show password")
    nodes = screen()
    fields = [n for n in nodes if n.get("class") == "android.widget.EditText"]
    if len(fields) != 2 or any(n.get("password") != "true" for n in fields):
        raise AssertionError("Expected two secure inputs")
    wait_for("Password")
    wait_for("Confirm password")
    tap_node(target(nodes, "Show password"))
    tap("Hide password")
    adb("shell", "input", "swipe", str(width // 2), str(height * 3 // 4),
        str(width // 2), str(height // 3), "500")
    wait_for("Submit")
    button(screen(), "Submit", enabled=False)
    print("PASS 200% text, tab selection, counter, policy reflow, settled Save and secure fields")


density = int(adb("shell", "wm", "density").split()[-1]) / 160
width, height = round(360 * density), round(640 * density)
size = re.search(r"Override size: (\d+x\d+)", adb("shell", "wm", "size"))
scale = adb("shell", "settings", "get", "system", "font_scale").strip()
try:
    adb("shell", "wm", "size", f"{width}x{height}")
    adb("shell", "settings", "put", "system", "font_scale", "2.0")
    check()
finally:
    try:
        if scale == "null":
            adb("shell", "settings", "delete", "system", "font_scale")
        else:
            adb("shell", "settings", "put", "system", "font_scale", scale)
    finally:
        adb("shell", "wm", "size", size.group(1) if size else "reset")

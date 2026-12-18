"""Exercise Compose effect cancellation while the gallery retains the mounted model."""

from emulator import adb, button, launch, screen, tap, tap_node


def check(details, preview, returns, visible=False):
    nodes = screen()
    labels = [node.get("text") for node in nodes]
    for label in (f"Details: {details}", f"Preview: {preview}", f"Preview calls returned: {returns}"):
        if label not in labels:
            raise AssertionError(f"Expected {label}, got {labels}")
    button(nodes, "Finish details", enabled=details == "Loading")
    button(nodes, "Hide preview" if visible else "Show preview", enabled=preview != "Cleaning up")
    if ("Coastal trail" in labels) != (visible and preview == "Loaded"):
        raise AssertionError("Unexpected preview content")
    if ("Finish preview" in labels) != (visible and preview == "Loading"):
        raise AssertionError("Unexpected preview action")
    return nodes


def hide_while_loading():
    tap("Show preview")
    nodes = check("Loading", "Loading", 0, visible=True)
    tap_node(button(nodes, "Hide preview"))
    return check("Loading", "Cleaning up", 0)


launch()
tap("View cancellation")
check("Loading", "Idle", 0)
nodes = hide_while_loading()
print("PASS preview cleaning up, details still loading, no early return")

tap_node(button(nodes, "Finish details"))
nodes = check("Loaded", "Cancelled", 1)
tap_node(button(nodes, "Show preview"))
nodes = check("Loaded", "Loading", 1, visible=True)
tap_node(button(nodes, "Finish preview"))
nodes = check("Loaded", "Loaded", 2, visible=True)
tap_node(button(nodes, "Hide preview"))
check("Loaded", "Loaded", 2)
print("PASS cancellation settled, retry loaded Coastal trail, hiding completed work kept two returns")

adb("shell", "input", "keyevent", "BACK")
tap("View cancellation")
check("Loading", "Loaded", 0)
hide_while_loading()
adb("shell", "input", "keyevent", "BACK")
tap("View cancellation")
check("Loading", "Cancelled", 0)
print("PASS leaving during cleanup released the preview and reopening started a fresh details load")

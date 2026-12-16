"""Exercise managed acceptance, dependent controls and the derived summary on the installed APK."""

import re

from emulator import adb, launch, screen, tap, tap_node

lower = "Lower maximum to 30%"


def button(nodes, label, enabled=True):
    for node in nodes:
        if node.get("clickable") == "true" and any(child.get("text") == label for child in node.iter()):
            if (node.get("enabled") == "true") != enabled:
                raise AssertionError(f"Expected {label} enabled={enabled}")
            return node
    raise AssertionError(f"Missing control {label}")


def check(summary, allowed=True, maximum=100):
    nodes = screen()
    labels = [node.get("text") for node in nodes]
    if summary not in labels or ("Allow alerts" in labels) == allowed:
        raise AssertionError(f"Expected {summary}, allowed={allowed}. Got {labels}")
    enabled = summary != "Alerts off"
    if (button(nodes, "Alerts").get("checked") == "true") != enabled:
        raise AssertionError("Switch disagrees with the managed summary")
    sliders = [node for node in nodes if node.get("content-desc") == "Volume"]
    if not enabled:
        if sliders or "Delivery" in labels:
            raise AssertionError("Dependent controls still visible")
        return nodes
    _, volume, plays = summary.split(" · ")
    for label in [f"Volume: {volume}", f"Maximum: {maximum}%", f"Plays: {plays[:-1]}"]:
        if label not in labels:
            raise AssertionError(f"Missing {label}")
    button(nodes, lower, enabled=maximum > 30)
    button(nodes, "−", enabled=plays != "1x")
    button(nodes, "+", enabled=plays != "5x")
    if len(sliders) != 1:
        raise AssertionError("Expected one volume slider")
    return nodes


def drag(nodes, start, end):
    slider = next(node for node in nodes if node.get("content-desc") == "Volume")
    left, top, right, bottom = map(int, re.findall(r"-?\d+", slider.attrib["bounds"]))
    y = str((top + bottom) // 2)
    x1, x2 = (str(round(left + (right - left) * fraction)) for fraction in (start, end))
    adb("shell", "input", "swipe", x1, y, x2, y, "400")


launch()
tap("Dependent controls")
tap_node(button(check("Alerts off", allowed=False), "Alerts"))
tap_node(button(check("Alerts off", allowed=False), "Allow alerts"))
tap_node(button(check("Alerts off"), "Alerts"))
check("Daily · 50% · 1x")
print("PASS refusal, grant without enabling, initial values")

tap("Weekly")
tap("+")
nodes = check("Weekly · 50% · 2x")
drag(nodes, 0.5, 0.73)
volume = next(n.get("text") for n in screen() if n.get("text", "").startswith("Volume: "))
level = int(volume.removeprefix("Volume: ").removesuffix("%"))
if not (50 < level < 100 and level % 5 == 0):
    raise AssertionError(f"Expected rounded intermediate volume, got {level}")
nodes = check(f"Weekly · {level}% · 2x")
tap_node(button(nodes, lower))
nodes = check("Weekly · 30% · 2x", maximum=30)
# Start inside the track to avoid Android’s edge Back gesture.
drag(nodes, 0.8, 0.5)
nodes = check("Weekly · 15% · 2x", maximum=30)
print(f"PASS weekly delivery, plays, rounded drag to {level}%, clamp and rescaled slider")

for plays in range(3, 6):
    tap_node(button(nodes, "+"))
    nodes = check(f"Weekly · 15% · {plays}x", maximum=30)
tap_node(button(nodes, "−"))
nodes = check("Weekly · 15% · 4x", maximum=30)
tap_node(button(nodes, "Alerts"))
tap_node(button(check("Alerts off"), "Alerts"))
nodes = check("Weekly · 15% · 4x", maximum=30)
tap_node(button(nodes, "Reset"))
tap_node(button(check("Alerts off", allowed=False), "Allow alerts"))
tap("Alerts")
check("Daily · 50% · 1x")
print("PASS play bounds, decrement, hide and restore, reset and grant again")

"""Check the existing .NET settings model and both sides of a collection replacement."""

from emulator import adb, button, launch, screen, tap, tap_node


def check(daily, saved, devices, previous=None):
    nodes = screen()
    labels = [n.get("text") for n in nodes]
    if (button(nodes, "Daily digest").get("checked") == "true") != daily:
        raise AssertionError("Unexpected Daily digest switch state")
    button(nodes, "Save frequency", enabled=daily != saved)
    expected = "Saved daily digest" if saved else "Saved weekly digest"
    if expected not in labels:
        raise AssertionError(f"Missing {expected}")
    rows = labels[labels.index("Current devices") + 1:labels.index("Changes from outside the form")]
    if list(filter(None, rows)) != devices:
        raise AssertionError(f"Expected {devices}, got {rows}")
    descriptions = [s for s in labels if s.startswith("Previous: ")]
    if descriptions != ([] if previous is None else ["Previous: " + previous]):
        raise AssertionError(f"Unexpected previous devices {descriptions}")
    if ("Update previous devices" in labels) != (previous is not None):
        raise AssertionError("Previous device action disagrees with collection history")
    return nodes


personal = ["Personal phone", "Tablet"]
work = ["Desktop", "Work phone"]
updated = ["Desktop", "New phone", "New watch"]
old = "Old phone, Tablet, Old watch"

launch()
tap("Digest settings")
tap_node(button(check(False, False, personal), "Daily digest"))
tap_node(button(check(True, False, personal), "Save frequency"))
check(True, True, personal)
print("PASS weekly → unsaved daily → saved daily and command availability")

tap("Apply preset")
nodes = check(False, True, work, "Personal phone, Tablet")
tap_node(button(nodes, "Update previous devices"))
nodes = check(False, True, work, old)
tap_node(button(nodes, "Update current devices"))
nodes = check(False, True, updated, old)
tap_node(button(nodes, "Save frequency"))
check(False, False, updated, old)
print("PASS preset, detached previous devices, current rename and insert, saved weekly")

adb("shell", "input", "keyevent", "BACK")
tap("Digest settings")
check(False, False, updated, old)
tap("Apply preset")
check(True, False, personal, "Desktop, New phone, New watch")
print("PASS reopen and replace the collection again")

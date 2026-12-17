"""Drive the installed password example. Never print or persist the input or UI tree."""

from emulator import adb, launch, screen, tap, tap_node


def keys(*codes):
    adb("shell", "input", "keyevent", *codes)


def check(submit=False, reset=False, revealed=False, focus=None):
    nodes = screen()
    fields = [n for n in nodes if n.get("class") == "android.widget.EditText"]
    if len(fields) != 2 or any(n.get("password") != "true" for n in fields):
        raise AssertionError("Expected two secure input controls")
    if not reset and any(n.get("text") for n in fields):
        raise AssertionError("Inputs did not clear")
    if focus is not None:
        focused = [i for i, field in enumerate(fields) if field.get("focused") == "true"]
        if focused != focus:
            raise AssertionError(f"Expected focus {focus}, got {focused}")

    # Material exposes enabled on the clickable parent, even for a disabled button.
    def button(label, enabled):
        for node in nodes:
            if node.get("clickable") == "true" and any(child.get("text") == label for child in node.iter()):
                if (node.get("enabled") == "true") != enabled:
                    raise AssertionError(f"{label} should be {'enabled' if enabled else 'disabled'}")
                return node
        raise AssertionError(f"Missing {label}")

    button("Reset", reset)
    button("Submit", submit)
    return button("Hide password" if revealed else "Show password", True)


launch()
tap("Password form")
check()
tap("Password")
keys("KEYCODE_A", "KEYCODE_B", "KEYCODE_C")
check(reset=True, focus=[0])
keys("ENTER")
check(reset=True, focus=[1])
keys("KEYCODE_A", "KEYCODE_B")
check(reset=True, focus=[1])
keys("KEYCODE_D")
check(reset=True, focus=[1])
# Confirm the shorter value is still invalid before completing the match.
keys("DEL")
check(reset=True, focus=[1])
keys("KEYCODE_C")
check(submit=True, reset=True, focus=[1])
keys("ENTER")
show = check(submit=True, reset=True, focus=[])
print("PASS Next, incomplete and equal-length mismatched confirmation, match, Done without submit")

tap_node(show)
tap_node(check(submit=True, reset=True, revealed=True))
tap_node(check(submit=True, reset=True))
check(submit=True, reset=True, revealed=True)
tap("Submit")
check(focus=[])
print("PASS reveal, hide, reveal again and submit clears and conceals")

tap("Password")
keys("KEYCODE_A")
tap_node(check(reset=True))
check(reset=True, revealed=True)
tap("Reset")
check()
print("PASS reset with a single visible entry")

tap("Confirm password")
keys("KEYCODE_B")
check(reset=True, focus=[1])
tap("Password")
keys("KEYCODE_B")
tap_node(check(submit=True, reset=True))
check(submit=True, reset=True, revealed=True)
tap_node(next(n for n in screen() if n.get("content-desc") == "Navigate up"))
tap("Password form")
check()
print("PASS leaving and reopening clears entries and visibility")

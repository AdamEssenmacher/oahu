"""Drive the installed password example. Never print or persist the input or UI tree."""

import os

from emulator import adb, launch, screen, tap, tap_node
from password_form import wait_for_form

os.environ.pop("REFERENCE_LAST_SCREEN", None)


def key(code):
    adb("shell", "input", "keyevent", code)


def check(lengths=(0, 0), **expected):
    return wait_for_form(screen, lengths, **expected)


launch()
tap("Password form")
check()
tap("Password")
check(focus=[0])
for count, code in enumerate(("KEYCODE_A", "KEYCODE_B", "KEYCODE_C"), 1):
    key(code)
    check((count, 0), focus=[0])
key("ENTER")
check((3, 0), focus=[1])
for count, code in enumerate(("KEYCODE_A", "KEYCODE_B", "KEYCODE_D"), 1):
    key(code)
    check((3, count), focus=[1])
# Confirm the shorter value is still invalid before completing the match.
key("DEL")
check((3, 2), focus=[1])
key("KEYCODE_C")
check((3, 3), submit=True, focus=[1])
key("ENTER")
show = check((3, 3), submit=True, focus=[])
print("PASS Next, incomplete and equal-length mismatched confirmation, match, Done without submit")

tap_node(show)
tap_node(check((3, 3), submit=True, revealed=True))
tap_node(check((3, 3), submit=True))
check((3, 3), submit=True, revealed=True)
tap("Submit")
check(focus=[], submitted_lengths=(3, 3))
print("PASS reveal, hide, reveal again and submit clears and conceals")

tap("Password")
check(focus=[0])
key("KEYCODE_A")
tap_node(check((1, 0)))
check((1, 0), revealed=True)
tap("Reset")
check()
print("PASS reset with a single visible entry")

tap("Confirm password")
check(focus=[1])
key("KEYCODE_B")
check((0, 1), focus=[1])
tap("Password")
check((0, 1), focus=[0])
key("KEYCODE_B")
tap_node(check((1, 1), submit=True))
check((1, 1), submit=True, revealed=True)
tap_node(next(n for n in screen() if n.get("content-desc") == "Navigate up"))
tap("Password form")
check()
print("PASS leaving and reopening clears entries and visibility")

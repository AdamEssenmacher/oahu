"""Exercise the installed planner across a clock change and local calendar edits."""

import time

from emulator import adb, launch, reveal, screen, settled, tap, tap_node, wait_for


def control(description):
    return next(n for n in screen() if n.get("content-desc") == description)


def choose(description):
    tap_node(control(description))


def wait_for_hour(value, *, typing):
    # The dialog replaces the dial with an already-focused input. A dial label
    # may have the same text before the edit field is ready to accept keys.
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline:
        nodes = screen()
        mode = "Clock" if typing else "Keyboard"
        if not any(n.get("text") == mode for n in nodes):
            continue
        for node in nodes:
            if node.get("text") != value:
                continue
            if typing and node.get("class") == "android.widget.EditText" and node.get("focused") == "true":
                return
            if not typing and node.get("content-desc") == f"{int(value)} hours":
                return
    raise AssertionError(f"Expected hour {value} with typing={typing}")


def back():
    adb("shell", "input", "keyevent", "BACK")


def dates(*expected):
    actual = [n.get("text") for n in screen() if n.get("text", "").startswith("2026-")]
    if list(expected) != actual:
        raise AssertionError(f"Expected {expected}, got {actual}")


launch()
tap("Projects")
tap("Field guide")
tap("Check the proof")
tap("Schedule")
wait_for("01:30 → 03:30 · 60 min")
day = "2026-03-08"
tap("Due date")
dates(day, day, day)
tap("London")
wait_for("06:30 → 07:30 · 60 min")
dates(day, day, day)
choose("Increase minutes")
wait_for("06:30 → 07:45 · 75 min")
# The button is the column's last child. A taller bottom system bar can leave its label below the fold.
reveal("Set end to start")
tap_node(settled("Set end to start"))
wait_for("06:30 → 06:45 · 15 min")
back()
wait_for("Duration: 15 min")
tap("Schedule")
wait_for("01:30 → 01:45 · 15 min")
dates(day, day, day)
tap("Due date")
dates(day, day)
print("PASS spring transition, zone switch, duration, minimum, reopen and nullable day")

tap("Due date")
choose("Due date")
tap("Monday, March 9, 2026")
tap("OK")
wait_for("2026-03-09")
choose("Daily reminder")
choose("Select minutes")
choose("15 minutes")
tap("OK")
wait_for("09:15")
tap("London")
wait_for("06:30 → 06:45 · 15 min")
dates(day, day, "2026-03-09")
wait_for("09:15")
tap("New York")
choose("End time")
choose("3 hours")
choose("45 minutes")
tap("OK")
wait_for("01:30 → 03:45 · 75 min")
print("PASS date and reminder stayed local, end picker updated elapsed duration")

choose("End date")
tap("Monday, March 9, 2026")
tap("OK")
wait_for("01:30 → 10:30 · 480 min")
choose("Start date")
tap("Tuesday, March 10, 2026")
tap("OK")
wait_for("01:30 → 09:30 · 480 min")
dates("2026-03-10", "2026-03-10", "2026-03-09")
print("PASS end date clamped at eight hours and start moved without changing due day")

choose("Start time")
choose("23 hours")
choose("45 minutes")
tap("OK")
wait_for("23:45 → 07:45 · 480 min")
dates("2026-03-10", "2026-03-11", "2026-03-09")
back()
tap("Schedule")
wait_for("23:45 → 07:45 · 480 min")
dates("2026-03-10", "2026-03-11", "2026-03-09")
wait_for("09:15")
print("PASS start time crossed midnight and all three values survived reopening")

choose("Daily reminder")
tap("Keyboard")
wait_for_hour("09", typing=True)
# The keys go once, not through text_entry: two digits move focus from the hour to the minutes, so a check of the
# field typed into would read the minutes and retype into them. The dial shows the hour that was kept.
adb("shell", "input", "keycombination", "KEYCODE_CTRL_LEFT", "KEYCODE_A")
adb("shell", "input", "text", "11")
wait_for("11")
tap("Clock")
wait_for_hour("11", typing=False)
tap("Cancel")
wait_for("09:15")
choose("Due date")
tap("Tuesday, March 10, 2026")
tap("Cancel")
dates("2026-03-10", "2026-03-11", "2026-03-09")
print("PASS keyboard and dial share a draft, Cancel preserved the reminder and due day")

back()
tap("Edit task")
wait_for("Minutes: 480")
choose("Decrease minutes")
tap("Save")
wait_for("Duration: 465 min")
tap("Add to Favorites")
tap("Favorites")
tap("★  Check the proof")
tap("Schedule")
wait_for("23:45 → 07:30 · 465 min")
dates("2026-03-10", "2026-03-11", "2026-03-09")
wait_for("09:15")
print("PASS editor save updated the same schedule in Favorites")

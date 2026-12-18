"""A new process restores the shared agenda by key, independent of navigation state."""

import uuid

from emulator import adb, launch, screen, tap, tap_node, wait_for

fixture = uuid.uuid4().hex


def open_agenda():
    launch(planner=fixture)
    tap("Projects")
    tap("Agenda")


def toggle(action):
    nodes = screen()
    matching = [n for n in nodes if n.get("content-desc") == action + " Check the proof"]
    if len(matching) != 1:
        raise AssertionError(f"Expected one {action} action")
    tap_node(matching[0])


open_agenda()
wait_for("180 min remaining")
toggle("Complete")
wait_for("120 min remaining")
wait_for("Changes saved")
open_agenda()
wait_for("120 min remaining")
tap("Check the proof")
tap("Reopen task")
adb("shell", "input", "keyevent", "BACK")
wait_for("180 min remaining")
print("PASS persisted completion, workload, reopen and detail navigation")

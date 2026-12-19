"""Cancel recovery, confirm it and persist an edit in an isolated planner."""

import uuid

from emulator import launch, screen, tap, tap_node, wait_for

fixture = "invalid-" + uuid.uuid4().hex
action = "Use example tasks"
launch(planner=fixture, expected=action)
tap(action)
tap("Cancel")
tap("Try again")
wait_for(action)
launch(planner=fixture, expected=action)
tap(action)
tap("Start over")
tap("Projects")
tap("Agenda")
wait_for("180 min remaining")
toggle = [node for node in screen() if node.get("content-desc") == "Complete Check the proof"]
if len(toggle) != 1:
    raise AssertionError("Expected one open proof task after recovery")
tap_node(toggle[0])
wait_for("Changes saved")
launch(planner=fixture)
tap("Projects")
tap("Agenda")
wait_for("120 min remaining")
tap("Check the proof")
wait_for("Reopen task")
print("PASS cancel and retry kept the bad file, recovery and an edit survived relaunch")

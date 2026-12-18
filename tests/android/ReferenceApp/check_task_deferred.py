"""Defer incoming task links until the active editor releases its draft."""

from emulator import adb, launch, open_task_link, screen, tap, tap_node, wait_for

proof = "studio-proof"
garden = "home-seedlings"


def increase():
    wait_for("Minutes: 60")
    tap_node(next(n for n in screen() if n.get("content-desc") == "Increase minutes"))
    wait_for("Minutes: 75")


launch()
open_task_link(proof)
tap("Edit task")
increase()
open_task_link(garden)
tap("Keep editing")
wait_for("Minutes: 75")
open_task_link(garden)
wait_for("Discard changes?")
open_task_link("studio-illustrations")
tap("Discard")
wait_for("Review illustrations")
print("PASS Keep editing retained the draft and only the newest deferred link opened")

open_task_link(proof)
tap("Edit task")
increase()
tap("Fail next save")
open_task_link(garden, after_tap=wait_for("Save"))
tap("Keep editing")
wait_for("Save failed. Your draft is here.")
wait_for("Saved: Check the proof · 60 min")
wait_for("Minutes: 75")
tap("Retry")
wait_for("Duration: 75 min")
wait_for("Check the proof")
print("PASS failure kept the draft and Keep editing cancelled the destination through retry")

tap("Edit task")
wait_for("Minutes: 75")
tap_node(next(n for n in screen() if n.get("content-desc") == "Increase minutes"))
wait_for("Minutes: 90")
open_task_link(garden, after_tap=wait_for("Save"))
wait_for("Choose seedlings")
open_task_link(proof)
wait_for("Duration: 90 min")
print("PASS a successful sheet save committed before navigation")

tap("Rename in place")
tap("Check the proof")
adb("shell", "input", "keyevent", "KEYCODE_MOVE_END")
adb("shell", "input", "text", "%spublished")
wait_for("Check the proof published")
open_task_link(garden, after_tap=wait_for("Save title"))
wait_for("Choose seedlings")
open_task_link(proof)
wait_for("Check the proof published")
print("PASS a successful inline save committed before navigation")

tap("Edit task")
wait_for("Minutes: 90")
open_task_link(garden)
wait_for("Choose seedlings")
adb("shell", "input", "keyevent", "BACK")
wait_for("Garden")
print("PASS clean sheet closed without a prompt and Back led to Garden")

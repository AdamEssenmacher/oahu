"""Exercise the registered task URL handler on cold launch and in the running activity."""

from emulator import adb, open_task_link, package, screen, tap, tap_node, wait_for

proof = "studio-proof"
garden = "home-seedlings"


def back():
    adb("shell", "input", "keyevent", "BACK")


adb("shell", "am", "force-stop", package)
open_task_link(proof)
wait_for("Check the proof")
tap("Add to Favorites")
wait_for("Remove from Favorites")
open_task_link("unknown-task")
wait_for("Remove from Favorites")
open_task_link("studio-not/a-key")
wait_for("Remove from Favorites")
open_task_link(proof)
wait_for("Remove from Favorites")
back()
wait_for("Field guide")
print("PASS cold link, invalid URLs ignored, repeated warm link preserved state and one Back reached the list")

open_task_link(proof)
tap("Rename in place")
tap("Check the proof")
adb("shell", "input", "keyevent", "KEYCODE_MOVE_END")
adb("shell", "input", "text", "%srevised")
wait_for("Check the proof revised")
open_task_link(garden)
tap("Keep editing")
wait_for("Check the proof revised")
open_task_link(garden)
tap("Discard")
wait_for("Choose seedlings")
back()
wait_for("Garden")
open_task_link(proof)
wait_for("Remove from Favorites")
wait_for("Check the proof")
print("PASS Keep editing cancelled navigation, Discard switched workspace, original title and star survived")

back()
wait_for("Field guide")
tap_node(next(n for n in screen() if n.get("content-desc") == "Actions for Check the proof"))
tap("Delete")
wait_for("Undo Delete")
tap("New task")
wait_for("Add")
tap_node(next(n for n in screen() if n.get("class") == "android.widget.EditText"))
adb("shell", "input", "text", "Check%sthe%sproof")
tap("Add")
wait_for("Field guide")
open_task_link(proof)
wait_for("Task unavailable")
if any(n.get("text") == "Edit task" for n in screen()):
    raise AssertionError("A missing key resolved to an editor")
back()
tap("Check the proof")
wait_for("Edit task")
print("PASS the deleted key stayed unavailable while the same-title replacement opened")

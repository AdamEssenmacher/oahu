"""Check that a mounted detail's favorite state updates its derived gallery row."""

from emulator import adb, launch, tap, wait_for

launch()
tap("Projects")
tap("Field guide")
tap("Check the proof")
tap("Add to Favorites")
wait_for("Remove from Favorites")
adb("shell", "input", "keyevent", "BACK")
wait_for("★  Check the proof")
tap("Favorites")
tap("★  Check the proof")
tap("Remove from Favorites")
wait_for("Add to Favorites")
adb("shell", "input", "keyevent", "BACK")
wait_for("No favorites")
tap("Projects")
wait_for("Check the proof")
print("PASS add favorite, reopen starred row, remove favorite and return to unstarred row")

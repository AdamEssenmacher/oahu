"""Check the counter and its lifetime across visits to the gallery."""

from emulator import adb, launch, tap, wait_for

launch()
tap("Counter")
wait_for("41")
tap("Increment")
wait_for("42")
adb("shell", "input", "keyevent", "BACK")
tap("Counter")
wait_for("42")
tap("Reset")
wait_for("41")
adb("shell", "input", "keyevent", "BACK")
wait_for("Explore")
print("PASS Explore → 41 → 42 → Back → reopen at 42 → Reset to 41 → Explore")

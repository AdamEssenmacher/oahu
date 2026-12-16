"""Check that a mounted detail's favorite state updates its derived gallery row."""

import re

from emulator import adb, launch, tap, wait_for

launch()
width, height = map(int, re.findall(r"(\d+)x(\d+)", adb("shell", "wm", "size"))[-1])
x = str(width // 2)
adb("shell", "input", "swipe", x, str(3 * height // 4), x, str(height // 4), "340")
tap("Check the proof")
tap("Add to Favorites")
wait_for("Remove from Favorites")
adb("shell", "input", "keyevent", "BACK")
tap("★  Check the proof")
tap("Remove from Favorites")
wait_for("Add to Favorites")
adb("shell", "input", "keyevent", "BACK")
wait_for("Check the proof")
print("PASS add favorite, reopen starred row, remove favorite and return to unstarred row")

"""Return to a backgrounded task after Android kills its process on the emulator."""

import subprocess
import time

from emulator import adb, launch, open_task_link, package, tap, wait_for

launch()
open_task_link("home-seedlings")
wait_for("Choose seedlings")
tap("Add to Favorites")
wait_for("Remove from Favorites")
pid = adb("shell", "pidof", package).strip()
adb("shell", "input", "keyevent", "HOME")
# am kill only kills a process the OS considers safe to remove. Force-stop would lose the task.
deadline = time.monotonic() + 35
while time.monotonic() < deadline:
    adb("shell", "am", "kill", package)
    try:
        adb("shell", "pidof", package)
    except subprocess.CalledProcessError:
        break
    time.sleep(1)
else:
    raise AssertionError("Activity never went into the background")

activity = adb("shell", "cmd", "package", "resolve-activity", "--brief", package).splitlines()[-1]
adb("shell", "am", "start", "-W", "-a", "android.intent.action.MAIN", "-c",
    "android.intent.category.LAUNCHER", "-f", "0x10200000", "-n", activity)
wait_for("Choose seedlings")
if adb("shell", "pidof", package).strip() == pid:
    raise AssertionError("Expected a new gallery process")
wait_for("Add to Favorites")
tap("Add to Favorites")
wait_for("Remove from Favorites")
adb("shell", "input", "keyevent", "BACK")
wait_for("Garden")
print("PASS restored Home and a working task by key, with fresh seeded data")

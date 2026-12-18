"""Return to a backgrounded task after Android kills its process on the emulator."""

import subprocess
import time
import uuid

from emulator import adb, check_selected, launch, open_task_link, package, screen, tap, wait_for


def recreate(tab, label):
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
    wait_for(label)
    check_selected(screen(), tab)
    if adb("shell", "pidof", package).strip() == pid:
        raise AssertionError("Expected a new gallery process")


def back():
    adb("shell", "input", "keyevent", "BACK")


launch(planner=uuid.uuid4().hex)
open_task_link("home-seedlings")
wait_for("Choose seedlings")
tap("Add to Favorites")
wait_for("Remove from Favorites")
tap("Favorites")
tap("★  Choose seedlings")
tap("Schedule")
wait_for("Appointment")
recreate("Favorites", "Appointment")
back()
wait_for("Choose seedlings")
wait_for("Remove from Favorites")
back()
wait_for("★  Choose seedlings")
print("PASS Schedule restored above a fresh Favorites detail and grid")

tap("Projects")
wait_for("Choose seedlings")
tap("Schedule")
wait_for("Appointment")
tap("Explore")
wait_for("Counter")
recreate("Explore", "Counter")
tap("Projects")
wait_for("Appointment")
back()
wait_for("Choose seedlings")
wait_for("Remove from Favorites")
tap("Remove from Favorites")
wait_for("Add to Favorites")
back()
wait_for("Garden")
print("PASS restored Home and a working task by key, with its persisted favorite")

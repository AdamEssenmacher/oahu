"""Drive the first Compose screen on the selected emulator."""
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "android/ReferenceApp"))
from emulator import adb, package, tap, wait_for

activity = adb("shell", "cmd", "package", "resolve-activity", "--brief", package).splitlines()[-1]
if not activity.startswith(package + "/"):
    sys.exit("Missing counter launcher")
adb("shell", "am", "start", "-W", "-n", activity)
wait_for("41")
tap("Increment")
wait_for("42")
tap("Reset")
wait_for("41")
print("PASS standalone Compose counter")

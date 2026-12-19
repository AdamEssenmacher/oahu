"""Temporary probe for #923, never merged: does leaving 960 x 800 dp straight for the phone size hide the label?"""

import re
import time

from emulator import adb, launch, screen, tap, wait_for

density = int(adb("shell", "wm", "density").split()[-1]) / 160
original = re.search(r"Override size: (\d+x\d+)", adb("shell", "wm", "size"))


def resize(width, height):
    adb("shell", "wm", "size", f"{round(width * density)}x{round(height * density)}")
    time.sleep(5)


def restore():
    adb("shell", "wm", "size", original.group(1) if original else "reset")
    time.sleep(5)


def measure(tag):
    launch()
    tap("Projects")
    tap("Field guide")
    tap("Check the proof")
    tap("Schedule")
    wait_for("01:30 → 03:30 · 60 min")
    tap("Due date")
    wait_for("Due")
    time.sleep(2)
    nodes = screen()
    column = next((n.get("bounds") for n in nodes if n.get("scrollable") == "true"), None)
    label = [n.get("bounds") for n in nodes if n.get("text") == "Set end to start"]
    print(f"PROBE {tag}: column={column} label={label or 'missing'}")
    bars = adb("shell", "dumpsys window | grep -E 'type=navigationBars|type=tappableElement' | sort -u | head -6")
    for line in bars.splitlines():
        print(f"PROBE {tag}: {line.strip()[:200]}")


try:
    measure("start")
    resize(360, 640)
    resize(960, 800)
    resize(360, 640)
    restore()
    measure("after narrowing first")
    resize(960, 800)
    restore()
    measure("after a direct restore")
finally:
    adb("shell", "wm", "size", original.group(1) if original else "reset")
print("PASS probe finished")

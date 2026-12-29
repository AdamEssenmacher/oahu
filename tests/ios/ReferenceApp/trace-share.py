"""One observation of the installed app. Keep the suite's exit status and one tap."""
import datetime
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import threading
import time


def report(message):
    utc = datetime.datetime.now(datetime.timezone.utc).strftime("%H:%M:%S.%f")[:-3]
    print(f"SHARE {utc} {message}", flush=True)


def sample_process(pid):
    # On a long wait, keep only the main thread's symbol names, never a raw sample.
    with tempfile.TemporaryDirectory() as work:
        dest = Path(work) / "sample.txt"
        status = subprocess.run(["sample", pid, "1", "-file", str(dest)], capture_output=True)
        if status.returncode or not dest.exists():
            report("sample unavailable")
            return
        trace = dest.read_text(errors="replace").partition("Call graph:")[2]
        main = re.split(r"\n\s*\d+ Thread_", trace, maxsplit=2)
        if len(main) > 1:
            frames = re.findall(r"^\s*[+!:| ]+\d+ (.+?)  +\(in ", main[1], re.MULTILINE)
            report("main thread sample " + " > ".join(name[:100] for name in frames[:40]))


def watch():
    last = None
    sampled = False
    while not done.is_set():
        match = subprocess.run(["pgrep", "-f", f"{simulator}/.*ShareExtension[.]appex/ShareExtension"],
                               capture_output=True, text=True)
        pid = next(iter(match.stdout.split()), "")
        if pid != last:
            report("process " + ("present" if pid else "absent"))
            last = pid
        if pid and not sampled and not visible.is_set() and tapped is not None and time.monotonic() - tapped >= 20:
            sampled = True
            sample_process(pid)
        done.wait(1)


if os.environ.get("GITHUB_ACTIONS") != "true":
    sys.exit("Hosted diagnostic only")
simulator = os.environ["PROBE_SIMULATOR"]
devices = json.loads(subprocess.check_output(["xcrun", "simctl", "list", "devices", "-j"]))["devices"]
runtime, model = next((r, d["name"]) for r, items in devices.items() for d in items if d["udid"] == simulator)
xcode = subprocess.check_output(["xcodebuild", "-version"], text=True).splitlines()[0]
report(f"{xcode} {model} {runtime}")
if (model != "iPhone 18 Pro Max" or not runtime.endswith(".iOS-27-2")
        or xcode != "Xcode 27.3" or os.environ.get("PROBE_SIMULATOR_CREATED")):
    sys.exit("Simulator or Xcode differs from the host run")

done = threading.Event()
visible = threading.Event()
observer = threading.Thread(target=watch, daemon=True)
started = False
tapped = None
with subprocess.Popen(["bash", "tests/ios/ReferenceApp/run.sh", "--installed"], text=True,
                      stdout=subprocess.PIPE, stderr=subprocess.STDOUT, errors="replace") as suite:
    for line in suite.stdout:
        print(line, end="", flush=True)
        if "testShareExtension]' started." in line and not started:
            started = True
            observer.start()
        if "SHARE " in line and "cell tapped" in line:
            tapped = time.monotonic()
        if "SHARE " in line and "link visible" in line:
            visible.set()
        if "testShareExtension]'" in line and "started." not in line and line.startswith("Test Case"):
            done.set()
done.set()
if started:
    observer.join(5)
containers = Path.home() / "Library/Developer/CoreSimulator/Devices" / simulator / "data/Containers/Data"
found = False
for path in containers.glob("*/*/tmp/share-stages.txt"):
    for stage in path.read_text().splitlines():
        if re.fullmatch(r"\d\d:\d\d:\d\d\.\d{3} [a-z]+", stage):
            print("SHARE", stage)
            found = True
if not found:
    report("no lifecycle file collected")
sys.exit(suite.returncode or (0 if visible.is_set() else 1))

"""Run against a dedicated, unlocked API 36 emulator after installing the debug APK."""
import argparse
import os
import re
import subprocess
import time

serial = os.environ["ANDROID_SERIAL"]
if not re.fullmatch(r"emulator-\d+", serial):
    raise SystemExit("Specify a test emulator in ANDROID_SERIAL")

package = "com.adamessenmacher.oahu.navigation.probe"
component = package + "/probe.ProbeActivity"


def adb(*args):
    return subprocess.check_output(["adb", "-s", serial, *args], text=True).strip()


def shell(*args):
    return adb("shell", *args)


def launch(*extras):
    shell("am", "start", "-W", "-a", "android.intent.action.MAIN",
          "-c", "android.intent.category.LAUNCHER", "-n", component, *extras)
    time.sleep(2)


def fresh(*extras):
    shell("am", "force-stop", package)
    launch(*extras)


def command(name, pause=1):
    shell("am", "start", "-W", "-n", component, "--es", "command", name)
    time.sleep(pause)


def back():
    shell("input keyevent BACK")
    time.sleep(1)


def swipe(duration):
    shell(f"input swipe 1 1200 910 1200 {duration}")
    time.sleep(1)


def cancel(hold=0.4):
    shell("input motionevent DOWN 1 1200; input motionevent MOVE 200 1200; "
          f"input motionevent MOVE 480 1200; sleep {hold}; input motionevent CANCEL 480 1200")
    time.sleep(1)


def check_race(race, defer):
    marker = "queue" if defer == "true" else "submit"
    overlap = rf"enter b .*?{marker} Input\(revision=3, path=\[a, x, y\].*?request rev="
    assert re.search(overlap, race, re.S), "Missed gesture overlap. Repeat the predictive swipe."
    if defer == "false":
        # Negative control. A different Android or Navigation 3 build may protect y on its own.
        if "request rev=3 owner=3" in race and "close y" in race:
            print("Immediate replacement removed y during the old gesture.")
        else:
            print("Immediate replacement overlapped, but the original failure did not reproduce.")


def trace():
    log = adb("logcat", "-d", "-v", "raw", "OahuNavProbe:I", "*:S")
    if marker not in log:
        raise RuntimeError("Missing start marker. Check the emulator's log buffer.")
    return log.split(marker)[-1].strip()


def baseline():
    fresh("--ez", "standalone", "true")
    command("edit")
    command("recreate", 2)
    assert "saved {a=1}" in trace() and re.search(r"enter a \d+ probe-payload-a", trace())

    # Negative control. Compare with the live slot tested after process death.
    fresh("--ez", "captureId", "true")
    command("ab")
    command("edit")
    command("swap")
    command("reassert")
    fresh()
    for action in ["edit", "ab", "edit", "abc", "edit", "recreate"]:
        command(action)
    time.sleep(1)
    pid = shell("pidof", package)
    shell("input keyevent HOME")
    time.sleep(6)
    shell("am", "kill", "--user", "0", package)
    time.sleep(2)
    launch()
    new_pid = shell("pidof", package)
    print(f"PID {pid} -> {new_pid}", flush=True)
    assert new_pid != pid, "am kill did not terminate the background process"
    assert trace().count("saved {a=1, b=1, c=1}") >= 2
    back()
    command("swap")
    command("reassert")
    command("a")
    restored = trace().split("create standalone=false defer=false captureId=false restored=true")[-1]
    for key in "abc":
        assert re.search(rf"enter {key} \d+ probe-payload-{key}", restored), key
    assert len(set(re.findall(r"enter b (\d+) probe-payload-b", restored))) == 2
    for action in ["ab", "abc", "axy"]:
        command(action)
    assert restored.count("request rev=") == 1
    assert "request rev=" not in trace().split("command a\n")[-1]
    back()
    assert "enter x " in trace() and "draw-after-close y" in trace()
    command("abc")
    command("edit")
    cancel()
    cancelled = trace().split("command edit")[-1]
    assert "enter b " in cancelled and "dispose b " in cancelled and "request rev=" not in cancelled
    command("guard")
    swipe(500)
    back()
    guarded = trace().split("command guard")[-1]
    assert len(re.findall(r"request .*guarded=true", guarded)) == 2 and "close c" not in guarded

    # Compare the race with and without deferral. Timings depend on device load.
    for defer, early in [("false", "false"), ("true", "false"), ("true", "true")]:
        fresh("--ez", "defer", defer, "--ez", "releaseOnQueue", early)
        command("abc")
        command("replaceLater", 0)
        swipe(1800)
        race = trace().split("command replaceLater")[-1]
        check_race(race, defer)
        if defer == "true":
            assert "request rev=2 owner=3" in race and "enter y " in race and "close y" not in race
            if early == "true":
                assert race.index("close c") < race.index("request rev=2")
                assert "draw-after-close c" in race and "draw-after-close b" in race
            back()
            assert "enter x " in trace().split("command replaceLater")[-1]


def repeated(action="repeat", *, stale=False, cancelled=False):
    fresh("--ez", "defer", "true", "--ez", "releaseOnQueue", "true", "--ez", "stale", str(stale).lower())
    command("abc")
    start = len(trace())
    command(action, 0)
    if cancelled:
        cancel(1)
    else:
        swipe(1400)
    time.sleep(1)
    pending = trace()[start:]
    assert f"command {action}\n" in pending
    overlap = (r"enter b (\d+).*?queue Input\(revision=3, path=\[a, x, y\].*?close b"
               r".*?queue Input\(revision=4, path=\[a, b, y\]")
    match = re.search(overlap, pending, re.S)
    assert match, f"{action}: missed the preview or either replacement"
    old = match[1]
    assert "submit Input(revision=3" not in pending
    if cancelled:
        assert "request rev=" not in pending
    else:
        assert "request rev=2 owner=4" in pending[match.end():]
    assert "enter y " in pending and "close y" not in pending
    renewed = None
    if action == "detach":
        assert "detach before drain" in pending and "discard detached drain" in pending
        assert "restored=true" in pending and "submit Input(revision=4" not in pending
    elif stale:
        assert f"stale b {old}" in pending
    else:
        renewed = re.search(rf"renew b {old} -> (\d+)", pending)
        assert renewed and renewed[1] != old
        if action == "secondBack":
            assert pending.count("request rev=2 owner=4") == 2
        if action == "guardRepeat":
            swipe(500)
            back()
            rejected = trace()[start:]
            assert rejected.count("request rev=4 owner=4 guarded=true") == 2 and "close y" not in rejected
            command("guard")

    before = trace()
    back()
    after = trace()[len(before):]
    assert "path=[a, b]" in after and "close y" in after
    if stale:
        assert f"place b {old}" in after and "enter b " not in after and "render b " not in after
        print("Stale control attempted b without entering its content.", flush=True)
    else:
        entry = re.search(r"enter b (\d+)", after)
        assert entry and entry[1] != old and "render b " in after
        if action != "detach":
            assert renewed and entry[1] == renewed[1]
        print(f"{action} cancelled={cancelled} restored a live b.", flush=True)


parser = argparse.ArgumentParser()
parser.add_argument("--suite", choices=("baseline", "repeated", "all"), default="all")
suite = parser.parse_args().suite
if "1080x2400" not in shell("wm size") or shell("settings get secure navigation_mode") != "2":
    raise SystemExit("Run at 1080x2400 with gesture navigation")
print(shell("getprop ro.build.fingerprint"), flush=True)
marker = f"probe-{time.time_ns()}"
shell("log", "-t", "OahuNavProbe", marker)

try:
    if suite != "repeated":
        baseline()
    if suite != "baseline":
        repeated(stale=True)
        repeated()
        repeated(cancelled=True)
        repeated("secondBack")
        repeated("detach")
        repeated("guardRepeat")
finally:
    print(trace())

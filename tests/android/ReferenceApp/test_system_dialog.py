"""Exercise how emulator.py gets past Android's "System UI isn't responding" dialog, with a stand-in for adb."""

import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

here = Path(__file__).resolve().parent

# Answers one read with the next tree of FAKE_TREES, 1.xml, 2.xml and so on, and repeats the last tree after them.
# A file that holds only FAIL makes that read fail as adb does. Records each input in FAKE_INPUTS and its read count in
# FAKE_READS.
fake_adb = r"""#!/usr/bin/env bash
shift 2
case "$*" in
    "exec-out uiautomator dump /dev/tty")
        read=$(( $(cat "$FAKE_READS" 2>/dev/null || echo 0) + 1 ))
        echo "$read" > "$FAKE_READS"
        count=$(ls "$FAKE_TREES" | wc -l)
        file="$FAKE_TREES/$(( read < count ? read : count )).xml"
        if [[ $(cat "$file") == FAIL ]]; then echo 'error: closed' >&2; exit 1; fi
        cat "$file"
        echo 'UI hierchary dumped to: /dev/tty' ;;
    shell\ input\ *) call="$*"; echo "${call#shell input }" >> "$FAKE_INPUTS" ;;
    *) echo "Unexpected adb call: $*" >&2; exit 64 ;;
esac
"""


def node(attributes, *children):
    return f"<node {attributes}>{''.join(children)}</node>" if children else f"<node {attributes} />"


# Reads that end without showing a screen, as the reviewers saw them between two looks at the dialog.
empty = "<hierarchy></hierarchy>"
unanswered = "ERROR: could not get idle state."


def dialog(title="System UI isn't responding", package="android", wait_id="android:id/aerr_wait",
           close_id="android:id/aerr_close", clickable="true"):
    # The dialog as uiautomator dumped it in the failed API 36 runs: only the dialog's window, all of package android.
    title_node = node(f'package="{package}" resource-id="android:id/alertTitle" text="{title}" '
                      'bounds="[133,1066][947,1137]"')
    close = node(f'package="{package}" resource-id="{close_id}" text="Close app" clickable="true" '
                 'bounds="[70,1176][1010,1302]"')
    wait = node(f'package="{package}" resource-id="{wait_id}" text="Wait" clickable="{clickable}" '
                'bounds="[70,1302][1010,1428]"')
    panel = node(f'package="{package}" resource-id="android:id/parentPanel" bounds="[70,1019][1010,1449]"',
                 title_node, close, wait)
    return f'<hierarchy rotation="0">{panel}</hierarchy>'


def app(*texts):
    root = '<node package="com.adamessenmacher.referenceapp" bounds="[0,0][1080,2400]" />'
    labels = "".join(f'<node package="com.adamessenmacher.referenceapp" text="{text}" bounds="[0,0][10,10]" />'
                     for text in texts)
    return f"<hierarchy>{root}{labels}</hierarchy>"


class SystemDialogTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root)
        (self.root / "bin").mkdir()
        (self.root / "bin/adb").write_text(fake_adb)
        (self.root / "bin/adb").chmod(0o755)
        self.trees = self.root / "trees"
        self.trees.mkdir()
        self.inputs = self.root / "inputs.txt"
        self.reads = self.root / "reads.txt"

    def run_steps(self, steps, *trees):
        for index, text in enumerate(trees, 1):
            (self.trees / f"{index}.xml").write_text(text)
        env = dict(os.environ, PATH=f"{self.root / 'bin'}{os.pathsep}{os.environ['PATH']}",
                   FAKE_TREES=str(self.trees), FAKE_INPUTS=str(self.inputs), FAKE_READS=str(self.reads),
                   PYTHONDONTWRITEBYTECODE="1")
        for name in ("REFERENCE_LAST_SCREEN", "OAHU_API28_READER"):
            env.pop(name, None)
        # The clock moves only when the script sleeps, so time passes only between reads, as on the device.
        script = (f"import sys; sys.path.insert(0, {str(here)!r}); import emulator\n"
                  "clock = [0.0]\n"
                  "emulator.time.monotonic = lambda: clock[0]\n"
                  "emulator.time.sleep = lambda seconds: clock.__setitem__(0, clock[0] + seconds)\n"
                  f"from emulator import read_window, wait_for\n{steps}")
        run = subprocess.run([sys.executable, "-c", script, "emulator-5554"], env=env, text=True,
                             stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=60)
        self.assertNotIn("Unexpected adb call", run.stdout)
        inputs = self.inputs.read_text().splitlines() if self.inputs.exists() else []
        reads = int(self.reads.read_text()) if self.reads.exists() else 0
        return run, inputs, reads

    def test_wait_is_pressed_once_and_the_app_behind_is_read(self):
        run, inputs, reads = self.run_steps('wait_for("Explore")\nprint("found")', dialog(), app("Explore"))
        self.assertEqual(run.returncode, 0, run.stdout)
        self.assertEqual(inputs, ["tap 540 1365"])
        self.assertEqual(reads, 2)
        self.assertIn("Pressed Wait on Android's \"System UI isn't responding\" dialog (1 of at most 3 in this check)",
                      run.stdout)
        self.assertIn("found", run.stdout)

    def test_a_dialog_still_leaving_is_not_pressed_again(self):
        # Two more reads see the dialog within the settle time; the one tap stands.
        run, inputs, reads = self.run_steps('print(len(read_window()))', dialog(), dialog(), dialog(), app("Explore"))
        self.assertEqual(run.returncode, 0, run.stdout)
        self.assertEqual(inputs, ["tap 540 1365"])
        self.assertEqual(reads, 4)
        self.assertEqual(run.stdout.count("Pressed Wait"), 1)

    def test_a_dialog_that_returns_in_a_later_read_is_pressed_again_and_counted(self):
        steps = 'read_window()\nread_window()\nprint("found", len(read_window()))'
        run, inputs, _ = self.run_steps(steps, dialog(), app("Explore"), dialog(), app("Explore"))
        self.assertEqual(run.returncode, 0, run.stdout)
        self.assertEqual(inputs, ["tap 540 1365", "tap 540 1365"])
        self.assertIn("(2 of at most 3 in this check)", run.stdout)
        self.assertIn("found 2", run.stdout)

    def test_a_dialog_that_keeps_returning_fails_with_its_own_message_after_three_presses(self):
        run, inputs, _ = self.run_steps('wait_for("Explore")', dialog())
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertEqual(inputs, ["tap 540 1365"] * 3)
        self.assertIn("Android's \"System UI isn't responding\" dialog still covers the app after Wait was pressed "
                      "3 times in this check", run.stdout)
        self.assertNotIn("Expected 'Explore'", run.stdout)

    def test_a_normal_app_screen_is_read_without_a_press(self):
        run, inputs, reads = self.run_steps('print(len(read_window()))', app("Explore", "Wait"))
        self.assertEqual(run.returncode, 0, run.stdout)
        self.assertEqual(inputs, [])
        self.assertEqual(reads, 1)
        self.assertIn("3", run.stdout)
        self.assertNotIn("Pressed Wait", run.stdout)

    def test_reads_that_show_no_screen_keep_the_time_of_the_last_press(self):
        # The reviewers' sequences: the dialog, a read that ends without a screen, the dialog again and then the app.
        # The one press stands while the dialog leaves; only once the guard has run out is Wait pressed again.
        cases = {
            "an empty tree": [empty],
            "a read without a tree": [unanswered],
            "the dialog with Wait not yet pressable": [dialog(clickable="false")],
            "a failed read the check retries": ["FAIL"],
        }
        steps = 'try:\n    read_window()\nexcept Exception:\n    pass\nwait_for("Explore")\nprint("found")'
        for name, between in cases.items():
            for still_up, presses in ((3, 1), (12, 2)):
                with self.subTest(name, dialog_reads=still_up):
                    for kept in (self.reads, self.inputs, *self.trees.iterdir()):
                        kept.unlink(missing_ok=True)
                    trees = [dialog(), *between, *[dialog()] * still_up, app("Explore")]
                    run, inputs, _ = self.run_steps(steps, *trees)
                    self.assertEqual(run.returncode, 0, run.stdout)
                    self.assertEqual(inputs, ["tap 540 1365"] * presses, run.stdout)
                    self.assertIn("found", run.stdout)

    def test_other_dialogs_are_left_alone(self):
        cases = {
            "another process's dialog": dialog(title="Reference App isn't responding"),
            "the same ids in the app's package": dialog(package="com.adamessenmacher.referenceapp"),
            "a dialog without Wait": dialog(wait_id="android:id/aerr_report"),
            "a dialog without Close app": dialog(close_id="android:id/aerr_report"),
            "a Wait that cannot be pressed": dialog(clickable="false"),
        }
        for name, tree in cases.items():
            with self.subTest(name):
                self.reads.unlink(missing_ok=True)
                self.inputs.unlink(missing_ok=True)
                run, inputs, reads = self.run_steps('read_window()\nprint("read")', tree)
                self.assertEqual(run.returncode, 0, run.stdout)
                self.assertEqual(inputs, [])
                self.assertEqual(reads, 1)
                self.assertNotIn("Pressed Wait", run.stdout)


if __name__ == "__main__":
    unittest.main()

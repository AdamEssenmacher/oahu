"""Exercise how emulator.py waits for windows and controls, with a stand-in for adb and no emulator."""

import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

here = Path(__file__).resolve().parent

# Answers one read with the next tree of FAKE_TREES, 1.xml, 2.xml and so on, and repeats the last tree after them,
# or with FAKE_CYCLE starts again from the first. Records each input in FAKE_INPUTS and its read count in FAKE_READS.
fake_adb = r"""#!/usr/bin/env bash
shift 2
case "$*" in
    "exec-out uiautomator dump /dev/tty")
        read=$(( $(cat "$FAKE_READS" 2>/dev/null || echo 0) + 1 ))
        echo "$read" > "$FAKE_READS"
        count=$(ls "$FAKE_TREES" | wc -l)
        if [[ -n ${FAKE_CYCLE:-} ]]; then
            index=$(( (read - 1) % count + 1 ))
        else
            index=$(( read < count ? read : count ))
        fi
        cat "$FAKE_TREES/$index.xml"
        echo 'UI hierchary dumped to: /dev/tty' ;;
    "shell cmd package resolve-activity --brief -a android.intent.action.MAIN -c android.intent.category.HOME")
        echo "example.launcher/.Home" ;;
    "shell am start -W -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -f 0x10200000 -n app/.Main")
        echo "resume at read $(cat "$FAKE_READS" 2>/dev/null || echo 0)" >> "$FAKE_INPUTS" ;;
    "shell pidof com.adamessenmacher.referenceapp") echo 123 ;;
    shell\ input\ *) call="$*"; echo "${call#shell input }" >> "$FAKE_INPUTS" ;;
    *) echo "Unexpected adb call: $*" >&2; exit 64 ;;
esac
"""


def tree(*nodes):
    root = '<node package="com.adamessenmacher.referenceapp" bounds="[0,0][1080,2400]" />'
    return f"<hierarchy>{root}{''.join(nodes)}</hierarchy>"


def label(text, bounds):
    return f'<node package="com.adamessenmacher.referenceapp" text="{text}" bounds="{bounds}" />'


# The Schedule screen as the failed API 36 run read it: the column ends at 2106 and only the button's top shows.
column = ('<node package="com.adamessenmacher.referenceapp" class="android.widget.ScrollView" scrollable="true" '
          'bounds="[0,300][1080,2106]" />')
controls = label("Example controls", "[53,1989][335,2042]")
button_top = '<node package="com.adamessenmacher.referenceapp" clickable="true" bounds="[53,2075][431,2106]" />'

moving = label("Cancel", "[1664,700][1841,825]")
still = label("Cancel", "[1664,244][1841,369]")

minutes = label("Minutes: 60", "[53,1500][800,1560]")
steps_for_save = 'showing("Minutes: 60", "Save", enabled=False)'


def save(enabled):
    return (f'<node package="com.adamessenmacher.referenceapp" clickable="true" enabled="{enabled}" '
            f'bounds="[800,1300][1027,1426]">{label("Save", "[850,1330][980,1390]")}</node>')


class SettledTapTests(unittest.TestCase):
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

    def run_steps(self, steps, *trees, cycle=False, clock=False):
        for index, text in enumerate(trees, 1):
            (self.trees / f"{index}.xml").write_text(text)
        env = dict(os.environ, PATH=f"{self.root / 'bin'}{os.pathsep}{os.environ['PATH']}",
                   FAKE_TREES=str(self.trees), FAKE_INPUTS=str(self.inputs), FAKE_READS=str(self.reads),
                   PYTHONDONTWRITEBYTECODE="1")
        for name in ("REFERENCE_LAST_SCREEN", "OAHU_API28_READER", "FAKE_CYCLE"):
            env.pop(name, None)
        if cycle:
            env["FAKE_CYCLE"] = "1"
        script = f"import sys; sys.path.insert(0, {str(here)!r}); import emulator\n"
        if clock:
            # Each look at the clock moves it a second, so the 45 s wait ends after a few dozen reads.
            # A clock of emulator's own: subprocess sleeps through the time module while it waits for adb to exit.
            script += ("import itertools, types\n"
                       "emulator.time = types.SimpleNamespace(monotonic=itertools.count().__next__, sleep=id)\n")
        script += f"from emulator import reveal, settled, showing, tap_node\n{steps}"
        run = subprocess.run([sys.executable, "-c", script, "emulator-5554"], env=env, text=True,
                             stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=60)
        self.assertNotIn("Unexpected adb call", run.stdout)
        inputs = self.inputs.read_text().splitlines() if self.inputs.exists() else []
        return run, inputs, int(self.reads.read_text()) if self.reads.exists() else 0

    def test_resume_waits_for_the_home_window_and_sends_each_input_once(self):
        other = ('<hierarchy><node package="com.android.systemui">'
                 '<node package="example.launcher" /></node></hierarchy>')
        home = '<hierarchy><node package="example.launcher" /></hierarchy>'
        run, inputs, _ = self.run_steps('emulator.resume_after_home("app/.Main", "123")',
                                        tree(), "<hierarchy />", other, home, clock=True)
        self.assertEqual(run.returncode, 0, run.stdout)
        self.assertEqual(inputs, ["keyevent HOME", "resume at read 4"])

    def test_no_resume_when_home_never_appears(self):
        run, inputs, _ = self.run_steps('emulator.resume_after_home("app/.Main", "123")', tree(), clock=True)
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertIn("Expected Home (example.launcher)", run.stdout)
        self.assertEqual(inputs, ["keyevent HOME"])

    def test_resume_still_requires_the_original_process(self):
        home = '<hierarchy><node package="example.launcher" /></hierarchy>'
        run, inputs, _ = self.run_steps('emulator.resume_after_home("app/.Main", "456")', home, clock=True)
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertIn("Process restarted on resume", run.stdout)
        self.assertEqual(inputs, ["keyevent HOME", "resume at read 1"])

    def test_a_control_is_tapped_once_where_two_reads_in_a_row_agree(self):
        run, inputs, reads = self.run_steps('tap_node(settled("Cancel"))', tree(moving), tree(still), tree(still))
        self.assertEqual(run.returncode, 0, run.stdout)
        self.assertEqual(inputs, ["tap 1752 306"])
        self.assertEqual(reads, 3)

    def test_a_control_that_appears_late_still_needs_two_reads(self):
        run, inputs, reads = self.run_steps('tap_node(settled("Cancel"))', tree(), tree(still), tree(still))
        self.assertEqual(run.returncode, 0, run.stdout)
        self.assertEqual(inputs, ["tap 1752 306"])
        self.assertEqual(reads, 3)

    def test_only_the_read_before_counts(self):
        run, inputs, reads = self.run_steps('tap_node(settled("Cancel"))',
                                            tree(still), tree(moving), tree(still), tree(still))
        self.assertEqual(run.returncode, 0, run.stdout)
        self.assertEqual(inputs, ["tap 1752 306"])
        self.assertEqual(reads, 4)

    def test_a_read_without_the_control_starts_the_pair_again(self):
        run, inputs, reads = self.run_steps('tap_node(settled("Cancel"))',
                                            tree(still), tree(), tree(still), tree(still))
        self.assertEqual(run.returncode, 0, run.stdout)
        self.assertEqual(inputs, ["tap 1752 306"])
        self.assertEqual(reads, 4)

    def test_a_control_that_keeps_moving_fails_without_a_tap(self):
        run, inputs, _ = self.run_steps('tap_node(settled("Cancel"))', tree(moving), tree(still), cycle=True,
                                        clock=True)
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertIn("Expected 'Cancel' to stay in place in com.adamessenmacher.referenceapp", run.stdout)
        self.assertEqual(inputs, [])

    def test_a_control_that_never_appears_fails_as_wait_for_does(self):
        run, inputs, _ = self.run_steps('tap_node(settled("Cancel"))', tree(), clock=True)
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertIn("Expected 'Cancel' in com.adamessenmacher.referenceapp", run.stdout)
        self.assertEqual(inputs, [])

    def test_a_label_below_the_fold_gets_one_swipe_up_the_column(self):
        run, inputs, reads = self.run_steps('reveal("Set end to start")', tree(column, controls, button_top))
        self.assertEqual(run.returncode, 0, run.stdout)
        self.assertEqual(inputs, ["swipe 540 2086 540 320 500"])
        self.assertEqual(reads, 1)

    def test_a_label_in_view_even_in_part_gets_no_swipe(self):
        clipped = label("Set end to start", "[116,2090][368,2106]")
        run, inputs, _ = self.run_steps('reveal("Set end to start")', tree(column, controls, button_top, clipped))
        self.assertEqual(run.returncode, 0, run.stdout)
        self.assertEqual(inputs, [])

    def test_a_missing_label_without_a_scrolling_panel_gets_no_swipe_and_fails_as_wait_for_does(self):
        steps = 'reveal("Set end to start")\ntap_node(settled("Set end to start"))'
        run, inputs, reads = self.run_steps(steps, tree(controls, button_top), clock=True)
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertIn("Expected 'Set end to start' in com.adamessenmacher.referenceapp", run.stdout)
        self.assertEqual(inputs, [])
        self.assertEqual(reads, 23)

    def test_the_button_is_tapped_where_it_rests_after_the_swipe(self):
        raised = label("Set end to start", "[116,1990][368,2043]")
        steps = 'reveal("Set end to start")\ntap_node(settled("Set end to start"))'
        run, inputs, reads = self.run_steps(steps, tree(column, controls, button_top), tree(column, raised),
                                            tree(column, raised))
        self.assertEqual(run.returncode, 0, run.stdout)
        self.assertEqual(inputs, ["swipe 540 2086 540 320 500", "tap 242 2016"])
        self.assertEqual(reads, 3)

    def test_a_control_missing_from_the_first_read_with_the_label_is_found_in_a_later_one(self):
        steps = f'nodes = {steps_for_save}\nprint([n.get("text") for n in nodes if n.get("text")])'
        run, inputs, reads = self.run_steps(steps, tree(minutes), tree(minutes), tree(save("false")),
                                            tree(minutes, save("false")))
        self.assertEqual(run.returncode, 0, run.stdout)
        # The caller gets the read that held both.
        self.assertIn("['Minutes: 60', 'Save']", run.stdout)
        self.assertEqual(inputs, [])
        self.assertEqual(reads, 4)

    def test_a_control_that_never_appears_beside_the_label_fails_and_is_named(self):
        run, inputs, reads = self.run_steps(steps_for_save, tree(minutes), clock=True)
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertIn("AssertionError: Missing control Save", run.stdout)
        self.assertEqual(inputs, [])
        self.assertGreater(reads, 2)

    def test_a_label_that_leaves_before_the_control_appears_fails_and_is_named(self):
        run, _, _ = self.run_steps(steps_for_save, tree(minutes), tree(save("false")), clock=True)
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertIn("Expected 'Minutes: 60' in com.adamessenmacher.referenceapp", run.stdout)

    def test_a_control_in_the_wrong_state_fails_at_the_first_read_that_holds_both(self):
        run, _, reads = self.run_steps(steps_for_save, tree(minutes), tree(minutes, save("true")),
                                       tree(minutes, save("false")))
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertIn("AssertionError: Expected Save enabled=False", run.stdout)
        self.assertEqual(reads, 2)


if __name__ == "__main__":
    unittest.main()

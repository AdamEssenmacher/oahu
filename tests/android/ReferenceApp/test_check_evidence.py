"""Exercise what check.sh keeps of a failed check, with a stand-in for adb and no emulator."""

import os
import shutil
import signal
import subprocess
import sys
import tempfile
import textwrap
import time
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path

here = Path(__file__).resolve().parent
tree = '<hierarchy><node package="com.adamessenmacher.referenceapp" text="Explore" /></hierarchy>'

# Answers the calls check.sh and emulator.py make. FAKE_ADB names what the device refuses.
fake_adb = r"""#!/usr/bin/env bash
shift 2
refuses() { [[ " ${FAKE_ADB:-} " == *" $1 "* ]]; }
# A device that stopped answering: every call made only for evidence waits, as one process, until it is stopped.
# The screenshot stops after its first bytes.
if refuses stall && [[ "$*" =~ ^(logcat|shell\ date|exec-out\ screencap) ]]; then
    if [[ "$*" == exec-out\ screencap* ]]; then printf '\x89PNG\r\n\x1a\n'; fi
    exec sleep 600
fi
case "$*" in
    "shell getprop ro.build.version.sdk") echo 36 ;;
    "shell cmd package resolve-activity --brief com.adamessenmacher.referenceapp") exit 1 ;;
    "shell am force-stop com.adamessenmacher.referenceapp")
        if refuses stop; then exit 1; fi
        rm -f "$FAKE_TREE.revealed" ;;
    "logcat -G 16M") ! refuses buffer ;;
    shell\ date*)
        if refuses date; then exit 1; fi
        if refuses time; then echo 'Thu Dec 18'; else printf '12-18 21:00:00.000\r\n'; fi ;;
    "logcat -d -T 12-18 21:00:00.000")
        if refuses since; then echo 'Invalid -T'; exit 1; fi
        echo 'the log since the check started' ;;
    "logcat -d")
        if refuses log; then exit 1; fi
        echo 'the whole log' ;;
    "exec-out screencap -p")
        if [[ -f $FAKE_TREE.revealed ]]; then printf 'revealed'; exit 0; fi
        # A refused capture can still have written part of the picture.
        if refuses screen; then printf 'PN'; exit 1; fi
        if ! refuses blank; then printf 'PNG'; fi ;;
    # As the device does, after the tree.
    "exec-out uiautomator dump /dev/tty") cat "$FAKE_TREE"; echo 'UI hierchary dumped to: /dev/tty' ;;
    "shell am instrument -w com.adamessenmacher.testreader/.Snapshot")
        printf 'INSTRUMENTATION_RESULT: stream='; cat "$FAKE_TREE"; printf '\nINSTRUMENTATION_CODE: -1\n' ;;
    *) echo "Unexpected adb call: $*" >&2; exit 64 ;;
esac
"""

# Copies as tee does, and fails afterwards when FAKE_ADB names it, as tee does on a full disk.
fake_tee = r"""#!/usr/bin/env bash
/usr/bin/tee "$@"
[[ " ${FAKE_ADB:-} " != *" tee "* ]]
"""

passing = """
from emulator import read_window
read_window()
print("PASS it passed")
"""

failed_reveal = """
import os
from pathlib import Path
from emulator import read_window
Path(os.environ["FAKE_TREE"] + ".revealed").touch()
read_window()
raise SystemExit("Visibility check failed")
"""

failing = """
import sys
from emulator import read_window
if len(read_window()) != 1:
    sys.exit("Expected one node")
print("PASS the first step")
sys.exit("Expected 'Save' in the app")
"""


class CheckEvidenceTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root)
        checks = self.root / "tests/android/ReferenceApp"
        guides = self.root / "tests/ios/ReferenceApp"
        tools = self.root / "bin"
        for folder in (checks, guides, tools):
            folder.mkdir(parents=True)
        for name in ("check.sh", "emulator.py"):
            shutil.copy(here / name, checks / name)
        (guides / "check_guides.py").write_text("")
        (checks / "run.sh").write_text("")
        (checks / "check_a_first.py").write_text(textwrap.dedent(passing))
        (checks / "check_b_broken.py").write_text(textwrap.dedent(failing))
        (checks / "check_c_last.py").write_text(textwrap.dedent(passing))
        (checks / "check_password.py").write_text(textwrap.dedent(passing))
        for name, text in (("adb", fake_adb), ("tee", fake_tee)):
            (tools / name).write_text(text)
            (tools / name).chmod(0o755)
        (self.root / "tree.xml").write_text(tree)
        self.script = checks / "check.sh"
        self.results = self.root / "results.txt"
        self.evidence = self.root / "evidence"

    def run_checks(self, refuses="", evidence=True, timeout="30"):
        env = dict(os.environ, PATH=f"{self.root / 'bin'}{os.pathsep}{os.environ['PATH']}", FAKE_ADB=refuses,
                   FAKE_TREE=str(self.root / "tree.xml"), REFERENCE_RESULTS=str(self.results),
                   REFERENCE_EVIDENCE_TIMEOUT=timeout, PYTHONDONTWRITEBYTECODE="1")
        env.pop("REFERENCE_EVIDENCE", None)
        env.pop("REFERENCE_LAST_SCREEN", None)
        env.pop("OAHU_API28_READER", None)
        if evidence:
            env["REFERENCE_EVIDENCE"] = str(self.evidence)
        # In a session of its own, so a run that hangs is stopped with every stand-in it started.
        process = subprocess.Popen(["bash", str(self.script), "emulator-5554"], env=env, text=True,
                                   stdout=subprocess.PIPE, stderr=subprocess.STDOUT, start_new_session=True)
        try:
            stdout, _ = process.communicate(timeout=120)
        except subprocess.TimeoutExpired:
            os.killpg(process.pid, signal.SIGKILL)
            process.communicate()
            raise
        return subprocess.CompletedProcess(process.args, process.returncode, stdout)

    def check_results(self, run):
        # The result of every check is the same whatever was kept, and a failure does not stop the later checks.
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertEqual(self.results.read_text().splitlines(),
                         ["PASS check_a_first.py", "FAIL check_b_broken.py", "PASS check_c_last.py",
                          "PASS check_password.py"], run.stdout)
        self.assertIn("Failed: check_b_broken.py", run.stdout)
        self.assertNotIn("Unexpected adb call", run.stdout)

    def kept(self):
        return {path.name: path.read_text(errors="replace") for path in (self.evidence / "check_b_broken").iterdir()}

    def test_a_failed_check_leaves_its_evidence_and_a_passed_check_none(self):
        run = self.run_checks()
        self.check_results(run)
        self.assertEqual([path.name for path in self.evidence.iterdir()], ["check_b_broken"])
        kept = self.kept()
        self.assertEqual(sorted(kept), ["after.png", "last-screen.xml", "logcat.txt", "output.txt"])
        # Standard output and standard error, in the order the check wrote them, and still in the job's log.
        self.assertEqual(kept["output.txt"], "PASS the first step\nExpected 'Save' in the app\n")
        self.assertIn("PASS the first step\nExpected 'Save' in the app\n", run.stdout)
        self.assertEqual(kept["last-screen.xml"], tree)
        self.assertEqual(kept["logcat.txt"], "the log since the check started\n")
        self.assertEqual(kept["after.png"], "PNG")

    def test_password_failure_reports_status_without_capturing_the_screen_or_log(self):
        (self.script.parent / "check_password.py").write_text(failed_reveal)
        stale = self.evidence / "check_password"
        stale.mkdir(parents=True)
        (stale / "last-screen.xml").write_text("previous run")
        run = self.run_checks()
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertIn("FAIL check_password.py", self.results.read_text().splitlines())
        self.assertFalse((self.root / "tree.xml.revealed").exists())
        self.assertFalse(stale.exists())
        self.assertIn("last-screen.xml", self.kept())

    def test_a_failed_launch_cannot_capture_a_revealed_form_even_if_force_stop_fails(self):
        (self.script.parent / "check_password.py").write_text(failed_reveal)
        (self.script.parent / "check_planner_journey.py").write_text("from emulator import launch\nlaunch()\n")
        run = self.run_checks("stop")
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertNotIn("Unexpected adb call", run.stdout)
        self.assertTrue((self.root / "tree.xml.revealed").exists())
        self.assertEqual((self.evidence / "check_planner_journey/after.png").read_bytes(), b"PNG")
        self.assertEqual(self.results.read_text().splitlines()[-2:],
                         ["FAIL check_planner_journey.py", "FAIL check_password.py"])
        self.assertFalse((self.evidence / "check_password").exists())

    def test_the_whole_log_is_kept_when_the_start_time_cannot_be_used(self):
        for refuses in ("date", "time", "since"):
            with self.subTest(refuses=refuses):
                self.results.unlink(missing_ok=True)
                self.check_results(self.run_checks(refuses))
                self.assertEqual(self.kept()["logcat.txt"], "the whole log\n")

    def test_a_device_that_gives_nothing_changes_no_result(self):
        run = self.run_checks("buffer date log screen")
        self.check_results(run)
        kept = self.kept()
        self.assertEqual(sorted(kept), ["last-screen.xml", "logcat.txt", "output.txt"])
        self.assertEqual(kept["logcat.txt"], "")

    def test_a_screenshot_with_nothing_in_it_is_not_kept(self):
        self.check_results(self.run_checks("blank"))
        self.assertEqual(sorted(self.kept()), ["last-screen.xml", "logcat.txt", "output.txt"])

    def test_a_device_that_stops_answering_still_records_every_result(self):
        started = time.monotonic()
        run = self.run_checks("stall", timeout="1")
        self.check_results(run)
        # Four calls of a second each for the failed check, one for each passed check, and one to raise the buffer.
        self.assertLess(time.monotonic() - started, 60, run.stdout)
        self.assertIn("adb shell date '+%m-%d %H:%M:%S.000' took longer than 1 s", run.stdout)
        kept = self.kept()
        self.assertEqual(sorted(kept), ["last-screen.xml", "logcat.txt", "output.txt"])
        # With no start time, the whole log is asked for, and the file says why it holds none.
        self.assertEqual(kept["logcat.txt"], "adb logcat -d took longer than 1 s\n")
        self.assertEqual(kept["output.txt"], "PASS the first step\nExpected 'Save' in the app\n")

    def test_a_copy_that_fails_changes_no_result(self):
        self.check_results(self.run_checks("tee"))

    def test_evidence_of_an_earlier_run_is_replaced(self):
        for check in ("check_a_first", "check_b_broken"):
            (self.evidence / check).mkdir(parents=True)
            (self.evidence / check / "earlier.txt").write_text("from an earlier run")
        self.check_results(self.run_checks())
        self.assertFalse((self.evidence / "check_a_first").exists())
        self.assertNotIn("earlier.txt", self.kept())

    def test_an_evidence_folder_that_cannot_be_made_changes_no_result(self):
        self.evidence.write_text("a file where the folder should be")
        run = self.run_checks()
        self.check_results(run)
        self.assertIn("the checks run without keeping evidence", run.stdout)

    @unittest.skipIf(hasattr(os, "geteuid") and os.geteuid() == 0, "root writes to a read-only folder")
    def test_a_read_only_evidence_folder_changes_no_result(self):
        self.evidence.mkdir()
        self.evidence.chmod(0o555)
        self.addCleanup(self.evidence.chmod, 0o755)
        run = self.run_checks()
        self.check_results(run)
        self.assertIn("check_b_broken.py runs without keeping evidence", run.stdout)
        self.assertEqual(list(self.evidence.iterdir()), [])

    def test_nothing_is_kept_without_the_folder_named(self):
        run = self.run_checks(evidence=False)
        self.check_results(run)
        self.assertFalse(self.evidence.exists())
        self.assertNotIn("Kept the evidence", run.stdout)


class LastScreenTests(unittest.TestCase):
    """The tree emulator.py keeps as the last screen, from each reader."""

    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root)
        (self.root / "bin").mkdir()
        (self.root / "bin/adb").write_text(fake_adb)
        (self.root / "bin/adb").chmod(0o755)
        self.tree = self.root / "tree.xml"
        self.last = self.root / "last-screen.xml"

    def read(self, reply, api28=False, last=None):
        self.tree.write_text(reply)
        env = dict(os.environ, PATH=f"{self.root / 'bin'}{os.pathsep}{os.environ['PATH']}", FAKE_TREE=str(self.tree),
                   REFERENCE_LAST_SCREEN=str(last or self.last), PYTHONDONTWRITEBYTECODE="1")
        env.pop("OAHU_API28_READER", None)
        if api28:
            env["OAHU_API28_READER"] = "1"
        script = f"import sys; sys.path.insert(0, {str(here)!r}); from emulator import read_window; print(len(read_window()))"
        run = subprocess.run([sys.executable, "-c", script, "emulator-5554"], env=env, text=True,
                             stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=60)
        self.assertEqual(run.returncode, 0, run.stdout)
        return int(run.stdout)

    def test_the_kept_tree_is_the_parsed_one_without_the_readers_output(self):
        for api28 in (False, True):
            with self.subTest(api28=api28):
                self.last.unlink(missing_ok=True)
                self.assertEqual(self.read(tree, api28), 1)
                self.assertEqual(self.last.read_text(), tree)
                ET.fromstring(self.last.read_text())

    def test_an_empty_api28_tree_is_kept(self):
        self.assertEqual(self.read("<hierarchy />", api28=True), 0)
        self.assertEqual(self.last.read_text(), "<hierarchy />")

    def test_a_read_without_a_tree_leaves_the_one_before(self):
        self.last.write_text(tree)
        self.assertEqual(self.read("ERROR: could not get idle state."), 0)
        self.assertEqual(self.last.read_text(), tree)

    def test_a_file_that_cannot_be_written_does_not_stop_the_read(self):
        self.assertEqual(self.read(tree, last=self.root / "missing/last-screen.xml"), 1)


if __name__ == "__main__":
    unittest.main()

"""Exercise what check.sh keeps of a failed check, with a stand-in for adb and no emulator."""

import os
import shutil
import subprocess
import tempfile
import textwrap
import unittest
from pathlib import Path

here = Path(__file__).resolve().parent
tree = '<hierarchy><node package="com.adamessenmacher.referenceapp" text="Explore" /></hierarchy>'

# Answers the calls check.sh and emulator.py make. FAKE_ADB names what the device refuses.
fake_adb = r"""#!/usr/bin/env bash
shift 2
refuses() { [[ " ${FAKE_ADB:-} " == *" $1 "* ]]; }
case "$*" in
    "shell getprop ro.build.version.sdk") echo 36 ;;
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
        if refuses screen; then exit 1; fi
        printf 'PNG' ;;
    "exec-out uiautomator dump /dev/tty") cat "$FAKE_TREE" ;;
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
        for name, text in (("adb", fake_adb), ("tee", fake_tee)):
            (tools / name).write_text(text)
            (tools / name).chmod(0o755)
        (self.root / "tree.xml").write_text(tree)
        self.script = checks / "check.sh"
        self.results = self.root / "results.txt"
        self.evidence = self.root / "evidence"

    def run_checks(self, refuses="", evidence=True):
        env = dict(os.environ, PATH=f"{self.root / 'bin'}{os.pathsep}{os.environ['PATH']}", FAKE_ADB=refuses,
                   FAKE_TREE=str(self.root / "tree.xml"), REFERENCE_RESULTS=str(self.results),
                   PYTHONDONTWRITEBYTECODE="1")
        env.pop("REFERENCE_EVIDENCE", None)
        env.pop("REFERENCE_LAST_SCREEN", None)
        env.pop("OAHU_API28_READER", None)
        if evidence:
            env["REFERENCE_EVIDENCE"] = str(self.evidence)
        return subprocess.run(["bash", str(self.script), "emulator-5554"], env=env, text=True,
                              stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=120)

    def check_results(self, run):
        # The result of every check is the same whatever was kept, and a failure does not stop the later checks.
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertEqual(self.results.read_text().splitlines(),
                         ["PASS check_a_first.py", "FAIL check_b_broken.py", "PASS check_c_last.py"], run.stdout)
        self.assertIn("Failed: check_b_broken.py", run.stdout)
        self.assertNotIn("Unexpected adb call", run.stdout)

    def kept(self):
        return {path.name: path.read_text() for path in (self.evidence / "check_b_broken").iterdir()}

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

    def test_a_copy_that_fails_changes_no_result(self):
        self.check_results(self.run_checks("tee"))

    def test_evidence_of_an_earlier_run_is_replaced(self):
        for check in ("check_a_first", "check_b_broken"):
            (self.evidence / check).mkdir(parents=True)
            (self.evidence / check / "earlier.txt").write_text("from an earlier run")
        self.check_results(self.run_checks())
        self.assertFalse((self.evidence / "check_a_first").exists())
        self.assertNotIn("earlier.txt", self.kept())

    def test_nothing_is_kept_without_the_folder_named(self):
        run = self.run_checks(evidence=False)
        self.check_results(run)
        self.assertFalse(self.evidence.exists())
        self.assertNotIn("Kept the evidence", run.stdout)


if __name__ == "__main__":
    unittest.main()

"""Exercise the release wrapper with simulated XCTest output on Linux and macOS."""
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

WRAPPER = Path(__file__).resolve().with_name("simulator.sh")


class SimulatorTests(unittest.TestCase):
    def check_run(self, expected, *, passes=2, status=0, fail="", device="iPhone"):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            work = root / "private logs"
            app = root / "tests/ios/ReferenceApp"
            app.mkdir(parents=True)
            (app / "ReferenceAppTests.swift").write_text("func testOne() {}\nfunc testTwo() {}\n")
            (app / "run.sh").write_text("""\
echo 'raw diagnostic' >&2
for ((i=1; i<=PASSES; i++)); do echo "Test Case 'test$i' passed (0.2 seconds)."; done
exit "$STATUS"
""")
            # Use a deterministic workspace to check cleanup even before a simulator exists.
            (root / "mktemp").write_text('#!/bin/sh\nmkdir "$WORK" && echo "$WORK"\n')
            (root / "xcrun").write_text("""\
#!/bin/sh
case "$2" in
    list) echo '{"runtimes":[{"version":"27.2","identifier":"iOS-27-2","isAvailable":true,"platform":"iOS"}]}' ;;
    create) [ "$FAIL" != create ] || exit 11; echo simulator-id ;;
    boot|shutdown) exit 0 ;;
    delete) echo "$3" >> deleted; [ "$FAIL" != delete ] || exit 12 ;;
    *) exit 13 ;;
esac
""")
            for command in ("mktemp", "xcrun"):
                (root / command).chmod(0o755)
            env = dict(os.environ, PATH=tmp + os.pathsep + os.environ["PATH"], WORK=str(work),
                       PASSES=str(passes), STATUS=str(status), FAIL=fail)
            result = subprocess.run(["/bin/bash", WRAPPER, device, "newest", "App.app"],
                                    cwd=root, env=env, capture_output=True, text=True, timeout=30)
            self.assertEqual(expected, result.returncode, result.stderr)
            self.assertFalse(work.exists(), "Raw simulator workspace was retained")
            deleted = root / "deleted"
            if fail == "create":
                self.assertFalse(deleted.exists())
                return
            self.assertEqual("simulator-id\n", deleted.read_text())
            summary = (root / "artifacts/results.txt").read_text()
            self.assertEqual(passes, summary.count(" passed ("))
            self.assertNotIn("raw diagnostic", summary + result.stdout + result.stderr)

    def test_complete_and_incomplete_suites(self):
        self.check_run(0)
        self.check_run(1, passes=1)
        self.check_run(0, device="iPad", passes=6)

    def test_complete_pass_count_cannot_mask_runner_failure(self):
        self.check_run(65, status=65)
        self.check_run(65, status=65, fail="delete")

    def test_simulator_lifecycle_failures(self):
        self.check_run(11, fail="create")
        self.check_run(12, fail="delete")


if __name__ == "__main__":
    unittest.main()

"""Exercise the release wrapper with simulated XCTest output on Linux and macOS."""
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

WRAPPER = Path(__file__).resolve().with_name("simulator.sh")
UUID = "0A1B2C3D-4E5F-6789-ABCD-EF0123456789"
# Shaped like lines from CI logs, shortened. The UUIDs were added: no failure line in those
# logs held one. The <unknown> line, a failure with no source location, was not in them either.
FAILURE_LOG = f"""\
2026-12-24 23:23:56.603220+0000 ReferenceAppTests-Runner[79732:209006] raw diagnostic {UUID}
    t =    61.65s     raw diagnostic for app with pid 20759
/Users/runner/work/oahu/ReferenceAppTests.swift:937: error: -[ReferenceAppTests.ReferenceAppTests testMove] : XCTAssertGreaterThan failed: ("222.0") is not greater than ("326.0")
/Users/runner/work/oahu/ReferenceAppTests.swift:22: error: -[ReferenceAppTests.ReferenceAppTests testLaunch] : Failed to launch <XCUIApplicationImpl: 0x1086327c0 app at /Users/runner/Devices/{UUID}/ReferenceApp.app> on {UUID} via Xcode: Timed out while launching application via Xcode.
<unknown>:0: error: -[ReferenceAppTests.ReferenceAppTests testInbox] : XCTAssertTrue failed
Restarting after unexpected exit, crash, or test timeout; summary will include totals from previous launches.
Testing failed:
\tReferenceAppTests-Runner (31746) encountered an error (Early unexpected exit, operation never finished bootstrapping - no restart will be attempted. (Underlying Error: The test runner crashed while preparing to run tests: ReferenceAppTests-Runner at -[XCTWaiter(StallHandling) handleStalledWait:]))
\t/var/folders/5n/T/tmp.7kJUnsQtlM/DerivedData/Logs/Test/raw diagnostic.xcresult
"""
KEPT_LINES = """\
ReferenceAppTests.swift:937: error: -[ReferenceAppTests.ReferenceAppTests testMove] : XCTAssertGreaterThan failed: ("222.0") is not greater than ("326.0")
ReferenceAppTests.swift:22: error: -[ReferenceAppTests.ReferenceAppTests testLaunch] : Failed to launch <XCUIApplicationImpl: 0x1086327c0 app at ReferenceApp.app> on <UUID> via Xcode: Timed out while launching application via Xcode.
<unknown>:0: error: -[ReferenceAppTests.ReferenceAppTests testInbox] : XCTAssertTrue failed
Restarting after unexpected exit, crash, or test timeout; summary will include totals from previous launches.
\tReferenceAppTests-Runner (31746) encountered an error (Early unexpected exit, operation never finished bootstrapping - no restart will be attempted. (Underlying Error: The test runner crashed while preparing to run tests: ReferenceAppTests-Runner at -[XCTWaiter(StallHandling) handleStalledWait:]))
"""


class SimulatorTests(unittest.TestCase):
    def check_run(self, expected, *, passes=2, status=0, fail="", device="iPhone", log="", kept=""):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            work = root / "private logs"
            app = root / "tests/ios/ReferenceApp"
            app.mkdir(parents=True)
            (app / "ReferenceAppTests.swift").write_text("func testOne() {}\nfunc testTwo() {}\n")
            (app / "run.sh").write_text("""\
echo 'raw diagnostic' >&2
for ((i=1; i<=PASSES; i++)); do echo "Test Case 'test$i' passed (0.2 seconds)."; done
printf '%s' "$LOG"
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
                       PASSES=str(passes), STATUS=str(status), FAIL=fail, LOG=log)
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
            model = "iPad Pro 13-inch (M5)" if device == "iPad" else "iPhone 18 Pro Max"
            cases = "".join(f"Test Case 'test{i}' passed (0.2 seconds).\n" for i in range(1, passes + 1))
            self.assertEqual(f"{model} iOS-27-2\n{cases}{kept}", summary)
            self.assertNotIn("raw diagnostic", summary + result.stdout + result.stderr)

    def test_complete_and_incomplete_suites(self):
        self.check_run(0)
        self.check_run(1, passes=1)
        self.check_run(0, device="iPad", passes=6)

    def test_complete_pass_count_cannot_mask_runner_failure(self):
        self.check_run(65, status=65)
        self.check_run(65, status=65, fail="delete")

    def test_failing_run_keeps_the_reasons_without_paths_or_identifiers(self):
        self.check_run(65, status=65, passes=1, log=FAILURE_LOG, kept=KEPT_LINES)

    def test_passing_run_keeps_only_names_and_outcomes(self):
        self.check_run(0, log=FAILURE_LOG)

    def test_simulator_lifecycle_failures(self):
        self.check_run(11, fail="create")
        self.check_run(12, fail="delete")


if __name__ == "__main__":
    unittest.main()

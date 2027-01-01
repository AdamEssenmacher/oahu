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
    def check_run(self, expected, *, passes=2, status=0, fail="", device="iPhone", log="", kept="", progress=""):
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
if [[ -n $WAIT_FOR ]]; then
    for ((i=0; i<100; i++)); do
        if grep -Fxq "$WAIT_FOR" artifacts/results.txt; then exit "$STATUS"; fi
        sleep 0.05
    done
    exit 97
fi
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
                       PASSES=str(passes), STATUS=str(status), FAIL=fail, LOG=log,
                       WAIT_FOR=progress.strip().split("\n")[-1])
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
            self.assertEqual(f"{model} iOS-27-2\n{progress}{cases}{kept}", summary)
            self.assertEqual([line for line in result.stdout.splitlines() if line.startswith("Progress ")],
                             progress.splitlines())
            self.assertNotIn("raw diagnostic", summary + result.stdout + result.stderr)

    def test_progress_is_available_while_running_and_does_not_count_as_a_pass(self):
        log = ("Test Case '-[ReferenceAppTests.ReferenceAppTests testOne]' started.\n"
               "Test Case '-[ReferenceAppTests.ReferenceAppTests testOne]' passed (0.2 seconds).\n"
               "Test Case '-[ReferenceAppTests.ReferenceAppTests testPrivate]' started.\n"
               "Test Case '-[ReferenceAppTests.ReferenceAppTests testTwo]' started. raw diagnostic\n"
               "Test Case '-[ReferenceAppTests.ReferenceAppTests testTwo]' started.\n")
        self.check_run(1, passes=0, log=log, kept=log.splitlines(keepends=True)[1],
                       progress="Progress testOne started\nProgress testOne passed\nProgress testTwo started\n")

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


APP = "com.adamessenmacher.oahu.referenceapp"
NAMES = ["testA", "testB", "testC"]
QUIT = f"Failed to terminate {APP}:27018: Failed to terminate {APP}:0"
LAUNCH = f"Failed to launch <XCUIApplicationImpl: 0x1 {APP} at /x> via Xcode: Timed out while launching application"
QUERY = "Failed to get matching snapshot: Timed out while evaluating UI query."
CHECK = "XCTAssertTrue failed"
RESTART = "\nRestarting after unexpected exit, crash, or test timeout; summary will include totals from previous launches.\n"
SUITE = "ReferenceAppTests.ReferenceAppTests"


def suite(failures=None, *, names=NAMES, crashed=(), extra="", quits=NAMES):
    """What xcodebuild prints when each test launches the app and those in quits quit it, a line for each step. The
    runner starts again after a test that failed or crashed, and other output splits the list of failing tests."""
    failures = failures or {}
    log = ""
    for name in names:
        log += (f"Test Case '-[{SUITE} {name}]' started.\n    t =     0.04s     Launch {APP}\n"
                f"    t =     0.05s         Terminate {APP}:1\n")
        if name in quits:
            log += f"    t =    12.30s Terminate {APP}:27018\n"
        if name in failures:
            log += f"/oahu/ReferenceAppTests.swift:821: error: -[{SUITE} {name}] : {failures[name]}\n"
        if name not in crashed:
            log += f"Test Case '-[{SUITE} {name}]' {'failed' if name in failures else 'passed'} (1.0 seconds).\n"
        if name in failures or name in crashed:
            log += RESTART
    failed = [name for name in names if name in failures or name in crashed]
    return log + extra + ("Failing tests:\n\nTest session results, code coverage, and logs:\n\t/x.xcresult\n\n"
                          + "".join(f"\tReferenceAppTests.{name}()\n" for name in failed)
                          + "\n** TEST FAILED **\n" if failed else "** TEST SUCCEEDED **\n")


class TimeOutTests(unittest.TestCase):
    def check_run(self, expected, first, second=None, *, again=(), runtime="newest"):
        """Runs the wrapper on a suite of NAMES that prints first and then second, each failing when it says FAILED."""
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            app = root / "tests/ios/ReferenceApp"
            app.mkdir(parents=True)
            (app / "ReferenceAppTests.swift").write_text("".join(f"func {name}() {{}}\n" for name in NAMES))
            (app / "run.sh").write_text("""\
echo "$PROBE_SIMULATOR $*" >> calls
log=log$(wc -l < calls | tr -d ' ')
cat "$log" || exit 99
! grep -q 'TEST FAILED' "$log" || exit 65
""")
            for number, log in ((1, first), (2, second)):
                if log is not None:
                    (root / f"log{number}").write_text(log)
            (root / "xcrun").write_text("""\
#!/bin/sh
case "$2" in
    list) echo '{"runtimes":[{"version":"'$RUNTIME'","identifier":"iOS-'$(echo $RUNTIME | tr . -)'","isAvailable":true,"platform":"iOS"}]}' ;;
    create) echo simulator-id ;;
esac
""")
            (root / "xcrun").chmod(0o755)
            env = dict(os.environ, PATH=tmp + os.pathsep + os.environ["PATH"],
                       RUNTIME="27.2" if runtime == "newest" else runtime)
            env.pop("GITHUB_ACTIONS", None)
            result = subprocess.run(["/bin/bash", WRAPPER, "iPhone", runtime, "App.app"],
                                    cwd=root, env=env, capture_output=True, text=True, timeout=30)
            self.assertEqual(expected, result.returncode, result.stdout + result.stderr)
            calls = ["simulator-id App.app"]
            if again:
                only = " -only-testing:ReferenceAppTests/ReferenceAppTests/"
                calls.append("simulator-id --installed" + "".join(only + name for name in again))
            self.assertEqual(calls, (root / "calls").read_text().splitlines())
            summary = (root / "artifacts/results.txt").read_text()
            names = " ".join(again)
            self.assertEqual(int(bool(again)), summary.count("Run once more after a time-out: "))
            self.assertEqual(int(bool(again)), result.stdout.count("::warning "))
            if again:
                self.assertIn(f"Run once more after a time-out: {names}\n", summary)
                self.assertIn(f"::warning title=Tests run once more after a time-out::iPhone: {names}\n", result.stdout)
                self.assertIn(": error: -[", summary, "The time-out's own message was dropped")

    def test_each_time_out_runs_once_more(self):
        for message in (QUIT, LAUNCH, QUERY):
            with self.subTest(message):
                self.check_run(0, suite({"testB": message}), suite(names=["testB"]), again=["testB"])
        self.check_run(0, suite({"testA": QUERY, "testC": QUIT}), suite(names=["testA", "testC"]),
                       again=["testA", "testC"])

    def test_an_app_that_a_launch_could_not_quit_runs_again_with_the_test_that_left_it(self):
        self.check_run(0, suite({"testB": QUIT}, quits=["testC"]), suite(names=["testA", "testB"]),
                       again=["testA", "testB"])

    def test_the_second_run_decides_and_has_to_pass_every_test(self):
        first = suite({"testB": QUIT}, quits=["testC"])
        for second in (suite({"testB": QUIT}, names=["testA", "testB"]),
                       suite({"testB": CHECK}, names=["testA", "testB"])):
            self.check_run(65, first, second, again=["testA", "testB"])
        # testA passed the first time, so only the second run's own count shows that it did not run.
        self.check_run(1, first, suite(names=["testB"]), again=["testA", "testB"])
        self.check_run(1, first, suite(names=["testB", "testC"]), again=["testA", "testB"])

    def test_other_failures_are_left_as_they_are(self):
        for name, log in {
            "a failed check": suite({"testB": CHECK}),
            "a failed check beside a time-out": suite({"testA": QUIT, "testB": CHECK}),
            "a crash": suite(crashed=["testB"]),
            "a crash beside a time-out": suite({"testA": QUIT}, crashed=["testB"]),
            "a crash of the last test, after which nothing starts again": "".join(
                suite({"testA": QUIT}, crashed=["testC"]).rsplit(RESTART, 1)),
            "a restart after a test that passed, and none after the time-out": "".join(
                suite({"testC": QUIT}).rsplit(RESTART, 1)).replace("testA]' passed (1.0 seconds).\n",
                                                                   "testA]' passed (1.0 seconds).\n" + RESTART),
            "two restarts after one time-out": suite({"testB": QUIT}).replace(RESTART, RESTART * 2),
            "a restart while the next test runs": suite({"testA": QUIT}).replace(
                RESTART, "").replace("testB]' started.\n", "testB]' started.\n" + RESTART),
            "a runner that restarted without a failed test": suite({"testA": QUIT}, extra=RESTART),
            "a runner that broke off": suite({"testA": QUIT}, extra="Testing failed:\n\tReferenceAppTests-Runner (3) "
                                             "encountered an error (Early unexpected exit)\n\n"),
            "another app that did not quit": suite({"testA": QUIT.replace(APP, "com.apple.mobileslideshow")}),
        }.items():
            with self.subTest(name):
                self.check_run(65, log)

    def test_an_older_ios_runs_once(self):
        self.check_run(65, suite({"testB": QUIT}), runtime="17.5")


if __name__ == "__main__":
    unittest.main()

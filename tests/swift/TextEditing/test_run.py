"""Exercise the text-editing UI tests' runner with simulated xcodebuild output on Linux and macOS."""
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

RUNNER = Path(__file__).resolve().with_name("run.sh")
APP = "com.adamessenmacher.oahu.tests.TextEditing"
SUCCEEDED, FAILED = "** TEST SUCCEEDED **\n", "** TEST FAILED **\n"
# The messages the newest hosted iOS gave, the path in the first shortened.
LAUNCH = (f"Failed to launch <XCUIApplicationImpl: 0x1086327c0 {APP} at /Users/runner/TextEditing.app> via Xcode: "
          "Timed out while launching application via Xcode.")
QUIT = f"Failed to terminate {APP}:14964: Failed to terminate {APP}:0"
QUERY = "Failed to get matching snapshot: Timed out while evaluating UI query."
CHECK = 'XCTAssertEqual failed: ("red") is not equal to ("primary")'
RUNNER_DIED = ("Testing failed:\n\tTextEditingUITests-Runner (31746) encountered an error (Early unexpected exit, "
               "operation never finished bootstrapping - no restart will be attempted.)\n\n")


def summary(count, failed=0):
    return f"\t Executed {count} tests, with {failed} failures (0 unexpected) in 1.0 (1.1) seconds\n"


def error(name, message):
    return f"/oahu/TextEditingUITests.swift:22: error: -[TextEditingUITests.TextEditingUITests {name}] : {message}\n"


def started(*names, launches=None):
    """The start of each test, and its launches of the app: one, unless launches says how many."""
    return "".join(f"Test Case '-[TextEditingUITests.TextEditingUITests {name}]' started.\n"
                   + f"    t =     0.07s     Launch {APP}\n" * (launches or {}).get(name, 1) for name in names)


def failing(*failures, crashed=(), extra="", order=None, launches=None):
    """A run in which each (test, message) failed and each of crashed ended without a message, after test0 passed."""
    names = sorted({name for name, _ in failures} | set(crashed))
    return (started(*(order or ["test0", *names]), launches=launches) + "".join(error(*failure) for failure in failures)
            + extra + summary(65, len(names)) + "Failing tests:\n"
            + "".join(f"\tTextEditingUITests.{name}()\n" for name in names) + "\n" + FAILED)


class RunTests(unittest.TestCase):
    def check(self, expected, first, second=None, *, retry="true", again=()):
        """Runs the script on what xcodebuild prints the first and second time, each with 65 when it says FAILED."""
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for number, log in ((1, first), (2, second)):
                if log is not None:
                    (root / f"log{number}").write_text(log)
            (root / "xcodebuild").write_text("""\
#!/bin/sh
echo "$@" >> "$ROOT/calls"
log=$ROOT/log$(wc -l < "$ROOT/calls" | tr -d ' ')
cat "$log" || exit 99
! grep -q 'TEST FAILED' "$log" || exit 65
""")
            (root / "xcodebuild").chmod(0o755)
            (root / "work").mkdir()
            env = dict(os.environ, PATH=tmp + os.pathsep + os.environ["PATH"], ROOT=tmp, TMPDIR=str(root / "work"))
            result = subprocess.run(["/bin/bash", RUNNER, "UDID", *([retry] if retry else [])],
                                    env=env, capture_output=True, text=True, timeout=30)
            self.assertEqual(expected, result.returncode, result.stdout + result.stderr)
            self.assertEqual([], list((root / "work").iterdir()), "The work folder was kept")
            command = "test -scheme TextEditing -destination platform=iOS Simulator,id=UDID"
            calls = [command]
            if again:
                only = " -only-testing:TextEditingUITests/TextEditingUITests/"
                calls.append(command + "".join(only + name for name in again))
            self.assertEqual(calls, (root / "calls").read_text().splitlines())
            title = "::warning title=Tests run once more after a time-out::"
            self.assertEqual([title + " ".join(again) + "; search the log for 'error: -['."] if again else [],
                             [line for line in result.stdout.splitlines() if title in line])
            return result.stdout

    def test_a_passing_run_runs_once(self):
        self.check(0, summary(65) + SUCCEEDED)

    def test_each_time_out_runs_once_more(self):
        for message, again in ((LAUNCH, ["testA"]), (QUIT, ["test0", "testA"]), (QUERY, ["testA"])):
            with self.subTest(message):
                output = self.check(0, failing(("testA", message)), summary(len(again)) + SUCCEEDED, again=again)
                self.assertIn(message, output)

    def test_all_the_timed_out_tests_run_once_more_together(self):
        self.check(0, failing(("testB", QUIT), ("testA", QUERY)), summary(2) + SUCCEEDED, again=["testA", "testB"])

    def test_an_app_that_did_not_quit_runs_again_with_the_test_that_left_it(self):
        order = ["testA", "testB1", "testB_2", "testC", "testD"]
        for failures, launches, again in (
            ([("testC", QUIT)], {}, ["testB_2", "testC"]),
            ([("testB1", QUIT), ("testB_2", QUIT)], {}, ["testA", "testB1", "testB_2"]),
            ([("testB1", QUERY), ("testD", QUIT)], {}, ["testB1", "testC", "testD"]),
            ([("testC", QUERY)], {}, ["testC"]), ([("testC", LAUNCH)], {}, ["testC"]),
            # A test that launches nothing leaves the app of an earlier one, and a second launch quits the test's own.
            ([("testD", QUIT)], {"testC": 0}, ["testB_2", "testD"]),
            ([("testD", QUIT)], {"testC": 0, "testB_2": 0}, ["testB1", "testD"]),
            ([("testC", QUIT)], {"testB_2": 3}, ["testB_2", "testC"]),
            ([("testC", QUIT)], {"testC": 2}, ["testC"]), ([("testA", QUIT)], {"testA": 2}, ["testA"]),
        ):
            with self.subTest(failures, launches=launches):
                self.check(0, failing(*failures, order=order, launches=launches), summary(len(again)) + SUCCEEDED,
                           again=again)

    def test_the_second_run_decides_and_is_the_last(self):
        self.check(65, failing(("testA", QUIT)), failing(("testA", QUIT)), again=["test0", "testA"])
        self.check(65, failing(("testA", QUERY)), failing(("testA", CHECK)), again=["testA"])

    def test_the_second_run_has_to_run_every_timed_out_test(self):
        two = failing(("testA", QUERY), ("testB", QUIT))
        self.check(1, two, summary(1) + SUCCEEDED, again=["testA", "testB"])
        self.check(1, two, summary(0) + SUCCEEDED, again=["testA", "testB"])
        self.check(1, two, summary(2), again=["testA", "testB"])

    def test_other_failures_are_left_as_they_are(self):
        for name, log in {
            "a failed check": failing(("testA", CHECK)),
            "a failed check beside a time-out": failing(("testA", QUIT), ("testB", CHECK)),
            "a failed check in the test that timed out": failing(("testA", QUIT), ("testA", CHECK)),
            "a check that quotes a time-out": failing(("testA", f"{CHECK} - {QUIT}")),
            "a launch that failed at once": failing(("testA", LAUNCH.replace("Timed out while", "Crashed while"))),
            "a query that found nothing": failing(("testA", QUERY.replace("Timed out while", "No match while"))),
            "a quit that failed for a reason": failing(("testA", QUIT[:QUIT.rindex("Failed")] + "crashed in main")),
            "another app that did not quit": failing(("testA", QUIT.replace(APP, "com.apple.mobileslideshow"))),
            "an app that did not quit and that no launch shows": failing(("testA", QUIT), launches={"test0": 0}),
            "one such app beside another": failing(("testA", QUIT), ("testB", QUIT), launches={"test0": 0}),
            "a crash": failing(crashed=["testA"]),
            "a crash beside a time-out": failing(("testA", QUIT), crashed=["testB"]),
            "a restarted runner": failing(("testA", QUIT), extra="Restarting after unexpected exit, crash, or test "
                                          "timeout; summary will include totals from previous launches.\n"),
            "a runner that broke off": failing(("testA", QUIT), extra=RUNNER_DIED),
            "a runner that broke off in other words": failing(("testA", QUIT), extra="Testing failed:\n\tThe test "
                                                              "runner exited before finishing running tests.\n\n"),
            "a restarted runner after a line cut short": failing(("testA", QUIT), extra="cutRestarting after "
                                                                 "unexpected exit, crash, or test timeout\n"),
            "a runner that never began": RUNNER_DIED + FAILED,
            "a time-out xcodebuild does not list": error("testA", QUIT) + FAILED,
        }.items():
            with self.subTest(name):
                self.check(65, log)

    def test_a_run_without_its_success_line_or_its_tests_is_not_run_again(self):
        self.check(1, summary(65))
        self.check(1, summary(0) + SUCCEEDED)

    def test_no_test_runs_again_unless_asked(self):
        for retry in ("false", ""):
            self.check(65, failing(("testA", QUIT)), retry=retry)

    def test_keys_typed_again_are_counted_over_both_runs(self):
        typed = "    t =     9.10s UIKit received 1 of the keys of 'abc'; typing 'bc' again\n"
        output = self.check(0, typed + failing(("testA", QUIT)), typed + summary(2) + SUCCEEDED,
                            again=["test0", "testA"])
        self.assertIn("typed keys again 2 times", output)
        self.assertIn("typed keys again 1 times", self.check(0, typed + summary(65) + SUCCEEDED))
        self.assertNotIn("typed keys again", self.check(0, summary(65) + SUCCEEDED))


if __name__ == "__main__":
    unittest.main()

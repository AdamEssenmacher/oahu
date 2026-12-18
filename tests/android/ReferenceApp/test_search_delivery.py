"""Exercise the log and outcome rules without an emulator."""

import unittest

from search_delivery import InputDeliveryError, classify


def message(tag, body, pid=42):
    return f"12-17 17:28:34.998 {pid} 42 I {tag}: {body}"


def edits(keys):
    return [message("OahuSearch", f"edit {key} ok") for key in keys]


start = message("OahuSearch", "token", pid=123)
end = message("OahuSearch", "token-end", pid=124)
timeout = message("InputMethodManager", "Timeout waiting for IME to handle input event after 2500 ms")


class SearchDeliveryTests(unittest.TestCase):
    def test_burst_or_batched_edits(self):
        for events in [edits("map"), edits(["ma", "p"]), edits(["map"])]:
            classify([start, *events, end], "token", "42", "MAP", "MAP")

    def test_timed_out_duplicate_still_fails(self):
        for keys in ["mmap", "mamp", "mapm"]:
            with self.assertRaises(InputDeliveryError):
                classify([start, timeout, *edits(keys), end], "token", "42", keys.upper(), keys.upper())

    def test_unrelated_timeouts_do_not_explain_a_duplicate(self):
        other = message("InputMethodManager", "Timeout waiting for IME to handle input event", pid=77)
        with self.assertRaisesRegex(AssertionError, "Inconclusive"):
            classify([timeout, start, other, *edits("mmap"), end, timeout], "token", "42", "MMAP", "MMAP")

    def test_timeout_cannot_hide_bad_settlement(self):
        for field, query in [("MMAP", "MMAP"), ("MA", "MA"), ("MAP", "MA"), ("map", "MAP")]:
            with self.assertRaisesRegex(AssertionError, "Settlement mismatch"):
                classify([start, timeout, *edits("map"), end], "token", "42", field, query)
        bad = message("OahuSearch", "edit a wrong")
        with self.assertRaisesRegex(AssertionError, "Settlement mismatch"):
            classify([start, timeout, *edits("m"), bad, *edits("p"), end], "token", "42", "MAP", "MAP")

    def test_incomplete_evidence_never_passes(self):
        for events in [[start, end], [start, *edits("map")], [*edits("map"), end], [start, *edits("?"), end]]:
            with self.assertRaisesRegex(AssertionError, "Inconclusive"):
                classify(events, "token", "42", "MAP", "MAP")

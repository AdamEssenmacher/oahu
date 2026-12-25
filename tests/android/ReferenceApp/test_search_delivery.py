"""Exercise the log and outcome rules without an emulator."""

import unittest
from unittest.mock import Mock, patch
from xml.etree.ElementTree import fromstring

from search_delivery import InputDeliveryError, check_notes, classify, classify_notes, wait_for_title_focus


def message(tag, body, pid=42):
    return f"12-17 17:28:34.998 {pid} 42 I {tag}: {body}"


def edits(keys):
    return [message("OahuSearch", f"edit {key} ok") for key in keys]


start = message("OahuSearch", "token", pid=123)
end = message("OahuSearch", "token-end", pid=124)
timeout = message("InputMethodManager", "Timeout waiting for IME to handle input event after 2500 ms")


class SearchDeliveryTests(unittest.TestCase):
    @patch("search_delivery.time.sleep")
    def test_waits_for_title_instead_of_a_focused_notes_field(self, _):
        def field(label, focus):
            return fromstring(f'<node class="android.widget.EditText" focused="{focus}">'
                              f'<node text="{label}"/></node>')

        screen = Mock(side_effect=[[], [field("Title", "false"), field("Notes", "true")],
                                   [field("Title", "true")]])
        wait_for_title_focus(screen)
        self.assertEqual(screen.call_count, 3)

    @patch("search_delivery.time.sleep")
    @patch("search_delivery.time.monotonic", side_effect=[0, 1, 46])
    def test_missing_focus_never_accepts_a_burst(self, _, __):
        with self.assertRaisesRegex(AssertionError, "Title did not receive focus"):
            wait_for_title_focus(lambda: [])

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


class NotesDeliveryTests(unittest.TestCase):
    def check(self, chunks, field="ONE\nTWO", extra=()):
        lines = [message("OahuNotes", "token", pid=123), *extra]
        lines.extend(message("OahuNotes", f"edit {chunk} ok") for chunk in chunks)
        lines.append(message("OahuNotes", "token-end", pid=124))
        classify_notes(lines, "token", "42", field)

    def test_individual_and_batched_edits(self):
        self.check("one|two")
        self.check(["one", "|", "two"])

    def test_lost_initial_character_fails_even_when_settlement_agrees(self):
        with self.assertRaises(InputDeliveryError):
            self.check("ne|two", "NE\nTWO")

    def test_missing_field_character_after_delivery_is_a_settlement_failure(self):
        with self.assertRaisesRegex(AssertionError, "Settlement mismatch"):
            self.check("one|two", "NE\nTWO", [timeout])

    def test_wrong_intermediate_value_cannot_be_hidden_by_final_text(self):
        with self.assertRaisesRegex(AssertionError, "Settlement mismatch"):
            self.check("ne|two", extra=[message("OahuNotes", "edit o wrong")])

    def test_unrelated_edits_cannot_supply_the_missing_character(self):
        with self.assertRaises(InputDeliveryError):
            self.check("ne|two", "NE\nTWO", [
                message("OahuNotes", "edit o ok", pid=77),
                message("OahuSearch", "edit o ok"),
            ])

    @patch("builtins.print")
    @patch("text_entry.time.sleep")
    def test_waits_for_notes_to_have_focus_before_the_first_key(self, _, __):
        log, marks = [], []

        def screen():
            # Focus moves from Title to Notes in the third read.
            log.append("read")
            focused = log.count("read") > 2
            notes = "ONE&#10;TWO" if "two" in log else ""
            return [fromstring(f'<node class="android.widget.EditText" text="{text}" focused="{str(focus).lower()}"/>')
                    for text, focus in [("From C#", not focused), (notes, focused)]]

        def adb(*args):
            if args[1] == "pidof":
                return "42"
            if args[1] == "log":
                marks.append(args[-1])
            if args[1] == "input":
                log.append(args[-1])
            edits = [f"edit {key} ok" for key in ["one", "|", "two"]]
            return "\n".join(message("OahuNotes", body) for body in [marks[0], *edits, marks[-1]])

        check_notes(adb, "app", screen, lambda label: log.append("tap " + label))
        self.assertEqual(log, ["tap Notes", "read", "read", "read", "one", "ENTER", "two", "read"])

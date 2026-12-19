"""Simulate secure form snapshots without an emulator or actual credentials."""

from unittest import TestCase
from unittest.mock import Mock, patch
from xml.etree.ElementTree import fromstring

from password_form import wait_for_form


def form(lengths=(3, 3), *, submit=False, focused=1):
    root = fromstring("""
        <node>
          <node class="android.widget.EditText" password="true"/>
          <node class="android.widget.EditText" password="true"/>
          <node clickable="true"><node text="Reset"/></node>
          <node clickable="true"><node text="Submit"/></node>
          <node clickable="true" enabled="true"><node text="Show password"/></node>
        </node>""")
    for index, length in enumerate(lengths):
        root[index].set("text", "•" * length)
        root[index].set("focused", str(index == focused).lower())
    root[2].set("enabled", str(any(lengths)).lower())
    root[3].set("enabled", str(submit).lower())
    return list(root.iter())


class PasswordTests(TestCase):
    @patch("password_form.time.sleep")
    def test_waits_for_focus_before_typing(self, _):
        screen = Mock(side_effect=[form((0, 0), focused=None), form((0, 0), focused=0)])
        wait_for_form(screen, (0, 0), focus=[0])
        self.assertEqual(screen.call_count, 2)

    @patch("password_form.time.sleep")
    def test_accepts_a_late_button_update_after_the_edit_arrives(self, _):
        screen = Mock(side_effect=[form((3, 2)), form(), form(submit=True)])
        wait_for_form(screen, (3, 3), submit=True, focus=[1])
        self.assertEqual(screen.call_count, 3)

    def test_missing_key_and_disabled_submit_are_distinguishable(self):
        for snapshot, reason in [(form((3, 2)), "requested edit"), (form(), "Submit stayed disabled")]:
            with self.subTest(reason), patch("password_form.time.monotonic", side_effect=[0, 16]):
                with self.assertRaisesRegex(AssertionError, reason) as error:
                    wait_for_form(lambda: snapshot, (3, 3), submit=True, focus=[1])
                self.assertNotIn("•", str(error.exception))

    def test_an_enabled_mismatch_fails_on_the_first_read(self):
        screen = Mock(side_effect=[form(submit=True), form()])
        with self.assertRaisesRegex(AssertionError, "mismatched"):
            wait_for_form(screen, (3, 3), focus=[1])
        self.assertEqual(screen.call_count, 1)

    def test_enabled_submit_cannot_be_hidden_by_a_later_edit(self):
        for observed, expected, submit in [
            ((3, 2), (3, 3), False),  # The deliberately mismatched third character.
            ((3, 3), (3, 2), False),  # Deleting that character cannot create a match.
            ((3, 2), (3, 3), True),   # The correction to a match.
            ((0, 0), (1, 0), False),  # The first keystroke.
            ((1, 1), (0, 0), False),  # Reopening must start empty.
        ]:
            with self.subTest(observed=observed, expected=expected, submit=submit):
                screen = Mock(side_effect=[form(observed, submit=True), form(expected, submit=submit)])
                with self.assertRaisesRegex(AssertionError, "empty or mismatched"):
                    wait_for_form(screen, expected, submit=submit)
                self.assertEqual(screen.call_count, 1)

    @patch("password_form.time.sleep")
    def test_deleting_a_mismatched_character_can_take_two_reads(self, _):
        screen = Mock(side_effect=[form(), form((3, 2))])
        wait_for_form(screen, (3, 2), focus=[1])
        self.assertEqual(screen.call_count, 2)

    @patch("password_form.time.sleep")
    def test_a_previous_valid_match_can_still_be_visible_while_submitting(self, _):
        screen = Mock(side_effect=[form(submit=True), form((0, 0))])
        wait_for_form(screen, (0, 0), submitted_lengths=(3, 3))
        self.assertEqual(screen.call_count, 2)

    def test_only_the_submitted_match_can_remain_enabled_while_clearing(self):
        screen = Mock(side_effect=[form((1, 1), submit=True), form((0, 0))])
        with self.assertRaisesRegex(AssertionError, "mismatched"):
            wait_for_form(screen, (0, 0), submitted_lengths=(3, 3))
        self.assertEqual(screen.call_count, 1)

    def test_unprotected_control_fails_immediately(self):
        snapshot = form()
        snapshot[1].set("password", "false")
        with self.assertRaisesRegex(AssertionError, "secure input"):
            wait_for_form(lambda: snapshot, (3, 3))

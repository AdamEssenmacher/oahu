"""Exercise how a check types into a text field, with a stand-in for the device and no emulator."""

import io
import itertools
import unittest
from contextlib import redirect_stdout
from unittest.mock import patch
from xml.etree.ElementTree import Element, SubElement

from text_entry import type_over_hour, type_text, wait_for_focus


def on(text):
    return ((text, True),)


def off(text):
    return ((text, False),)


def tree(fields):
    # The text fields of one read in tree order, each with its text and focus, under a heading that shows the saved
    # title, as the task detail does. Only a text field's own text counts.
    root = Element("node", {"class": "android.widget.FrameLayout", "bounds": "[0,0][1080,2400]"})
    SubElement(root, "node", {"class": "android.widget.TextView", "text": "Check the proof",
                              "bounds": "[40,100][1040,200]"})
    for index, (text, focused) in enumerate(fields):
        top = 300 + 200 * index
        SubElement(root, "node", {"class": "android.widget.EditText", "text": text, "focused": str(focused).lower(),
                                  "bounds": f"[40,{top}][1040,{top + 120}]"})
    return list(root.iter())


class Device:
    """Answers each read with the next fields and records reads and inputs in the order they happen."""

    def __init__(self, reads):
        # A helper that never stops reading runs out of reads rather than hanging the tests.
        self.reads = itertools.islice(reads, 1000)
        self.log = []
        self.clock = 0

    def screen(self):
        # Each read takes one second of the clock that `now` gives a test.
        fields = next(self.reads)
        self.clock += 1
        self.log.append(fields)
        return tree(fields)

    def now(self):
        return self.clock

    def adb(self, *args):
        if args[:2] != ("shell", "input"):
            raise AssertionError(f"Unexpected adb call {args}")
        self.log.append(args[2:])

    def inputs(self):
        # A read is a tuple of fields, empty when no text field is on screen. An input starts with its command.
        return [event for event in self.log if event and isinstance(event[0], str)]


def enter(device, text, **options):
    output = io.StringIO()
    with redirect_stdout(output):
        type_text(device.screen, device.adb, text, **options)
    return output.getvalue().splitlines()


@patch("text_entry.time.sleep")
class TypingTests(unittest.TestCase):
    def test_text_that_arrives_is_typed_once_with_no_other_key(self, _):
        device = Device([on(""), on("Check the proof"), on("Check the proof")])
        self.assertEqual(enter(device, "Check the proof"), [])
        self.assertEqual(device.log, [on(""), ("text", "Check%sthe%sproof"), on("Check the proof"),
                                      on("Check the proof")])

    def test_a_suffix_goes_after_the_prefix_with_one_move_to_the_end(self, _):
        device = Device([on("Check the proof"), on("Check the proof draft"), on("Check the proof draft")])
        self.assertEqual(enter(device, " draft", prefix="Check the proof"), [])
        self.assertEqual(device.log, [on("Check the proof"), ("keyevent", "KEYCODE_MOVE_END"), ("text", "%sdraft"),
                                      on("Check the proof draft"), on("Check the proof draft")])

    def test_the_first_key_waits_for_the_field_to_have_focus_and_hold_the_prefix(self, _):
        device = Device([off(""), on("Draft"), off(""), on(""), on("Print copies"), on("Print copies")])
        self.assertEqual(enter(device, "Print copies"), [])
        self.assertEqual(device.log, [off(""), on("Draft"), off(""), on(""), ("text", "Print%scopies"),
                                      on("Print copies"), on("Print copies")])

    def test_a_lost_first_key_is_cleared_and_typed_again(self, _):
        device = Device([on(""), on("heck the proof"), on("heck the proof"), on("heck the proof"), on(""), on(""),
                         on("Check the proof"), on("Check the proof")])
        output = enter(device, "Check the proof")
        self.assertEqual(device.log, [
            on(""), ("text", "Check%sthe%sproof"), on("heck the proof"), on("heck the proof"),
            on("heck the proof"), ("keyevent", "KEYCODE_MOVE_END", *["DEL"] * 14), on(""), on(""),
            ("text", "Check%sthe%sproof"), on("Check the proof"), on("Check the proof")])
        self.assertEqual(output, ["Attempt 1 left 'heck the proof' after typing 'Check the proof'. "
                                  "Typing 'Check the proof' again, attempt 2 of 3."])

    def test_a_word_replaced_on_enter_is_typed_again_before_anything_else_is_sent(self, _):
        draft, replaced = "Check the proof draft", "Check the proof on it"
        device = Device([on("Check the proof"), on(draft), off(replaced), off(replaced), off(replaced), on(replaced),
                         on("Check the proof"), on("Check the proof"), on(draft), on(draft), on(draft)])
        output = enter(device, " draft", prefix="Check the proof", commit="ENTER")
        self.assertEqual(device.log, [
            on("Check the proof"), ("keyevent", "KEYCODE_MOVE_END"), ("text", "%sdraft"), on(draft),
            ("keyevent", "ENTER"), off(replaced), off(replaced),
            off(replaced), ("tap", "540", "360"), on(replaced),
            ("keyevent", "KEYCODE_MOVE_END", *["DEL"] * 6), on("Check the proof"), on("Check the proof"),
            ("text", "%sdraft"), on(draft), ("keyevent", "ENTER"), on(draft), on(draft)])
        self.assertEqual(output, ["Attempt 1 left 'Check the proof on it' after ENTER. "
                                  "Typing ' draft' again, attempt 2 of 3."])

    def test_enter_waits_for_two_reads_of_the_text_after_it(self, _):
        draft, replaced = "Check the proof draft", "Check the proof on it"
        device = Device([on("Check the proof"), on(draft), on(draft), on(replaced), on(replaced), on(replaced),
                         on("Check the proof"), on("Check the proof"), on(draft), on(draft), on(draft)])
        output = enter(device, " draft", prefix="Check the proof", commit="ENTER")
        self.assertEqual(device.inputs(), [
            ("keyevent", "KEYCODE_MOVE_END"), ("text", "%sdraft"), ("keyevent", "ENTER"),
            ("keyevent", "KEYCODE_MOVE_END", *["DEL"] * 6), ("text", "%sdraft"), ("keyevent", "ENTER")])
        self.assertEqual(len(output), 1)

    def test_clearing_deletes_only_what_follows_the_prefix(self, _):
        device = Device([on("Check the proof"), on("Check the proof dr"), on("Check the proof dr"),
                         on("Check the proof dr"), on("Check the proof"), on("Check the proof"),
                         on("Check the proof draft"), on("Check the proof draft")])
        enter(device, " draft", prefix="Check the proof")
        self.assertEqual(device.inputs(), [
            ("keyevent", "KEYCODE_MOVE_END"), ("text", "%sdraft"),
            ("keyevent", "KEYCODE_MOVE_END", "DEL", "DEL", "DEL"), ("text", "%sdraft")])

    def test_clearing_that_leaves_text_ends_the_attempt_and_the_next_clears_the_rest(self, _):
        device = Device([on(""), on("heck"), on("heck"), on("heck"), on("h"), on("h"), on("h"), on(""), on(""),
                         on("Check"), on("Check")])
        output = enter(device, "Check")
        self.assertEqual(device.inputs(), [
            ("text", "Check"), ("keyevent", "KEYCODE_MOVE_END", "DEL", "DEL", "DEL", "DEL"),
            ("keyevent", "KEYCODE_MOVE_END", "DEL"), ("text", "Check")])
        self.assertEqual(output, [
            "Attempt 1 left 'heck' after typing 'Check'. Typing 'Check' again, attempt 2 of 3.",
            "Attempt 2 left 'h' after clearing back to ''. Typing 'Check' again, attempt 3 of 3."])

    def test_every_attempt_is_listed_when_the_field_never_holds_the_text(self, _):
        attempt = [on("heck the proof"), on("heck the proof"), on("heck the proof"), on(""), on("")]
        device = Device([on(""), *attempt * 3])
        output = io.StringIO()
        with redirect_stdout(output), self.assertRaises(AssertionError) as error:
            type_text(device.screen, device.adb, "Check the proof")
        self.assertEqual(str(error.exception), "Expected the field to hold 'Check the proof'. " + " ".join(
            f"Attempt {n} left 'heck the proof' after typing 'Check the proof'." for n in (1, 2, 3)))
        self.assertEqual(device.inputs().count(("text", "Check%sthe%sproof")), 3)
        self.assertEqual(len(output.getvalue().splitlines()), 2)

    def test_a_changed_prefix_fails_without_deleting_or_typing_again(self, _):
        device = Device([on("Check the proof"), on("Check th drafte proof"), on("Check th drafte proof")])
        output = io.StringIO()
        with redirect_stdout(output), self.assertRaises(AssertionError) as error:
            type_text(device.screen, device.adb, " draft", prefix="Check the proof")
        self.assertEqual(str(error.exception), "Expected the field to keep 'Check the proof' ahead of the typed text, "
                         "so nothing more was typed. Attempt 1 left 'Check th drafte proof' after typing ' draft'.")
        self.assertEqual(device.inputs(), [("keyevent", "KEYCODE_MOVE_END"), ("text", "%sdraft")])
        self.assertEqual(output.getvalue(), "")

    def test_a_field_after_another_text_field_is_read_at_its_own_place(self, _):
        # The focused field follows a title that holds other text throughout. A retry reads and clears that field.
        title = ("Check the proof", False)
        device = Device([(title, ("", True)), (title, ("ne", True)), (title, ("ne", True)), (title, ("ne", True)),
                         (title, ("", True)), (title, ("", True)), (title, ("one", True)), (title, ("one", True))])
        output = enter(device, "one")
        self.assertEqual(device.inputs(), [("text", "one"), ("keyevent", "KEYCODE_MOVE_END", "DEL", "DEL"),
                                           ("text", "one")])
        self.assertEqual(output, ["Attempt 1 left 'ne' after typing 'one'. Typing 'one' again, attempt 2 of 3."])

    def test_a_field_that_leaves_the_screen_fails_without_another_key(self, _):
        device = Device([on(""), (), ()])
        output = io.StringIO()
        with redirect_stdout(output), self.assertRaises(AssertionError) as error:
            type_text(device.screen, device.adb, "Check")
        self.assertEqual(str(error.exception), "Expected the text field to stay on screen. "
                         "Attempt 1 left no text field after typing 'Check'.")
        self.assertEqual(device.inputs(), [("text", "Check")])
        self.assertEqual(output.getvalue(), "")

    def test_a_retry_after_a_tap_moves_to_the_end_before_typing_after_the_prefix(self, _):
        # Nothing arrived in the attempt's 45 seconds and the field lost focus. The tap that brings focus back leaves
        # the caret where it tapped.
        prefix, draft = "Check the proof", "Check the proof draft"
        device = Device([on(prefix), *[off(prefix)] * 46, on(prefix), on(draft), on(draft)])
        with patch("text_entry.time.monotonic", device.now):
            output = enter(device, " draft", prefix=prefix)
        self.assertEqual(device.inputs(), [
            ("keyevent", "KEYCODE_MOVE_END"), ("text", "%sdraft"), ("tap", "540", "360"),
            ("keyevent", "KEYCODE_MOVE_END"), ("text", "%sdraft")])
        self.assertEqual(output, ["Attempt 1 left 'Check the proof' after typing ' draft'. "
                                  "Typing ' draft' again, attempt 2 of 3."])

    def test_a_prefix_lost_before_a_retry_is_put_down_to_the_attempt_that_left_it(self, _):
        draft, replaced = "Check the proof draft", "Check the proof on it"
        device = Device([on("Check the proof"), on(draft), on(replaced), on(replaced), on("Check on it")])
        output = io.StringIO()
        with redirect_stdout(output), self.assertRaises(AssertionError) as error:
            type_text(device.screen, device.adb, " draft", prefix="Check the proof", commit="ENTER")
        self.assertEqual(str(error.exception), "Expected the field to keep 'Check the proof' ahead of the typed text, "
                         "so nothing more was typed. Attempt 1 left 'Check the proof on it' after ENTER. "
                         "Attempt 1 left 'Check on it' when read again before attempt 2.")
        self.assertEqual(device.inputs(), [("keyevent", "KEYCODE_MOVE_END"), ("text", "%sdraft"),
                                           ("keyevent", "ENTER")])
        self.assertEqual(len(output.getvalue().splitlines()), 1)

    def test_waiting_for_focus_alone_reads_until_the_field_has_it_and_sends_nothing(self, _):
        device = Device([off("Check the proof"), on("Check the proof")])
        wait_for_focus(device.screen, "Check the proof")
        self.assertEqual(device.log, [off("Check the proof"), on("Check the proof")])

    def test_waiting_for_focus_alone_fails_at_the_deadline(self, _):
        device = Device(itertools.repeat(on("")))
        with patch("text_entry.time.monotonic", device.now):
            with self.assertRaisesRegex(AssertionError, "^Expected a focused text field holding 'Check', found ''$"):
                wait_for_focus(device.screen, "Check")
        self.assertEqual(device.clock, 45)

    def test_the_deadline_names_what_the_last_read_found(self, _):
        # A field that had focus with other text earlier and has none at the end is reported as it is at the end.
        device = Device(itertools.chain([on("Chec")], itertools.repeat(off("Chec"))))
        with patch("text_entry.time.monotonic", device.now):
            message = "^Expected a focused text field holding 'Check', found no focused text field$"
            with self.assertRaisesRegex(AssertionError, message):
                wait_for_focus(device.screen, "Check")

    def test_only_letters_digits_and_spaces_are_typed(self, _):
        for text in ("it's", "50%s", "a;b", "", "ab\n"):
            with self.subTest(text=text):
                device = Device([])
                with self.assertRaises(ValueError):
                    type_text(device.screen, device.adb, text)
                self.assertEqual(device.log, [])

    def test_a_field_that_never_takes_focus_fails_without_a_key(self, _):
        device = Device(itertools.repeat(off("")))
        with patch("text_entry.time.monotonic", device.now):
            with self.assertRaisesRegex(AssertionError, "^Expected a focused text field holding '', found no focused"):
                type_text(device.screen, device.adb, "Check the proof")
        self.assertEqual(device.inputs(), [])
        self.assertEqual(device.clock, 45)

    def test_a_field_that_does_not_take_focus_again_is_tapped_once_and_fails(self, _):
        replaced = "Check the proof on it"
        device = Device(itertools.chain([on("Check the proof"), on("Check the proof draft")],
                                        itertools.repeat(off(replaced))))
        output = io.StringIO()
        with patch("text_entry.time.monotonic", device.now), redirect_stdout(output):
            with self.assertRaises(AssertionError) as error:
                type_text(device.screen, device.adb, " draft", prefix="Check the proof", commit="ENTER")
        self.assertEqual(str(error.exception), "Expected the text field to take focus again. "
                         "Attempt 1 left 'Check the proof on it' after ENTER.")
        self.assertEqual(device.inputs(), [("keyevent", "KEYCODE_MOVE_END"), ("text", "%sdraft"),
                                           ("keyevent", "ENTER"), ("tap", "540", "360")])

    def test_text_that_keeps_changing_ends_each_attempt_at_its_deadline(self, _):
        device = Device(itertools.chain([on("")], itertools.cycle([on("C"), on("Ch")])))
        output = io.StringIO()
        with patch("text_entry.time.monotonic", device.now), redirect_stdout(output):
            with self.assertRaisesRegex(AssertionError, "Attempt 3 left"):
                type_text(device.screen, device.adb, "Check")
        self.assertEqual(device.inputs().count(("text", "Check")), 1)
        self.assertEqual(len(output.getvalue().splitlines()), 2)

    def test_each_attempt_has_its_own_wait(self, _):
        # The first attempt's text keeps changing until its 45 seconds are over. The second attempt's text then takes
        # four reads to arrive, past the first attempt's deadline.
        device = Device([on(""), *[on("C"), on("Ch")] * 22, on("Ch"), on("Ch"), on(""), on(""), on("Che"), on("Chec"),
                         on("Check"), on("Check")])
        with patch("text_entry.time.monotonic", device.now):
            output = enter(device, "Check")
        self.assertEqual(output, ["Attempt 1 left 'Ch' after typing 'Check'. Typing 'Check' again, attempt 2 of 3."])
        self.assertEqual(device.inputs(), [("text", "Check"), ("keyevent", "KEYCODE_MOVE_END", "DEL", "DEL"),
                                           ("text", "Check")])

    def test_keys_that_arrive_after_two_reads_of_the_old_text_are_typed_once(self, _):
        # Two reads that still show the field as it was before typing do not settle it: the keys may still arrive.
        prefix, draft = "Check the proof", "Check the proof draft"
        device = Device([on(prefix), on(prefix), on(prefix), on(prefix), on(draft), on(draft)])
        self.assertEqual(enter(device, " draft", prefix=prefix), [])
        self.assertEqual(device.inputs(), [("keyevent", "KEYCODE_MOVE_END"), ("text", "%sdraft")])

    def test_text_read_once_at_the_deadline_is_not_taken_as_typed(self, _):
        # The draft shows only in the read that reaches the deadline, so Enter is not sent and the attempt fails.
        prefix, draft = "Check the proof", "Check the proof draft"
        device = Device([on(prefix), *[on(prefix + " d"), on(prefix + " dr")] * 22, on(draft), on(draft), on(prefix),
                         on(prefix), on(draft), on(draft), on(draft)])
        with patch("text_entry.time.monotonic", device.now):
            output = enter(device, " draft", prefix=prefix, commit="ENTER")
        self.assertEqual(device.inputs(), [
            ("keyevent", "KEYCODE_MOVE_END"), ("text", "%sdraft"), ("keyevent", "KEYCODE_MOVE_END", *["DEL"] * 6),
            ("text", "%sdraft"), ("keyevent", "ENTER")])
        self.assertEqual(output, ["Attempt 1 left 'Check the proof draft' after typing ' draft'. "
                                  "Typing ' draft' again, attempt 2 of 3."])

    def test_a_slow_focus_leaves_the_first_attempt_its_own_wait(self, _):
        # Focus takes 44 seconds. The keys then take a few reads to arrive, which the first attempt still waits for.
        prefix, draft = "Check the proof", "Check the proof draft"
        device = Device([*[off(prefix)] * 44, on(prefix), on(prefix), on(prefix), on(draft), on(draft)])
        with patch("text_entry.time.monotonic", device.now):
            self.assertEqual(enter(device, " draft", prefix=prefix), [])
        self.assertEqual(device.inputs(), [("keyevent", "KEYCODE_MOVE_END"), ("text", "%sdraft")])

    def test_a_slow_refocus_leaves_the_last_attempt_its_own_wait(self, _):
        # Enter replaces the word twice. On the last attempt focus takes 43 seconds to return, and clearing then takes
        # two reads, which that attempt still waits for.
        prefix, draft, replaced = "Check the proof", "Check the proof draft", "Check the proof on it"
        rewrite = [on(draft), on(replaced), on(replaced)]
        device = Device([on(prefix), *rewrite, on(replaced), on(prefix), on(prefix), *rewrite, *[off(replaced)] * 42,
                         on(replaced), on(prefix), on(prefix), on(draft), on(draft), on(draft)])
        with patch("text_entry.time.monotonic", device.now):
            output = enter(device, " draft", prefix=prefix, commit="ENTER")
        retype = [("keyevent", "KEYCODE_MOVE_END", *["DEL"] * 6), ("text", "%sdraft"), ("keyevent", "ENTER")]
        self.assertEqual(device.inputs(), [("keyevent", "KEYCODE_MOVE_END"), ("text", "%sdraft"), ("keyevent", "ENTER"),
                                           *retype, ("tap", "540", "360"), *retype])
        self.assertEqual(len(output), 2)



@patch("text_entry.time.sleep")
class HourTests(unittest.TestCase):
    # The hour and minute fields of a time input, as the schedule check's dialog shows them while typing.
    select = ("keycombination", "KEYCODE_CTRL_LEFT", "KEYCODE_A")

    def hour(self, device):
        output = io.StringIO()
        with patch("text_entry.time.monotonic", device.now), redirect_stdout(output):
            type_over_hour(device.screen, device.adb, "11", before="09")
        return output.getvalue().splitlines()

    def test_an_hour_that_arrives_and_moves_focus_on_is_typed_once(self, _):
        device = Device([(("1", True), ("15", False)), (("11", False), ("15", True))])
        self.assertEqual(self.hour(device), [])
        self.assertEqual(device.inputs(), [self.select, ("text", "11")])

    def test_a_lost_first_key_that_leaves_the_hour_focused_is_typed_again(self, _):
        device = Device([(("1", True), ("15", False)), (("1", True), ("15", False)), (("11", False), ("15", True))])
        self.assertEqual(self.hour(device), ["Attempt 1 left the focused hour at '1' after typing '11'. "
                                             "Typing '11' again, attempt 2 of 3."])
        self.assertEqual(device.inputs(), [self.select, ("text", "11"), self.select, ("text", "11")])

    def test_one_digit_read_once_is_not_typed_again(self, _):
        # The second key can arrive a read later.
        device = Device([(("09", True), ("15", False)), (("1", True), ("15", False)), (("11", False), ("15", True))])
        self.assertEqual(self.hour(device), [])
        self.assertEqual(device.inputs(), [self.select, ("text", "11")])

    def test_an_hour_left_as_it_was_through_the_wait_is_typed_again(self, _):
        # Every key of the first attempt is lost, so the focused hour still shows 09 when its 45 seconds are over.
        device = Device([*[on("09") + off("15")] * 45, off("11") + on("15")])
        self.assertEqual(self.hour(device), ["Attempt 1 left the focused hour at '09' after typing '11'. "
                                             "Typing '11' again, attempt 2 of 3."])
        self.assertEqual(device.inputs(), [self.select, ("text", "11"), self.select, ("text", "11")])

    def test_focus_on_the_minutes_sends_nothing_more_and_fails_at_the_deadline(self, _):
        # Focus has left the hour, so the focused field holds two digits that are not the hour typed.
        device = Device(itertools.repeat(off("09") + on("15")))
        with self.assertRaises(AssertionError) as error:
            self.hour(device)
        self.assertEqual(str(error.exception), "Expected the screen to show the hour '11'. "
                         "Attempt 1 left a focused field holding '15'.")
        self.assertEqual(device.inputs(), [self.select, ("text", "11")])

    def test_an_hour_left_at_one_digit_every_time_fails_after_three_attempts(self, _):
        device = Device(itertools.repeat(on("1") + off("15")))
        with self.assertRaises(AssertionError) as error:
            self.hour(device)
        self.assertEqual(str(error.exception), "Expected the screen to show the hour '11'. " + " ".join(
            f"Attempt {n} left the focused hour at '1' after typing '11'." for n in (1, 2, 3)))
        self.assertEqual(device.inputs(), [self.select, ("text", "11")] * 3)


if __name__ == "__main__":
    unittest.main()

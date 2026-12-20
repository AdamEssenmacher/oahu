"""Type into a text field through the keyboard and check that the field holds what was typed."""

import re
import time

# `adb shell input text` goes through the soft keyboard, so the keyboard decides what reaches the field. It can drop
# the first key while its connection to a newly focused field starts, and it can replace a word when Enter commits it.
# The accessibility tree shows focus but not the keyboard. When the first key was lost on API 36, Gboard had already
# started input on the field and then timed out on its connection, so `dumpsys input_method` saying input had started
# would not have shown the problem. So the field is checked instead, and the typed part is typed again a few times,
# each time printed. Each attempt has as long as wait_for gives a label.
attempts = 3
wait = 45


def escape(text):
    # The device's shell reads the command, and `input text` reads %s as a space. Only what the checks type passes.
    if not re.fullmatch(r"[A-Za-z0-9 ]+", text):
        raise ValueError(f"Expected letters, digits and spaces to type, not {text!r}")
    return text.replace(" ", "%s")


def fields(nodes):
    return [node for node in nodes if node.get("class") == "android.widget.EditText"]


def shown(text):
    return "no text field" if text is None else repr(text)


def failure(message, history):
    # What each attempt left follows the message, so a failed check's output shows every attempt.
    return AssertionError(" ".join([message, *history]))


def focused_field(screen, holds, deadline):
    # The tapped field, once it has focus and holds what it should. Its place among the text fields finds it again
    # after a commit has moved focus away.
    while True:
        found = "no focused text field"
        for index, node in enumerate(fields(screen())):
            if node.get("focused") == "true":
                if node.get("text", "") == holds:
                    return index
                found = repr(node.get("text", ""))
        if time.monotonic() >= deadline:
            raise AssertionError(f"Expected a focused text field holding {holds!r}, found {found}")
        time.sleep(0.3)


def settle(screen, index, want, deadline, *, twice, before=None):
    # The field's text and whether it holds `want`: in two reads in a row when `twice`, else in one. Otherwise the text
    # once two reads in a row agree on other text, so the keyboard has stopped changing it. Two reads of `before`, the
    # text from before the keys were sent, do not count: the keys may not have arrived yet. At the deadline, the text of
    # the last read, unconfirmed even when it is `want`.
    previous = object()
    while True:
        found = fields(screen())
        text = found[index].get("text", "") if index < len(found) else None
        if text == want and (not twice or text == previous) and time.monotonic() < deadline:
            return text, True
        if (text == previous and text != before) or time.monotonic() >= deadline:
            return text, False
        previous = text
        time.sleep(0.3)


def wait_for_focus(screen, holds=""):
    """Wait for a focused text field holding `holds`, before keys that the caller sends once and does not check."""
    focused_field(screen, holds, time.monotonic() + wait)


def refocus(screen, adb, index, deadline, history):
    # A commit can leave the field without focus. Tap it once, as tap_node would, and wait for focus to return.
    tapped = False
    while True:
        found = fields(screen())
        node = found[index] if index < len(found) else None
        if node is not None and node.get("focused") == "true":
            return node.get("text", "")
        if node is not None and not tapped:
            left, top, right, bottom = map(int, re.findall(r"-?\d+", node.get("bounds")))
            adb("shell", "input", "tap", str((left + right) // 2), str((top + bottom) // 2))
            tapped = True
        elif time.monotonic() >= deadline:
            problem = "take focus again" if node is not None else "stay on screen"
            raise failure(f"Expected the text field to {problem}.", history)
        time.sleep(0.3)


def type_over_hour(screen, adb, hour, *, before):
    """Type a two-digit hour over a time input's focused hour, which the caller has waited for to hold `before`, and
    return once the screen shows the new hour.

    Two digits move focus from the hour to the minutes, so the field typed into is not read again, as type_text would.
    The keyboard can still drop the first key on a newly focused field, which leaves one digit in the hour and focus
    with it, or drop every key and leave the hour as it was. Only when two reads in a row show one digit in the focused
    field, or the focused field still holds `before` when the attempt's time is up, is the hour selected and typed
    again. Once focus has left the hour, nothing more is sent.
    """
    keys = escape(hour)
    history = []
    for attempt in range(1, attempts + 1):
        adb("shell", "input", "keycombination", "KEYCODE_CTRL_LEFT", "KEYCODE_A")
        adb("shell", "input", "text", keys)
        deadline = time.monotonic() + wait
        previous = object()
        while True:
            nodes = screen()
            # As wait_for reads it: once focus moves on, the hour need not be the text field it was.
            if any(node.get("text") == hour for node in nodes):
                return
            held = next((node.get("text", "") for node in fields(nodes) if node.get("focused") == "true"), None)
            if held is not None and len(held) == 1 and held == previous:
                break
            if time.monotonic() >= deadline:
                if held == before:
                    break
                found = "no focused text field" if held is None else f"a focused field holding {held!r}"
                history.append(f"Attempt {attempt} left {found}.")
                raise failure(f"Expected the screen to show the hour {hour!r}.", history)
            previous = held
            time.sleep(0.3)
        history.append(f"Attempt {attempt} left the focused hour at {held!r} after typing {hour!r}.")
        if attempt < attempts:
            print(f"{history[-1]} Typing {hour!r} again, attempt {attempt + 1} of {attempts}.")
    raise failure(f"Expected the screen to show the hour {hour!r}.", history)


def type_text(screen, adb, text, *, prefix="", commit=None):
    """Type text into the focused text field, which the caller has tapped, and return once the field holds it.

    Not for text that the app changes or refuses, such as to uppercase: what the field holds is then what a check
    tests, and typing again would hide a wrong result. Nor for a field that moves focus on by itself, such as a time
    input's hour once it holds two digits: on API 36 the field read after typing "11" over the hour then held the
    minutes, and each retry deleted from the wrong field. type_over_hour is for that field.

    prefix     what the field holds before typing and keeps. The text goes at its end, and only what follows it is
               ever deleted.
    commit     a key that commits the text, such as ENTER. It is sent once the field holds the text, and the field is
               checked again after it.
    """
    keys = escape(text)
    expected = prefix + text
    history = []

    def record(attempt, held, stage):
        # Keep what the attempt left, and print it when another attempt follows. A field that lost the prefix, or that
        # went away, fails here: what to delete would be a guess.
        history.append(f"Attempt {attempt} left {shown(held)} {stage}.")
        if held is None:
            raise failure("Expected the text field to stay on screen.", history)
        if not held.startswith(prefix):
            raise failure(f"Expected the field to keep {prefix!r} ahead of the typed text, so nothing more was typed.",
                          history)
        if attempt < attempts:
            print(f"{history[-1]} Typing {text!r} again, attempt {attempt + 1} of {attempts}.")

    before = prefix
    index = focused_field(screen, before, time.monotonic() + wait)
    if prefix:
        adb("shell", "input", "keyevent", "KEYCODE_MOVE_END")
    # Each attempt's time starts once the field has focus, so a slow focus leaves the attempt its own.
    deadline = time.monotonic() + wait
    for attempt in range(1, attempts + 1):
        if attempt > 1:
            held = refocus(screen, adb, index, time.monotonic() + wait, history)
            deadline = time.monotonic() + wait
            if not held.startswith(prefix):
                # Still what the last attempt left, read later.
                record(attempt - 1, held, f"when read again before attempt {attempt}")  # Fails.
            extra = len(held) - len(prefix)
            if prefix or extra:
                # The text goes at the end, and a tap to take focus again leaves the caret where it tapped. Clear only
                # what follows the prefix. API 28 has no select-all key.
                adb("shell", "input", "keyevent", "KEYCODE_MOVE_END", *["DEL"] * extra)
            if extra:
                # Two reads, as a late key from the last attempt could still arrive after the first.
                held, cleared = settle(screen, index, prefix, deadline, twice=True, before=held)
                if not cleared:
                    record(attempt, held, f"after clearing back to {prefix!r}")
                    continue
            before = prefix
        adb("shell", "input", "text", keys)
        held, typed = settle(screen, index, expected, deadline, twice=commit is None, before=before)
        stage = f"after typing {text!r}"
        if typed and commit is not None:
            adb("shell", "input", "keyevent", commit)
            held, typed = settle(screen, index, expected, deadline, twice=True)
            stage = f"after {commit}"
        if typed:
            return
        record(attempt, held, stage)
    raise failure(f"Expected the field to hold {expected!r}.", history)

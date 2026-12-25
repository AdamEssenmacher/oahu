"""Correlate synthetic editing bursts with edits in this app process only."""

import re
import time
import uuid

from text_entry import wait_for_focus


def wait_for_title_focus(screen):
    # The first key after opening the editor can arrive before the tap takes effect.
    deadline = time.monotonic() + 45
    while time.monotonic() < deadline:
        for node in screen():
            if (node.get("class") == "android.widget.EditText" and node.get("focused") == "true"
                    and any(child.get("text") == "Title" for child in node.iter())):
                return
        time.sleep(0.3)
    raise AssertionError("Title did not receive focus before typing")


def trace(lines, marker, pid, tag_name, alphabet):
    # Logcat threadtime columns are date, time, PID, TID, priority, tag and message.
    edits = []
    timeout = False
    active = False
    for line in lines:
        parts = line.split(maxsplit=6)
        if len(parts) != 7:
            continue
        _, _, process, _, _, tag, message = parts
        if tag == tag_name + ":" and message == marker:
            active = True
        elif active and tag == tag_name + ":" and message == marker + "-end":
            break
        elif active and process == pid:
            if tag == "InputMethodManager:" and "Timeout waiting for IME to handle input event" in message:
                timeout = True
            if tag == tag_name + ":" and message.startswith("edit "):
                edits.append(message[5:])
    else:
        raise AssertionError("Inconclusive delivery: missing log markers")
    if not edits:
        raise AssertionError("Inconclusive delivery: no transformation events")
    if any(edit.endswith(" wrong") for edit in edits):
        raise AssertionError("Settlement mismatch in the uppercase input transformation")
    if not all(re.fullmatch(rf"[{alphabet}]{{1,3}} ok", edit) for edit in edits):
        raise AssertionError("Inconclusive delivery: unexpected edit")
    return "".join(edit.split()[0] for edit in edits), timeout


def classify(lines, marker, pid, field, query):
    delivered, timeout = trace(lines, marker, pid, "OahuSearch", "map")
    evidence = f"delivered={delivered!r}, field={field!r}, query={query!r}, IME timeout={timeout}"
    if field != delivered.upper() or query != field:
        raise AssertionError("Settlement mismatch: " + evidence)
    if delivered != "map":
        if timeout and delivered in ("mmap", "mamp", "mapm"):
            raise InputDeliveryError("Input delivery failure: " + evidence)
        raise AssertionError("Inconclusive delivery: " + evidence)


class InputDeliveryError(AssertionError):
    """The expected synthetic input did not reach the transformation intact."""


def classify_notes(lines, marker, pid, field):
    keys, timeout = trace(lines, marker, pid, "OahuNotes", "onetw|")
    delivered = keys.replace("|", "\n")
    evidence = f"delivered={delivered!r}, field={field!r}, IME timeout={timeout}"
    if field != delivered.upper():
        raise AssertionError("Settlement mismatch: " + evidence)
    if delivered != "one\ntwo":
        raise InputDeliveryError("Notes input delivery failure: " + evidence)


def capture(adb, package, screen, tag, send):
    marker = uuid.uuid4().hex
    pid = adb("shell", "pidof", package).strip()
    if not pid.isdecimal():
        raise AssertionError("Expected one running sample process")
    adb("shell", "log", "-t", tag, marker)
    send()
    nodes = screen()
    adb("shell", "log", "-t", tag, marker + "-end")
    lines = adb("logcat", "-d", "-v", "threadtime", "-s", tag + ":I", "InputMethodManager:W")
    return lines.splitlines(), marker, pid, nodes


def check_notes(adb, package, screen, tap):
    def send():
        tap("Notes")
        # A key sent before the keyboard has moved from Title to Notes goes to Title's closed connection and is lost.
        wait_for_focus(screen)
        adb("shell", "input", "text", "one")
        adb("shell", "input", "keyevent", "ENTER")
        adb("shell", "input", "text", "two")

    lines, marker, pid, nodes = capture(adb, package, screen, "OahuNotes", send)
    fields = [n for n in nodes if n.get("class") == "android.widget.EditText" and n.get("focused") == "true"]
    if len(fields) != 1:
        raise AssertionError("Inconclusive delivery: expected one focused Notes field")
    classify_notes(lines, marker, pid, fields[0].get("text"))
    print("PASS Notes received both lines and settled uppercase")


def check_burst(adb, package, screen):
    lines, marker, pid, nodes = capture(adb, package, screen, "OahuSearch",
                                       lambda: adb("shell", "input", "text", "map"))
    fields = [n.get("text") for n in nodes if n.get("class") == "android.widget.EditText"]
    queries = [n.get("text")[7:] for n in nodes if n.get("text", "").startswith("Query: ")]
    if len(fields) != 1 or len(queries) != 1:
        raise AssertionError("Expected one Search field and one managed query")
    classify(lines, marker, pid, fields[0], queries[0])
    print("PASS search received map and settled MAP")

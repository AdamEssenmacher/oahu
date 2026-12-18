"""Correlate the synthetic search burst with edits in this app process only."""

import re
import uuid


def classify(lines, marker, pid, field, query):
    # Logcat threadtime columns are date, time, PID, TID, priority, tag and message.
    edits = []
    timeout = False
    active = False
    for line in lines:
        parts = line.split(maxsplit=6)
        if len(parts) != 7:
            continue
        _, _, process, _, _, tag, message = parts
        if tag == "OahuSearch:" and message == marker:
            active = True
        elif active and tag == "OahuSearch:" and message == marker + "-end":
            break
        elif active and process == pid:
            if tag == "InputMethodManager:" and "Timeout waiting for IME to handle input event" in message:
                timeout = True
            if tag == "OahuSearch:" and message.startswith("edit "):
                edits.append(message[5:])
    else:
        raise AssertionError("Inconclusive delivery: missing log markers")
    if not edits:
        raise AssertionError("Inconclusive delivery: no search transformation events")
    if any(edit.endswith(" wrong") for edit in edits):
        raise AssertionError("Settlement mismatch in the uppercase input transformation")
    if not all(re.fullmatch(r"[map]{1,3} ok", edit) for edit in edits):
        raise AssertionError("Inconclusive delivery: unexpected search edit")
    delivered = "".join(edit.split()[0] for edit in edits)
    evidence = f"delivered={delivered!r}, field={field!r}, query={query!r}, IME timeout={timeout}"
    if field != delivered.upper() or query != field:
        raise AssertionError("Settlement mismatch: " + evidence)
    if delivered != "map":
        if timeout and delivered in ("mmap", "mamp", "mapm"):
            raise InputDeliveryError("Input delivery failure: " + evidence)
        raise AssertionError("Inconclusive delivery: " + evidence)


class InputDeliveryError(AssertionError):
    """A duplicated M reached the transformation during a keyboard timeout."""


def check_burst(adb, package, screen):
    marker = uuid.uuid4().hex
    pid = adb("shell", "pidof", package).strip()
    if not pid.isdecimal():
        raise AssertionError("Expected one running sample process")
    adb("shell", "log", "-t", "OahuSearch", marker)
    adb("shell", "input", "text", "map")
    nodes = screen()
    adb("shell", "log", "-t", "OahuSearch", marker + "-end")
    lines = adb("logcat", "-d", "-v", "threadtime", "-s", "OahuSearch:I", "InputMethodManager:W")
    fields = [n.get("text") for n in nodes if n.get("class") == "android.widget.EditText"]
    queries = [n.get("text")[7:] for n in nodes if n.get("text", "").startswith("Query: ")]
    if len(fields) != 1 or len(queries) != 1:
        raise AssertionError("Expected one Search field and one managed query")
    classify(lines.splitlines(), marker, pid, fields[0], queries[0])
    print("PASS search received map and settled MAP")

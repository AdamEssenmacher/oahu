"""Observe the synthetic form without logging field contents or replaying input."""

import time


def button(nodes, label):
    # Material exposes enabled on the clickable parent, even for a disabled button.
    for node in nodes:
        if node.get("clickable") == "true" and any(child.get("text") == label for child in node.iter()):
            return node
    raise AssertionError(f"Missing {label}")


def wait_for_form(screen, lengths, *, submit=False, revealed=False, focus=None, submitted_lengths=None):
    # Equal lengths alone do not imply a match. Only the known match we just
    # submitted can remain enabled while we wait for the fields to clear.
    allowed_match = lengths if submit else submitted_lengths
    deadline = time.monotonic() + 15
    while True:
        nodes = screen()
        fields = [n for n in nodes if n.get("class") == "android.widget.EditText"]
        if len(fields) != 2 or any(n.get("password") != "true" for n in fields):
            raise AssertionError("Expected two secure input controls")

        # Check only the number of characters for these ASCII test edits. A lost
        # key must fail here rather than look like a broken Submit button later.
        observed = tuple(len(f.get("text", "")) for f in fields)
        enabled = button(nodes, "Submit").get("enabled") == "true"
        if enabled and (observed != allowed_match or 0 in observed or observed[0] != observed[1]):
            raise AssertionError("Submit enabled for empty or mismatched entries")
        if observed != lengths:
            problem = "Secure fields did not reflect the requested edit"
        elif submit and not enabled:
            problem = "Both edits arrived but Submit stayed disabled"
        elif focus is not None and [i for i, f in enumerate(fields) if f.get("focused") == "true"] != focus:
            problem = "Secure field focus did not settle"
        elif (button(nodes, "Reset").get("enabled") == "true") != any(lengths):
            problem = "Reset did not reflect the current entries"
        else:
            toggle = button(nodes, "Hide password" if revealed else "Show password")
            if toggle.get("enabled") != "true":
                raise AssertionError("Password visibility control is disabled")
            return toggle

        if time.monotonic() >= deadline:
            raise AssertionError(problem)
        time.sleep(0.3)

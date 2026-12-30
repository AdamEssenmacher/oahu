"""Read simulator 'log show --style compact --timezone UTC --info' on stdin.

Emit only recognized stages and numeric process/session fields. Never copy a
message or infer session ownership from proximity to another log entry.
"""

import re
import sys


HEADER = re.compile(
    r"^(\d{4}-\d\d-\d\d) (\d\d:\d\d:\d\d\.\d+)(?:Z|\+0000)?\s+\w+\s+"
    r"(launchd_sim|druid|ReferenceApp|backboardd)\[(\d+):[0-9a-fA-F]+\] (.*)", re.ASCII
)
DRAG = "[com.apple.DragUI:Dragging] "
TOUCH = "[com.apple.BackBoard:TouchEvents] "
STAGES = [
    (r"druid launched$", "service-launched"),
    (r"Listening for source and destination connections", "service-listening"),
    (r"Warmed up by PID (?P<pid>\d+)\b", "warmup"),
    (r"Received request to begin drag for PID (?P<pid>\d+)\b", "begin-request"),
    (r"Created session with ID (?P<session>\d+)\b", "session-created"),
    (r"Added drag session (?P<session>\d+)\b", "session-added"),
    (r"Cannot begin drag: could not detach touches", "detach-failed"),
    (r"Received sawFirstDragEvent for PID (?P<pid>\d+) session (?P<session>\d+) isSystemPolicy: 0\b", "first-drag-event"),
    (r"Observed touch up for touch \d+ detached 1 context \d+ pid (?P<pid>\d+)\b", "detached-touch-up"),
]
SESSION = r"Session <DRDragSession [^>]* identifier=(?P<session>\d+) state=\w+>: "
STAGES += [
    (SESSION + r"request drop with operation", "drop-request"),
    (SESSION + r"destination performed drop and replied", "drop-replied"),
    (SESSION + r"sendDragEndedWithOperation: Move\b", "move-ended"),
]
for state in ("Dragging", "Dropping", "Ending", "Done", "Failed", "Cancelled"):
    STAGES.append((SESSION + rf"setState: from \w+ to {state}\b", state.lower()))


def events(lines):
    first_app_log = set()
    contacts = {}
    summary = None
    for line in lines:
        if summary and line.startswith(" "):
            if line.strip() == "detached: 1,":
                detached = True
            owner = re.match(r"\s+ReferenceApp\.(\d+) targetID ", line, re.ASCII)
            if owner:
                pid = owner[1]
                for timestamp, stage in summary:
                    yield f"{timestamp} {stage} pid={pid}"
                if detached:
                    yield f"{stamp} touch-summary-detached pid={pid}"
                summary = None
            continue
        summary = None
        row = HEADER.match(line)
        if not row:
            continue
        date, time, process, pid, message = row.groups()
        stamp = f"{date}T{time}Z"
        if process == "launchd_sim" and "com.apple.DragUI.druid" in message:
            if "] internal event: WILL_SPAWN," in message:
                yield f"{stamp} launch-request"
            elif "] service state: running" in message:
                yield f"{stamp} service-running"
        elif process == "ReferenceApp" and message.startswith("[com.apple.UIKit:Dragging] "):
            # Even when the system cannot render the message, the category is available.
            if pid not in first_app_log:
                first_app_log.add(pid)
                yield f"{stamp} first-app-drag-log pid={pid}"
        elif process == "druid" and message.startswith(DRAG):
            for pattern, stage in STAGES:
                match = re.match(pattern, message[len(DRAG):], re.ASCII)
                if match:
                    fields = "".join(f" {key}={value}" for key, value in match.groupdict().items())
                    yield f"{stamp} {stage}{fields}"
                    break
        elif process == "backboardd" and message.startswith(TOUCH):
            # The press and travel last about a second before the hold. Discard short taps
            # and require the touch summary to name the app as a destination.
            body = message[len(TOUCH):]
            contact = re.match(r"\[([0-9A-F]+)\] contact \d+ presence: (touching|none)\b", body)
            stats = re.match(r"touchstats ([0-9A-F]+)-\S+ events starting ([0-9]+(?:\.[0-9]+)?)s ago:", body)
            if contact:
                stage = "contact-down" if contact[2] == "touching" else "contact-up"
                contacts.setdefault(contact[1], []).append((stamp, stage))
            elif stats:
                samples = contacts.pop(stats[1], [])
                if float(stats[2]) >= 0.9:
                    summary, detached = samples, False


if __name__ == "__main__":
    for event in sorted(events(sys.stdin), key=lambda row: row.split()[0]):
        print(event)

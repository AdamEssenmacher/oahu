import unittest

from drag_service import events


DRUID = "druid[20:a] [com.apple.DragUI:Dragging] "
BOARD = "backboardd[50:dd] [com.apple.BackBoard:TouchEvents] "
APP = "ReferenceApp[35:ff] [com.apple.UIKit:Dragging] "


def log(index, text):
    return f"2026-12-29 01:02:03.{index:03} Df {text}\n"


class DragServiceTests(unittest.TestCase):
    def test_start_and_rejection_omit_raw_fields_and_unrelated_events(self):
        rows = [
            log(1, "launchd_sim[10:b] [user/501/com.apple.DragUI.druid:] internal event: WILL_SPAWN, code = 0"),
            log(2, APP + "<compose failure [shared UUID]>"),
            log(3, APP + "User text and coordinates"),
            log(4, DRUID + "druid launched"),
            log(5, DRUID + "Listening for source and destination connections."),
            log(6, DRUID + "Warmed up by PID 35"),
            log(7, DRUID + "Received request to begin drag for PID 35 with 1 touches, 1 items"),
            log(8, DRUID + "Created session with ID 314"),
            log(9, DRUID + "Cannot begin drag: could not detach touches with IDs ("),
            "    9999\n", ")\n",
            log(10, DRUID + "Session <DRDragSession 0xAB identifier=314 state=Failed>: setState: from NewDrag to Failed"),
            log(11, DRUID + "Unknown event containing pasted contents"),
            log(12, "OtherApp[35:ab] [com.apple.DragUI:Dragging] Added drag session 314"),
        ]
        expected = [
            "launch-request", "first-app-drag-log pid=35", "service-launched", "service-listening",
            "warmup pid=35", "begin-request pid=35", "session-created session=314", "detach-failed",
            "failed session=314",
        ]
        self.assertEqual(list(events(rows)), [
            f"2026-12-29T01:02:03.{i:03}Z {stage}"
            for i, stage in zip([1, 2, 4, 5, 6, 7, 8, 9, 10], expected)
        ])

    def test_drop_and_ending_are_distinct(self):
        session = DRUID + "Session <DRDragSession 0xAB identifier=42 state=Dragging>: "
        rows = [
            log(1, DRUID + "Added drag session 42 (session count now: 1)"),
            log(2, DRUID + "Received sawFirstDragEvent for PID 35 session 42 isSystemPolicy: 0"),
            log(3, DRUID + "Received sawFirstDragEvent for PID 12 session 42 isSystemPolicy: 1"),
            log(4, session + "request drop with operation 16 on destination <hidden>"),
            log(5, session + "setState: from Dragging to Dropping"),
            log(6, session + "destination performed drop and replied"),
            log(7, session + "setState: from Dropping to Ending"),
            log(8, session + "sendDragEndedWithOperation: Move"),
            log(9, session + "setState: from DonePendingAnimations to Done"),
        ]
        self.assertEqual([row.split(" ", 1)[1] for row in events(rows)], [
            "session-added session=42", "first-drag-event pid=35 session=42", "drop-request session=42",
            "dropping session=42", "drop-replied session=42", "ending session=42",
            "move-ended session=42", "done session=42",
        ])

    def test_only_long_reference_app_contacts_are_reported(self):
        def contact(seconds, app):
            return [
                log(1, BOARD + "[ABC] contact 2 presence: touching"),
                log(2, BOARD + "[ABC] contact 2 presence: none"),
                log(3, BOARD + f"touchstats ABC-device events starting {seconds}s ago: ["),
                "    up: 1,\n", "    detached: 1,\n",
                f"        {app}.35 targetID ABC: {{\n", "            touchIDs: F;\n", "]\n",
            ]
        rows = contact(0.3, "ReferenceApp") + contact(3, "OtherApp") + contact(1.2, "ReferenceApp")
        self.assertEqual(list(events(rows)), [
            "2026-12-29T01:02:03.001Z contact-down pid=35",
            "2026-12-29T01:02:03.002Z contact-up pid=35",
            "2026-12-29T01:02:03.003Z touch-summary-detached pid=35",
        ])


if __name__ == "__main__":
    unittest.main()

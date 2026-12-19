"""Only a stable, actionable row or inbox may receive the swipe."""

import unittest
from unittest.mock import Mock, patch
from xml.etree.ElementTree import fromstring

from swipes import dismiss_task, inbox_pull, swipe_when_ready


def inbox(bottom):
    return fromstring(f"""
        <node class="android.widget.ScrollView" bounds="[100,200][900,{bottom}]">
          <node text="Pull down to fetch a task." bounds="[120,330][600,390]"/>
        </node>""")


def card(long_click, title="Print copies"):
    return fromstring(f"""
        <node long-clickable="{long_click}" bounds="[200,640][1000,800]">
          <node text="{title}" bounds="[240,680][880,750]"/>
        </node>""")


class SwipeTests(unittest.TestCase):
    def test_a_clipped_title_does_not_start_a_short_or_reversed_swipe(self):
        row = card("true")
        row[0].set("bounds", "[240,680][300,750]")
        self.assertIsNone(dismiss_task([row], "Print copies"))

    @patch("swipes.time.sleep")
    def test_pull_uses_the_inbox_panel_after_it_stops_moving(self, _):
        screen = Mock(side_effect=[[inbox(1600)], [inbox(1800)], [inbox(1800)]])
        adb = Mock()
        swipe_when_ready(screen, adb, inbox_pull)
        self.assertEqual(3, screen.call_count)
        adb.assert_called_once_with("shell", "input", "swipe", "500", "360", "500", "1640", "700")

    @patch("swipes.time.sleep")
    def test_dismiss_ignores_edit_row_and_requires_consecutive_reads(self, _):
        row = card("true")
        screen = Mock(side_effect=[[card("false")], [row], [], [row], [row]])
        adb = Mock()
        swipe_when_ready(screen, adb, lambda nodes: dismiss_task(nodes, "Print copies"))
        self.assertEqual(5, screen.call_count)
        adb.assert_called_once_with("shell", "input", "swipe", "816", "720", "240", "720", "700")

    @patch("swipes.time.sleep")
    @patch("swipes.time.monotonic", side_effect=[0, 1, 2, 46])
    def test_a_different_card_never_receives_input(self, _, __):
        adb = Mock()
        with self.assertRaisesRegex(AssertionError, "stable swipe"):
            swipe_when_ready(lambda: [card("true", "Another")], adb,
                             lambda nodes: dismiss_task(nodes, "Print copies"))
        adb.assert_not_called()

"""Check the gallery's text fields and the values settled by the shared C# model."""

from emulator import adb, launch, package, screen, tap, tap_node, wait_for
from search_delivery import check_burst


def input_event(*args):
    adb("shell", "input", *args)


def verify(*expected, absent=()):
    nodes = screen()
    labels = [node.get("text") for node in nodes]
    for text in expected:
        if text not in labels:
            raise AssertionError(f"Missing {text!r} in {labels!r}")
    for text in absent:
        if text in labels:
            raise AssertionError(f"Unexpected {text!r} in {labels!r}")


launch("--ez", "oahu.checkSearch", "true")
tap("Text editing")
tap("Uppercase")
tap("Title")
# Locate Save before typing so no accessibility polling separates typing and saving.
save = wait_for("Save")
input_event("text", "abc")
tap_node(save)
verify("ABC", "Managed: ABC", "Saved: ABC")
tap("Refuse")
for _ in range(2):
    input_event("text", "d")
    verify("ABC", "Managed: ABC", "Saved: ABC")
tap("Replace from C#")
verify("From C#", "Managed: From C#", "Saved: ABC")
print("PASS rapid uppercase, immediate Save, repeated refusal and managed replacement")

tap("Accept")
tap("From C#")
input_event("keyevent", "KEYCODE_MOVE_END")
input_event("text", "ac")
input_event("keyevent", "DPAD_LEFT")
input_event("text", "b")
input_event("text", "z")
input_event("keyevent", "ENTER")
verify("From C#abzc", "Managed: From C#abzc", "Saved: From C#abzc")
print("PASS accepted mid-string insertion, caret and keyboard submission")

tap("Uppercase")
tap("Notes")
input_event("text", "one")
input_event("keyevent", "ENTER")
input_event("text", "two")
verify("ONE\nTWO")
tap("Refuse")
input_event("keyevent", "DEL")
verify("ONE\nTWO")
print("PASS multiline uppercase and refused deletion")

tap("Uppercase")
tap("Search")
verify("Atlas", "Field guide", "Pocket map")
tap("Search")
check_burst(adb, package, screen)
verify("MAP", "Query: MAP", "Pocket map", absent=("Atlas", "Field guide"))
tap("Close search")
verify("From C#abzc", "ONE\nTWO")
tap("Search")
verify("MAP", "Query: MAP", "Pocket map", absent=("Atlas", "Field guide"))
input_event("keyevent", "BACK")
wait_for("Edit policy")
print("PASS search settlement, filtering, field retention and Back")

launch()
tap("Text editing")
tap("Letters")
tap("Title")
input_event("text", "ab1c")
verify("abc", "Managed: abc")
input_event("keyevent", "DPAD_LEFT")
input_event("text", "2z")
verify("abzc", "Managed: abzc")
tap("Refuse")
input_event("keyevent", "DEL", "DEL")
tap("Accept")
input_event("text", "x")
input_event("keyevent", "ENTER")
verify("abzxc", "Managed: abzxc", "Saved: abzxc")
print("PASS selective refusal, next key and caret after two refused backspaces")

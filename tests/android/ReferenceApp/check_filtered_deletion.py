"""Selection restored after a tab switch must still match the current filter."""

from emulator import adb, button, launch, screen, tap, wait_for

proof, review = "Check the proof", "Review illustrations"
starred, other = "★  " + proof, "★  " + review
launch()
tap("Projects")
tap("Field guide")
for title in [proof, review]:
    tap(title)
    tap("Add to Favorites")
    adb("shell", "input", "keyevent", "BACK")
tap("Filters")
tap("Favorites only")
tap("Done")
tap("Edit")
tap(other)
tap(starred)
tap("Favorites")
tap(starred)
tap("Remove from Favorites")
tap("Projects")
wait_for(other)
if any(n.get("text") in [proof, starred] for n in screen()):
    raise AssertionError("Unstarred task still visible in Favorites only")
tap(other)
button(screen(), "Delete selected", enabled=False)
tap(other)
tap("Delete selected")
wait_for("No matching tasks")
tap("Filters (1)")
tap("Favorites only")
tap("Done")
wait_for(proof)
wait_for("Update references")
if any(n.get("text") in [review, other] for n in screen()):
    raise AssertionError("Visible selection was not deleted")
print("PASS deletion ignores the task that left Favorites during the other visit")

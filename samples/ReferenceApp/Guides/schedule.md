# How do I schedule a task?

[Run on Android](../README.md#run-on-android) or [run on iOS](../README.md#run-the-example). Open **Projects → Field guide → Check the proof → Schedule**. There are three different kinds of time on this screen.

| Meaning | C# value | SwiftUI control | Compose control |
| --- | --- | --- | --- |
| An appointment that begins at one instant | `DateTimeOffset` and an elapsed `TimeSpan` | Start and End date pickers, plus a stepper | Separate date and time buttons for each endpoint, plus a stepper |
| An optional due day, wherever you are | Nullable `CalendarDay` record | Toggle and date-only picker | Switch and date picker |
| A reminder at the same local time each day | `ClockTime` record | Time-only picker | Time picker |

## Keep an appointment fixed when the display changes

[The contract](../Contracts/Gallery.cs) exposes the start and duration as editables. [The task](../Contracts/Schedule.cs) derives the end. Picking an end proposes a duration measured from the start. The same C# rule bounds both ways of editing duration to 15 minutes through eight hours. Tap **Set end to start** to see a zero-length proposal settle at 15 minutes.

The example begins at 06:30 UTC on March 8, 2026. With New York selected, the initial hour runs from 01:30 to 03:30 across the spring clock change. Choose London and the same interval reads 06:30 to 07:30. The wire carries UTC milliseconds. Each native visit owns its display zone. Reopening this screen starts with New York again.

## Keep a calendar day and a clock reading independent

Turn on Due date. It starts on the appointment's day in the current display zone. Pick March 9, 2026 and change the reminder to 09:15. Switch zones and verify that March 9 and 09:15 stay put. Go back to the task, reopen Schedule and verify both values. Turn off Due date to send a null value.

In [TaskSchedule.swift](../iOS/Screens/Sources/Screens/TaskSchedule.swift), SwiftUI date pickers take a Date even for a single component. The two local pickers use a Gregorian calendar in GMT as a stable conversion aid. Only year, month and day or hour and minute cross the seam. The reminder captures a clock reading. Scheduling an actual notification would also require a policy for a skipped or repeated local hour.

Try editing Start across midnight. The end follows the elapsed duration, while an existing due day stays fixed. Each task owns its values for the current scene. Relaunching the example restores the seed data.

## Connect Material pickers to the task

[TaskSchedule.kt](../Android/Screens/src/main/kotlin/TaskSchedule.kt) reads the generated `Instant` values in the selected `ZoneId`. A date edit preserves the displayed clock reading and a time edit preserves the displayed date. The picker holds the proposed value until OK. Cancel leaves the task unchanged.

```kotlin
val start = model.start.atZone(display.zone)
val end = model.end.atZone(display.zone)
AppointmentRow("Start", start) { model.start = it }
AppointmentRow("End", end, model::setEnd)
```

Each row applies the selected `LocalDate` or `LocalTime` to its `ZonedDateTime`, then proposes the resulting instant. If the selected time falls in a spring gap, Java moves it forward by the gap. During a repeated hour it keeps the previous offset when possible. The summary reads the accepted end and elapsed duration from C#. For example, set End to 03:45 in the initial New York appointment. The result is 75 minutes.

For Due, pass a `LocalDate` directly to the Material date picker. For Daily reminder, pass the hour and minute to the time picker. The sample converts these values to the shared `CalendarDay` and `ClockTime` records without consulting the device time zone. Tap **Keyboard** to enter a time numerically or **Clock** to return to the dial.

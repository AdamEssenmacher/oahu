# How do I schedule a task?

[Run on Android](../README.md#run-on-android) or [run on iOS](../README.md#run-the-example). Open **Projects → Field guide → Check the proof → Schedule**. There are three different kinds of time on this screen.

| Meaning | C# value | SwiftUI control | Compose control |
| --- | --- | --- | --- |
| An appointment that begins at one instant | `DateTimeOffset` and an elapsed `TimeSpan` | Start and End date pickers, plus a stepper | Separate date and time buttons for each endpoint, plus a stepper |
| An optional due day, wherever you are | `DateOnly?` | Toggle and date-only picker | Switch and date picker |
| A reminder at the same local time each day | `TimeOnly` | Time-only picker | Time picker |

## Keep an appointment fixed when the display changes

[The contract](../Contracts/Gallery.cs) exposes the start and duration as editables. [The task](../Shared/Planner/ProjectTask.cs) derives the end. Picking an end proposes a duration measured from the start. The [same C# rule](../Shared/Planner/Planner.cs) bounds both ways of editing duration to 15 minutes through eight hours. Tap **Set end to start** to see a zero-length proposal settle at 15 minutes.

The example begins at 06:30 UTC on March 8, 2026. With New York selected, the initial hour runs from 01:30 to 03:30 across the spring clock change. Choose London and the same interval reads 06:30 to 07:30. The wire carries UTC milliseconds. Each native visit owns its display zone. Reopening this screen starts with New York again.

## Keep a calendar day and a clock reading independent

Turn on Due date. It starts on the appointment's day in the current display zone. Pick March 9, 2026 and change the reminder to 09:15. Switch zones and verify that March 9 and 09:15 stay put. Go back to the task, reopen Schedule and verify both values. Turn off Due date to send a null value.

The [shared model](../Shared/Planner/Schedule.cs) holds a nullable `DateOnly` and a `TimeOnly`. Both types guarantee valid values. This task keeps reminders to whole minutes. The date and time have no zone. Scheduling a notification would also require a policy for skipped and repeated hours.

## Connect SwiftUI pickers to the task

[TaskSchedule.swift](../iOS/Screens/Sources/Screens/TaskSchedule.swift) uses `OahuDay(model.start, in: timeZone)` once to seed the due day. The generated model then holds an `OahuDay?` and an `OahuTime`. SwiftUI needs a `Date` even for a time-only picker. Use `gmtDate` and pin the picker to GMT for both directions of the conversion.

```swift
DatePicker("Daily reminder", selection: Binding(
    get: { model.reminder.gmtDate },
    set: { if let time = OahuTime($0, in: .gmt) { model.reminder = time } }
), displayedComponents: .hourAndMinute)
.environment(\.calendar, Calendar(identifier: .gregorian))
.environment(\.timeZone, .gmt)
```

Try editing Start across midnight. The end follows the elapsed duration, while an existing due day stays fixed. A fresh installation starts with seed data. Once Agenda shows **Changes saved**, the task’s schedule survives a relaunch.

## Connect Material pickers to the task

[TaskSchedule.kt](../Android/Screens/src/main/kotlin/TaskSchedule.kt) reads the generated `Instant` values in the selected `ZoneId`. A date edit preserves the displayed clock reading and a time edit preserves the displayed date. The picker holds the proposed value until OK. Cancel leaves the task unchanged.

```kotlin
val start = model.start.atZone(display.zone)
val end = model.end.atZone(display.zone)
AppointmentRow("Start", start) { model.start = it }
AppointmentRow("End", end, model::setEnd)
```

Each row applies the selected `LocalDate` or `LocalTime` to its `ZonedDateTime`, then proposes the resulting instant. If the selected time falls in a spring gap, Java moves it forward by the gap. During a repeated hour it keeps the previous offset when possible. The summary reads the accepted end and elapsed duration from C#. For example, set End to 03:45 in the initial New York appointment. The result is 75 minutes.

The generated Kotlin properties already use `LocalDate?` and `LocalTime`. Bind them directly to the picker controls. Use the display zone only when deriving an initial due day from the appointment.

```kotlin
model.dueDay?.let { due ->
    DayButton("Due date", due) { model.dueDay = it }
}
TimeButton("Daily reminder", model.reminder) { model.reminder = it }
```

Tap **Keyboard** to enter a time numerically or **Clock** to return to the dial.

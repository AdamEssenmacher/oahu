import SwiftUI

struct TaskSchedule: View {
    @Bindable var model: TaskDetailViewModel
    @State private var zone = "America/New_York"

    private var timeZone: TimeZone { TimeZone(identifier: zone)! }

    var body: some View {
        Form {
            Section("Display time zone") {
                Picker("Time zone", selection: $zone) {
                    Text("New York").tag("America/New_York")
                    Text("London").tag("Europe/London")
                }
                .pickerStyle(.segmented)
            }

            Section {
                DatePicker("Start", selection: $model.start)
                DatePicker("End", selection: Binding(get: { model.end }, set: { model.setEnd($0) }))
                Stepper("Minutes: \(minutes)", value: minutesBinding, in: 15...480, step: 15)
                Text("\(clock(model.start)) → \(clock(model.end)) · \(minutes) min")
                    .accessibilityIdentifier("schedule.interval")
            } header: {
                Text("Appointment")
            } footer: {
                Text("The task lasts at least 15 minutes and at most eight hours.")
            }
            .environment(\.timeZone, timeZone)

            Section("Local calendar") {
                Toggle("Due date", isOn: Binding(
                    get: { model.dueDay != nil },
                    set: { model.dueDay = $0 ? day(model.start, in: timeZone) : nil }
                ))
                if let due = model.dueDay {
                    DatePicker("Due", selection: Binding(
                        get: { componentDate(due) },
                        set: { model.dueDay = day($0, in: .gmt) }
                    ), displayedComponents: .date)
                    Text("Day: \(due.year.formatted(.number.grouping(.never)))-\(due.month)-\(due.day)")
                        .accessibilityIdentifier("schedule.day")
                }
                DatePicker("Daily reminder", selection: reminder, displayedComponents: .hourAndMinute)
            }
            .environment(\.calendar, componentsCalendar)
            .environment(\.timeZone, .gmt)

            Section("Example controls") {
                Button("Set end to start") { model.setEnd(model.start) }
            }
        }
        .navigationTitle("Schedule")
        .navigationBarTitleDisplayMode(.inline)
    }

    private var minutes: Int { Int(model.duration.components.seconds / 60) }

    private var minutesBinding: Binding<Int> {
        Binding(get: { minutes }, set: { model.duration = .seconds($0 * 60) })
    }

    private func clock(_ date: Date) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = timeZone
        formatter.dateFormat = "HH:mm"
        return formatter.string(from: date)
    }

    // A picker needs Date. Use a fixed calendar and zone to carry civil components without a DST gap.
    private var componentsCalendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = .gmt
        return calendar
    }

    private func day(_ date: Date, in zone: TimeZone) -> CalendarDay {
        let parts = componentsCalendar.dateComponents(in: zone, from: date)
        return CalendarDay(year: Int32(parts.year!), month: Int32(parts.month!), day: Int32(parts.day!))
    }

    private func componentDate(_ day: CalendarDay) -> Date {
        componentsCalendar.date(from: DateComponents(year: Int(day.year), month: Int(day.month), day: Int(day.day)))!
    }

    private var reminder: Binding<Date> {
        Binding(get: {
            componentsCalendar.date(from: DateComponents(year: 2000, month: 1, day: 1,
                hour: Int(model.reminder.hour), minute: Int(model.reminder.minute)))!
        }, set: { date in
            let parts = componentsCalendar.dateComponents([.hour, .minute], from: date)
            model.reminder = ClockTime(hour: Int32(parts.hour!), minute: Int32(parts.minute!))
        })
    }
}

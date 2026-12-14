using AdamE.Oahu;

namespace ReferenceApp;

public sealed record CalendarDay(int Year, int Month, int Day);
public sealed record ClockTime(int Hour, int Minute);

public sealed partial class ProjectTask
{
    private readonly EditableSource<TimeSpan> _duration = new(TimeSpan.FromHours(1),
        (_, proposed) => TimeSpan.FromMinutes(Math.Clamp(proposed.TotalMinutes, 15, 480)));

    // The example begins just before the New York spring clock change.
    public IOahuEditable<DateTimeOffset> Start { get; } = new EditableSource<DateTimeOffset>(
        new DateTimeOffset(2026, 3, 8, 6, 30, 0, TimeSpan.Zero),
        (current, proposed) => proposed.Year is >= 2000 and <= 2100 ? proposed : current);

    public IOahuEditable<TimeSpan> Duration => _duration;
    private IOahuState<DateTimeOffset>? _end;
    public IOahuState<DateTimeOffset> End => _end ??= OahuState.Derive(Start, Duration, (start, duration) => start + duration);

    public void SetEnd(DateTimeOffset proposed) => _duration.Edit(proposed - Start.Current);

    public IOahuEditable<CalendarDay?> DueDay { get; } = new EditableSource<CalendarDay?>(null,
        (current, proposed) => proposed is null || IsValid(proposed) ? proposed : current);

    public IOahuEditable<ClockTime> Reminder { get; } = new EditableSource<ClockTime>(new(9, 0),
        (current, proposed) => proposed is { Hour: >= 0 and < 24, Minute: >= 0 and < 60 } ? proposed : current);

    private static bool IsValid(CalendarDay day) =>
        day.Year is >= 1 and <= 9999 && day.Month is >= 1 and <= 12 &&
        day.Day >= 1 && day.Day <= DateTime.DaysInMonth(day.Year, day.Month);
}

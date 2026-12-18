using AdamE.Oahu;

namespace ReferenceApp;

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

    public IOahuEditable<DateOnly?> DueDay { get; } = new EditableSource<DateOnly?>(null);
    public IOahuEditable<TimeOnly> Reminder { get; } = new EditableSource<TimeOnly>(new(9, 0),
        (_, proposed) => new TimeOnly(proposed.Hour, proposed.Minute));
}

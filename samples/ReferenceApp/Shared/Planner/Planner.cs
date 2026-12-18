namespace ReferenceApp;

// Persist only committed values. Mounts, editor drafts and navigation belong to a live session.
public sealed record PlannedTask(string Key, string Title, DateTimeOffset Start, int Minutes,
    DateOnly? DueDay, TimeOnly Reminder, bool Favorite, bool Completed)
{
    public DateTimeOffset End => Start.AddMinutes(Minutes);

    public static PlannedTask Create(string key, string title) =>
        new(key, title.Trim(), new DateTimeOffset(2026, 3, 8, 6, 30, 0, TimeSpan.Zero),
            60, null, new TimeOnly(9, 0), false, false);

    public PlannedTask Reschedule(DateTimeOffset start, int minutes) => this with
    {
        Start = start.Year is >= 2000 and <= 2100 ? start : Start,
        Minutes = Math.Clamp(minutes, 15, 480)
    };
}

public sealed record PlannerDocument(int Version, PlannedTask[] Studio, PlannedTask[] Home)
{
    public static PlannerDocument Example() => new(1,
        [PlannedTask.Create("studio-proof", "Check the proof"),
         PlannedTask.Create("studio-illustrations", "Review illustrations"),
         PlannedTask.Create("studio-references", "Update references")],
        [PlannedTask.Create("home-seedlings", "Choose seedlings"),
         PlannedTask.Create("home-soil", "Prepare the soil")]);

    public void Validate()
    {
        if (Version != 1 || !Valid(Studio, "studio-") || !Valid(Home, "home-"))
            throw new InvalidDataException("Unsupported or invalid planner data.");
    }

    private static bool Valid(PlannedTask[] tasks, string prefix)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return tasks is not null && tasks.All(task =>
            task is { Key: not null, Minutes: >= 15 and <= 480, Start.Year: >= 2000 and <= 2100 } &&
            !string.IsNullOrWhiteSpace(task.Title) && task.Key.StartsWith(prefix, StringComparison.Ordinal) &&
            task.Key.Length > prefix.Length && task.Key.Length <= 64 &&
            task.Key[prefix.Length..].All(char.IsAsciiLetterOrDigit) && seen.Add(task.Key));
    }
}

public sealed record Appointment(PlannedTask Task, bool Conflict);

public sealed record Agenda(Appointment[] Items, int OpenMinutes)
{
    public static Agenda Build(IEnumerable<PlannedTask> tasks)
    {
        var sorted = tasks.OrderBy(t => t.Completed).ThenBy(t => t.Start).ThenBy(t => t.Key, StringComparer.Ordinal).ToArray();
        // An earlier long appointment may overlap several shorter, disjoint ones.
        var latestEnd = DateTimeOffset.MinValue;
        int minutes = 0;
        var items = new Appointment[sorted.Length];
        for (int i = 0; i < sorted.Length; i++)
        {
            var task = sorted[i];
            bool conflict = false;
            if (!task.Completed)
            {
                minutes += task.Minutes;
                conflict = task.Start < latestEnd ||
                    (i + 1 < sorted.Length && !sorted[i + 1].Completed && sorted[i + 1].Start < task.End);
                if (task.End > latestEnd) latestEnd = task.End;
            }
            items[i] = new(task, conflict);
        }
        return new(items, minutes);
    }
}

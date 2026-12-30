namespace ReferenceApp;

// Simulator experiment only. Record stages, never paths, identifiers or arbitrary text.
public static class RelaunchProbe
{
    public static void Write(string stage)
    {
        if (!OperatingSystem.IsIOS()) return;
        var directory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        File.AppendAllText(Path.Combine(directory, "managed.log"),
            $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()} {Environment.ProcessId} {stage}\n");
    }

    public static string Title(string? value) => value switch
    {
        "Choose seedlings draft" => "edited",
        "Choose seedlings" => "original",
        "Default store control" => "control",
        null => "missing",
        _ => "other"
    };

    public static void Snapshot(string stage, PlannedTask[] tasks)
    {
        var task = tasks.FirstOrDefault(t => t.Key == "home-seedlings");
        Write($"{stage} {Title(task?.Title)} favorite={task?.Favorite} duration75={task?.Minutes == 75}");
    }
}

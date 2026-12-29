namespace AdamE.Oahu.Cli;

internal static class SetupWriter
{
    public static void Apply(List<SetupChange> changes)
    {
        var applied = new Stack<SetupChange>();
        try
        {
            foreach (var change in changes)
            {
                Replace(change.Path, change.Original, change.Content, change.Executable);
                applied.Push(change);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            var pending = new List<string>();
            while (applied.TryPop(out var change))
            {
                try
                {
                    Replace(change.Path, change.Content, change.Original, false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    pending.Add(change.Path);
                }
            }
            if (pending.Count > 0)
                throw new IOException($"{failure.Message} Review interrupted edits in {string.Join(", ", pending)}.", failure);
            throw;
        }
    }

    private static void Replace(string path, byte[]? expected, byte[]? updated, bool executable)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (updated is not null)
            {
                File.WriteAllBytes(staging, updated);
                if (!OperatingSystem.IsWindows())
                {
                    if (expected is not null)
                        File.SetUnixFileMode(staging, File.GetUnixFileMode(path));
                    if (executable)
                        File.SetUnixFileMode(staging, File.GetUnixFileMode(staging) | UnixFileMode.UserExecute);
                }
            }
            if (new FileInfo(path).LinkTarget is not null ||
                expected is not null && !File.ReadAllBytes(path).AsSpan().SequenceEqual(expected))
                throw new IOException($"The file changed while planning setup: {path}.");
            if (updated is null)
                File.Delete(path);
            else
                File.Move(staging, path, overwrite: expected is not null);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}

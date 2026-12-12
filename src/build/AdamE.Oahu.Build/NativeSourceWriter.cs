namespace AdamE.Oahu.Build;

/// <summary>Writes generated Swift and Kotlin types to portable source filenames in one directory.</summary>
/// <remarks>
/// Type names start with an uppercase ASCII letter and contain only ASCII letters, digits, and
/// underscores. Names reserved by Windows or Git for Windows receive a trailing underscore before
/// the extension on every operating system. A type named <c>Aux</c> is written to <c>Aux_.swift</c>
/// or <c>Aux_.kt</c>.
/// The filename stem, including any added underscore, is limited to 200 ASCII characters.
/// An overlong stem causes an <see cref="ArgumentException"/> before any file for that type is written.
/// Use one writer for all contracts sharing an output directory and give it exclusive use of that
/// directory throughout generation. Writes can run concurrently. An existing or reserved filename
/// that matches the requested filename ignoring case causes an <see cref="IOException"/> on every
/// operating system. The writer preserves the supplied source text and encodes it as UTF-8 without
/// a byte order mark. Ill-formed UTF-16 causes an <see cref="System.Text.EncoderFallbackException"/>
/// before the output file is published.
/// </remarks>
public sealed class NativeSourceWriter
{
    /// <summary>The most characters a source file's stem has, with the underscore a reserved name takes.</summary>
    internal const int MaxFileStemLength = 200;

    /// <summary>The names Windows or Git for Windows reserve for devices, compared ignoring case.</summary>
    internal static readonly IReadOnlySet<string> ReservedFileStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "AUX", "CON", "NUL", "PRN",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private readonly string _outputDirectory;
    private readonly HashSet<string> _fileNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Creates a writer for an existing staging directory and reserves the names of entries already there.</summary>
    public NativeSourceWriter(string outputDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(outputDirectory);
        _outputDirectory = Path.GetFullPath(outputDirectory);
        foreach (string entry in Directory.EnumerateFileSystemEntries(_outputDirectory))
            _fileNames.Add(Path.GetFileName(entry));
    }

    /// <summary>Writes the supplied Swift source for a contract type to a new <c>.swift</c> file.</summary>
    public void WriteSwift(string typeName, string source) => Write(typeName, source, ".swift");

    /// <summary>Writes the supplied Kotlin source for a contract type to a new <c>.kt</c> file.</summary>
    public void WriteKotlin(string typeName, string source) => Write(typeName, source, ".kt");

    private void Write(string typeName, string source, string extension)
    {
        ArgumentException.ThrowIfNullOrEmpty(typeName);
        ArgumentNullException.ThrowIfNull(source);
        if (!char.IsAsciiLetterUpper(typeName[0]) || typeName.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
        {
            throw new ArgumentException(
                "A contract type name must start with an uppercase ASCII letter and contain only ASCII letters, digits, or underscores.",
                nameof(typeName));
        }

        string stem = ReservedFileStems.Contains(typeName) ? typeName + "_" : typeName;
        string fileName = stem + extension;
        if (stem.Length > MaxFileStemLength)
        {
            throw new ArgumentException(
                $"The generated source filename '{fileName}' for type '{typeName}' has a stem of {stem.Length} characters. The limit is {MaxFileStemLength}.",
                nameof(typeName));
        }

        lock (_fileNames)
        {
            if (!_fileNames.Add(fileName))
                throw new IOException($"The output filename '{fileName}' is already in use in '{_outputDirectory}'.");
        }

        try
        {
            WriteNewFile(fileName, source);
        }
        catch
        {
            lock (_fileNames)
                _fileNames.Remove(fileName);
            throw;
        }
    }

    private void WriteNewFile(string fileName, string source)
    {
        string destination = Path.Combine(_outputDirectory, fileName);
        string temporary = Path.Combine(_outputDirectory, Path.GetRandomFileName());
        var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
            using (var writer = new StreamWriter(file))
            {
                writer.Write(source);
            }
            File.Move(temporary, destination);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch
            {
                // Cleanup is best-effort. Preserve the exception that caused the write to fail.
            }
            throw;
        }
    }
}

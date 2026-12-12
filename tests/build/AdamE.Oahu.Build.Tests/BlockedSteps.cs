using System.Collections.Immutable;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The table of <see cref="OwnedFolder"/>'s remarks, as cases: for each step a write takes on the disk, a state of the
/// folder that makes the step fail whatever the disk does, and the plan the run then has; and states the write
/// recovers from or that are in no step's way.
/// </summary>
/// <param name="Name">The step and the state.</param>
/// <param name="Refusal">The ID of the refusal, or null when the write goes on and succeeds.</param>
/// <param name="Arrange">Builds the case under the folder given, and gives the output folder and the plan.</param>
/// <param name="Step">The step itself, as the write would take it, on the output folder: it fails there.</param>
internal sealed record BlockedStep(string Name, string? Refusal, Func<string, (string Folder, OutputFile[] Plan)> Arrange, Action<string>? Step)
{
    internal static readonly OutputFile[] Base = [Source("A.swift", "a\n"), Source("Contracts/Old.swift", "o\n")];

    internal static readonly BlockedStep[] All =
    [
        new("the folder made: a folder above it is a file", NativeRules.FolderRefused, root =>
        {
            File.WriteAllText(Path.Combine(root, "File"), "mine\n");
            return (Path.Combine(root, "File", "Out"), Base);
        }, folder => Directory.CreateDirectory(folder)),
        new("the folder made: a folder above it is a link to a file", NativeRules.FolderRefused, root =>
        {
            File.WriteAllText(Path.Combine(root, "file.txt"), "mine\n");
            Link(() => File.CreateSymbolicLink(Path.Combine(root, "ToFile"), Path.Combine(root, "file.txt")));
            return (Path.Combine(root, "ToFile", "Out"), Base);
        }, folder => Directory.CreateDirectory(folder)),
        new("the folder made: a folder above it is a link that leads nowhere", NativeRules.FolderRefused, root =>
        {
            Link(() => Directory.CreateSymbolicLink(Path.Combine(root, "Dangling"), Path.Combine(root, "nowhere")));
            return (Path.Combine(root, "Dangling", "Out"), Base);
        }, folder => Directory.CreateDirectory(folder)),
        // A link whose target goes up with "..", from beneath another link (review raf:38b136e62d): a Unix system takes the
        // ".." from where the first link leads, real/nested, and so reaches real/out; Windows takes it from the target's
        // text, and so reaches out beside the first link. A row makes one of the two folders; whether the folders above
        // the output lead anywhere is the file system's answer, so which row is refused is the system's.
        new("the folder made: a link above it through a link and \"..\", with only the folder beside that link", OperatingSystem.IsWindows() ? null : NativeRules.FolderRefused,
            root => UpThroughALink(root, Path.Combine(root, "out")), folder => Directory.CreateDirectory(folder)),
        new("the folder made: a link above it through a link and \"..\", with only the folder that link's target is in", OperatingSystem.IsWindows() ? NativeRules.FolderRefused : null,
            root => UpThroughALink(root, Path.Combine(root, "real", "out")), folder => Directory.CreateDirectory(folder)),
        new("the marker written: a folder at its staged name", NativeRules.PathTaken, root =>
        {
            var folder = Written(root);
            Directory.CreateDirectory(Path.Combine(folder, ".oahu-generated.oahu-tmp"));
            return (folder, [.. Base, Source("New.swift", "n\n")]);
        }, folder => New(Path.Combine(folder, ".oahu-generated.oahu-tmp"))),
        new("the marker written: a link at its staged name", NativeRules.PathTaken, root =>
        {
            var folder = Written(root);
            File.WriteAllText(Path.Combine(root, "elsewhere.txt"), "mine\n");
            Link(() => File.CreateSymbolicLink(Path.Combine(folder, ".oahu-generated.oahu-tmp"), Path.Combine(root, "elsewhere.txt")));
            return (folder, [.. Base, Source("New.swift", "n\n")]);
        }, folder => New(Path.Combine(folder, ".oahu-generated.oahu-tmp"))),
        new("the marker written: a staged marker a stopped run left, deleted as the tool's", null, root =>
        {
            var folder = Written(root);
            File.WriteAllText(Path.Combine(folder, ".oahu-generated.oahu-tmp"), "half a marker");
            return (folder, [.. Base, Source("New.swift", "n\n")]);
        }, null),
        new("the marker not written: a folder at its staged name is in no step's way", null, root =>
        {
            var folder = Written(root);
            Directory.CreateDirectory(Path.Combine(folder, ".oahu-generated.oahu-tmp"));
            return (folder, Base);
        }, null),
        new("a folder re-spelled: a user's file in the planned folder's staged name", NativeRules.PathTaken, root =>
        {
            var folder = Written(root);
            Directory.CreateDirectory(Path.Combine(folder, "contracts.oahu-tmp"));
            File.WriteAllText(Path.Combine(folder, "contracts.oahu-tmp", "Notes.txt"), "mine\n");
            return (folder, [Source("A.swift", "a\n"), Source("contracts/New.swift", "n\n")]);
        }, folder => Directory.Move(Path.Combine(folder, "Contracts"), Path.Combine(folder, "contracts.oahu-tmp"))),
        new("a folder re-spelled: an empty folder at the planned folder's staged name", NativeRules.PathTaken, root =>
        {
            var folder = Written(root);
            Directory.CreateDirectory(Path.Combine(folder, "contracts.oahu-tmp"));
            return (folder, [Source("A.swift", "a\n"), Source("contracts/New.swift", "n\n")]);
        }, folder => Directory.Move(Path.Combine(folder, "Contracts"), Path.Combine(folder, "contracts.oahu-tmp"))),
        new("a folder re-spelled: a file at the planned folder's staged name", NativeRules.PathTaken, root =>
        {
            var folder = Written(root);
            File.WriteAllText(Path.Combine(folder, "contracts.oahu-tmp"), "mine\n");
            return (folder, [Source("A.swift", "a\n"), Source("contracts/New.swift", "n\n")]);
        }, folder => Directory.Move(Path.Combine(folder, "Contracts"), Path.Combine(folder, "contracts.oahu-tmp"))),
        new("a folder re-spelled: nothing in the way", null, root =>
        {
            var folder = Written(root);
            return (folder, [Source("A.swift", "a\n"), Source("contracts/New.swift", "n\n")]);
        }, null),
        new("the Git attributes written: a folder at their staged name", NativeRules.PathTaken, root =>
        {
            var folder = Written(root);
            Directory.CreateDirectory(Path.Combine(folder, ".gitattributes.oahu-tmp"));
            return (folder, Base);
        }, folder => New(Path.Combine(folder, ".gitattributes.oahu-tmp"))),
        new("a planned file written: a folder at its staged name", NativeRules.PathTaken, root =>
        {
            var folder = Written(root);
            Directory.CreateDirectory(Path.Combine(folder, "New.swift.oahu-tmp"));
            return (folder, [.. Base, Source("New.swift", "n\n")]);
        }, folder => New(Path.Combine(folder, "New.swift.oahu-tmp"))),
        new("a planned file written: a file at one of its folders", NativeRules.PathTaken, root =>
        {
            var folder = Written(root);
            File.WriteAllText(Path.Combine(folder, "Deep"), "mine\n");
            return (folder, [.. Base, Source("Deep/X.swift", "x\n")]);
        }, folder => Directory.CreateDirectory(Path.Combine(folder, "Deep"))),
    ];

    public static TheoryData<string> Names => [.. All.Select(step => step.Name)];

    public static TheoryData<string> RefusedNames => [.. All.Where(step => step.Refusal is not null).Select(step => step.Name)];

    internal static BlockedStep Named(string name) => All.Single(step => step.Name == name);

    public override string ToString() => Name;

    // The Swift output written with the base plan, under the folder given.
    private static string Written(string root)
    {
        var folder = Path.Combine(root, "Out");
        Assert.Empty(OwnedFolder.Write(folder, "swift", Base, [], TestContext.Current.CancellationToken).Diagnostics);
        return folder;
    }

    // hop -> real/nested, and alias -> hop/../out, both relative; the folder given made; the output in alias.
    private static (string Folder, OutputFile[] Plan) UpThroughALink(string root, string made)
    {
        var separator = Path.DirectorySeparatorChar;
        Directory.CreateDirectory(Path.Combine(root, "real", "nested"));
        Link(() => Directory.CreateSymbolicLink(Path.Combine(root, "hop"), Path.Combine("real", "nested")));
        Link(() => Directory.CreateSymbolicLink(Path.Combine(root, "alias"), $"hop{separator}..{separator}out"));
        Directory.CreateDirectory(made);
        return (Path.Combine(root, "alias", "Out"), Base);
    }

    // Makes the file new, as the write stages one.
    private static void New(string path)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    private static void Link(Action link)
    {
        try
        {
            link();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This system does not let the test make a symbolic link.");
        }
    }

    internal static OutputFile Source(string path, string text)
    {
        var parts = path.Split('/');
        var name = parts[^1];
        var dot = name.LastIndexOf('.');
        return new OutputFile(new OutputPath(parts[..^1].ToImmutableArray(), name[..dot], name[dot..]), text);
    }
}

using System.Runtime.Versioning;
using System.Text;
using Xunit;

namespace AdamE.Oahu.Cli.Tests;

/// <summary>
/// <c>oahu init</c> and the files on disk: the bytes and the mode of a file it edits, the files it does not write
/// over, the spelling of the paths it writes, and a write that fails part-way.
/// </summary>
public sealed class InitFilesTests
{
    private const string Failed = "OAHUCLI001";
    private const string Conflict = "OAHUCLI006";

    [Fact]
    public void An_edited_file_keeps_every_byte_outside_the_new_group_and_its_mode()
    {
        using var app = new Workspace();
        var project = app.Ios();
        File.WriteAllText(project, "\uFEFF" + File.ReadAllText(project).ReplaceLineEndings("\r\n"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(project, mode);
        var before = File.ReadAllBytes(project);
        var close = before.AsSpan().LastIndexOf("</Project>"u8);

        app.Tool(0, app.InitIos());

        var after = File.ReadAllBytes(project);
        Assert.Equal([0xEF, 0xBB, 0xBF], after[..3]);
        Assert.Equal(before[..close], after[..close]);
        Assert.Equal(before[close..], after[^(before.Length - close)..]);
        var added = Encoding.UTF8.GetString(after[close..^(before.Length - close)]);
        Assert.StartsWith("    <ItemGroup>\r\n", added);
        Assert.DoesNotContain("\n", added.Replace("\r\n", ""));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(mode, File.GetUnixFileMode(project));
    }

    [Fact]
    public void A_project_file_that_is_a_symbolic_link_is_not_written_through()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a symbolic link needs a privilege on Windows.");
        using var app = new Workspace();
        var project = app.Ios();
        File.Move(project, project + ".real");
        File.CreateSymbolicLink(project, project + ".real");
        var before = app.Snapshot();

        var run = app.Tool(1, app.InitIos());

        Assert.Equal([Conflict], run.Codes);
        Assert.StartsWith(project + " is a symbolic link", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void A_read_only_file_is_not_written_over_and_nothing_else_is_written()
    {
        using var app = new Workspace();
        var project = app.Ios();
        File.SetAttributes(project, File.GetAttributes(project) | FileAttributes.ReadOnly);
        try
        {
            var before = app.Snapshot();

            var run = app.Tool(1, app.InitIos());

            Assert.Equal([Conflict], run.Codes);
            Assert.StartsWith(project + " is read-only", run.Message);
            Assert.Equal(before, app.Snapshot());
        }
        finally
        {
            File.SetAttributes(project, File.GetAttributes(project) & ~FileAttributes.ReadOnly);
        }
    }

    [Fact]
    public void A_central_versions_file_that_is_not_UTF_8_is_named()
    {
        using var app = new Workspace();
        app.Ios();
        var central = app.Write("Directory.Packages.props", "");
        File.WriteAllText(central, "<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup></Project>", Encoding.Unicode);
        var before = app.Snapshot();

        var run = app.Tool(1, app.InitIos());

        Assert.Equal([Conflict], run.Codes);
        Assert.StartsWith(central + " is not UTF-8 text", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void A_write_that_fails_reports_the_file_and_what_was_written_and_the_next_run_finishes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A folder's mode does not stop a write on Windows.");
        using var app = new Workspace();
        var project = app.Ios();
        var original = File.ReadAllBytes(project);
        var folder = app.At("Shop.iOS");
        Directory.CreateDirectory(Path.Combine(folder, "Screens"));
        var mode = File.GetUnixFileMode(folder);

        // The starter goes into a folder that can be written to, and the project file's own folder cannot.
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Run failed;
        string output;
        try
        {
            failed = app.Tool(1, app.InitIos());
            foreach (var file in Directory.GetFiles(Path.Combine(folder, "Screens"), "*", SearchOption.AllDirectories))
                File.Delete(file);
            output = app.Text(1, app.InitIos()).Output;
        }
        finally
        {
            File.SetUnixFileMode(folder, mode);
        }

        Assert.Equal([Failed], failed.Codes);
        Assert.StartsWith(project + " could not be written.", failed.Message);
        Assert.EndsWith("The files written before it stay (3). Fix the cause, then run init again to finish.", failed.Message);
        Assert.Equal(project, failed.Json.GetProperty("diagnostics")[0].GetProperty("path").GetString());
        Assert.Equal(
            ["create Shop.iOS/Screens/Package.swift", "create Shop.iOS/Screens/Sources/Screens/Screens.swift", "create Shop.iOS/Screens/.gitignore"],
            app.Changes(failed));
        Assert.Contains("Written before the failure:", output);
        Assert.Equal(original, File.ReadAllBytes(project));
        Assert.True(File.Exists(app.At("Shop.iOS/Screens/Package.swift")));
        Assert.Empty(Directory.GetFiles(folder, "*.tmp", SearchOption.AllDirectories));

        Assert.Equal(["update Shop.iOS/Shop.iOS.csproj"], app.Changes(app.Tool(0, app.InitIos())));
    }

    [Fact]
    public void A_path_typed_in_another_letter_case_is_written_as_the_disk_spells_it()
    {
        using var app = new Workspace();
        var project = app.Ios();
        app.Library("Shop.Contracts");
        Assert.SkipUnless(File.Exists(app.At("shop.ios/shop.ios.csproj")), "This disk tells letter case apart.");

        var run = app.Tool(0, "init", "--platform", "ios", "--project", app.At("shop.ios/shop.ios.csproj"));

        Assert.Equal(project, run.Json.GetProperty("project").GetString());
        Assert.Contains("""<ProjectReference Include="../Shop.Contracts/Shop.Contracts.csproj" />""", File.ReadAllText(project));
    }

    [Fact]
    public void The_naming_convention_does_not_depend_on_the_machines_language()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The language of a process is not set by its environment on Windows.");
        using var app = new Workspace();
        var project = app.App("Shop.IOS/Shop.IOS.csproj", "iOS", "17.0");
        app.Library("Shop.Contracts");
        app.Environment["LC_ALL"] = "tr_TR.UTF-8";
        app.Environment["LANG"] = "tr_TR.UTF-8";

        app.Tool(0, "init", "--platform", "ios", "--project", project);

        Assert.Contains("""<ProjectReference Include="../Shop.Contracts/Shop.Contracts.csproj" />""", File.ReadAllText(project));
    }
}

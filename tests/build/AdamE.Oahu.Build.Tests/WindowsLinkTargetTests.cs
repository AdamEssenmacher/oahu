using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// Each row of the table of shapes a Windows link's stored target can have, read as Windows follows it, on every system:
/// the strings are read as Windows paths whatever the system the test runs on (reviews raf:b68944fe63, raf:8ae0b7c1a2,
/// raf:8297a174d4).
/// </summary>
public sealed class WindowsLinkTargetTests
{
    private const string Volume = "Volume{9dfe258a-8f1d-46db-a680-b9e8d6dbf73d}";

    // The link's folder, the target as LinkTarget gives it, and the root and parts it is followed from, or "none" for one
    // that is kept as given.
    [Theory]
    [InlineData(@"C:\p", @"Hop\..\Out", @"C:\ p\Out")]
    [InlineData(@"C:\p", @".\Out\.\.", @"C:\ p\Out")]
    [InlineData(@"C:\p", "Out.", @"C:\ p\Out.")]
    [InlineData(@"C:\p", "Out ", @"C:\ p\Out ")]
    [InlineData(@"C:\p", "nul", @"C:\ p\nul")]
    [InlineData(@"C:\p", @"..\..\..\Out", @"C:\ Out")]
    [InlineData(@"\\server\share\p", @"..\Out", @"\\server\share\ Out")]
    [InlineData(@"C:\p\q", @"\a\..\b", @"C:\ b")]
    [InlineData(@"\\server\share\p", @"\a", @"\\server\share\ a")]
    [InlineData(@"C:\p", "Hop/../Out", "none")]
    [InlineData(@"C:\p", "/a/b", "none")]
    [InlineData(@"C:\p", "C:a", "none")]
    [InlineData(@"C:\p", @"D:\a\..\b", @"D:\ a\..\b")]
    [InlineData(@"C:\p", @"D:/a/b", "none")]
    [InlineData(@"C:\p", @"\\?\D:\a\..\b", @"D:\ a\..\b")]
    [InlineData(@"C:\p", @"\\server\share\a", @"\\server\share\ a")]
    [InlineData(@"C:\p", @"\\server\share", @"\\server\share\ ")]
    [InlineData(@"C:\p", @"\\server\share\a\..\b", "none")]
    [InlineData(@"C:\p", @"\\?\UNC\server\share\a", @"\\server\share\ a")]
    [InlineData(@"C:\p", @"\\?\UNC\server\share\a\..\b", "none")]
    [InlineData(@"C:\p", @"\??\D:\a", "none")]
    [InlineData(@"C:\p", @"\\.\D:\a", "none")]
    [InlineData(@"C:\p", @"\\?\Volume{0}\a", "none")]
    [InlineData(@"C:\p", $@"\\?\{Volume}\a", "none")]
    [InlineData(@"\\.\C:\p", "Real", @"\\.\C:\ p\Real")]
    [InlineData(@"C:\p", @"\\server", "none")]
    [InlineData(@"C:\p", @"Volume{0}\a", @"C:\ p\Volume{0}\a")]
    public void A_target_is_followed_from_the_root_its_shape_gives(string folder, string target, string expected)
    {
        var follow = OwnedFolder.FollowOnWindows(folder, target);

        Assert.Equal(expected, follow is { } found ? $"{found.Root} {string.Join('\\', found.Parts)}" : "none");
    }

    // Two paths to one folder resolve to one string: from a folder under each root the walk knows, a target that stays on
    // that root gives the root as the folder has it, a \\?\ or \\.\ prefix included, and a target with its own root gives
    // that root, as the folder named directly would have them (reviews raf:f39e3e868e, raf:23d047e3c9; #797).
    public static TheoryData<string, string, string> Roots()
    {
        var rows = new TheoryData<string, string, string>();
        foreach (var root in new[]
                 {
                     @"C:\", @"\\server\share\", @"\\?\C:\", @"\\.\C:\", @"\\?\UNC\server\share\", @"\\.\UNC\server\share\",
                     $@"\\?\{Volume}\", $@"\\.\{Volume}\",
                 })
        {
            rows.Add(root + "p", @"..\Out", root + "Out");
            rows.Add(root + "p", @"\Out", root + "Out");
            rows.Add(root + "p", @"D:\Out", @"D:\Out");
            rows.Add(root + "p", @"\\other\share\Out", @"\\other\share\Out");
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(Roots))]
    public void A_target_followed_from_each_form_of_root_reads_as_the_folder_named_directly(string folder, string target, string expected)
    {
        var follow = OwnedFolder.FollowOnWindows(folder, target);

        Assert.NotNull(follow);
        Assert.Equal(expected, follow.Value.Root + string.Join('\\', follow.Value.Parts));
    }

    // Each string has the one shape its form gives, the prefixed forms read first.
    [Theory]
    [InlineData("", "Relative")]
    [InlineData(@"a\b", "Relative")]
    [InlineData(@"\a", "RootRelative")]
    [InlineData("/a", "RootRelative")]
    [InlineData("C:a", "DriveRelative")]
    [InlineData("C:", "DriveRelative")]
    [InlineData(@"C:\a", "DriveAbsolute")]
    [InlineData("C:/a", "DriveAbsolute")]
    [InlineData(@"\\?\C:\a", "DriveAbsolute")]
    [InlineData(@"\\server\share\a", "Unc")]
    [InlineData("//server/share/a", "Unc")]
    [InlineData(@"\\?\UNC\server\share\a", "Unc")]
    [InlineData(@"\\?\unc\server\share", "Unc")]
    [InlineData(@"\\server", "Other")]
    [InlineData(@"\\?\Volume{0}\a", "Other")]
    [InlineData(@"\??\C:\a", "Other")]
    [InlineData(@"\\.\C:\a", "DriveAbsolute")]
    [InlineData(@"\\.\UNC\server\share\a", "Unc")]
    [InlineData($@"\\?\{Volume}\a", "Volume")]
    [InlineData($@"\\.\{Volume}\", "Volume")]
    [InlineData($@"\\?\{Volume}", "Other")]
    [InlineData("//?/C:/a", "Other")]
    [InlineData(@"\\?", "Other")]
    public void Each_path_has_one_shape(string path, string kind) =>
        Assert.Equal(kind, OwnedFolder.WindowsShape(path).Kind.ToString());

    // The form a resolved Windows path is compared in, on every system: a prefixed path on a drive or a share reads as the
    // path without the prefix, its parts as given, and any other path keeps its form (#741, #742).
    [Theory]
    [InlineData(@"\\?\C:\p\Out", @"C:\p\Out")]
    [InlineData(@"\\.\C:\p\Out", @"C:\p\Out")]
    [InlineData(@"\\?\c:\P\out", @"c:\P\out")]
    [InlineData(@"\\?\C:\", @"C:\")]
    [InlineData(@"\\?\C:\p\Out.", @"C:\p\Out.")]
    [InlineData(@"\\?\C:\p\Out ", @"C:\p\Out ")]
    [InlineData(@"\\?\C:\p\..\Out", @"C:\p\..\Out")]
    [InlineData(@"\\?\UNC\server\share\a", @"\\server\share\a")]
    [InlineData(@"\\?\unc\server\share", @"\\server\share")]
    [InlineData(@"\\.\UNC\server\share\a", @"\\server\share\a")]
    [InlineData(@"\\?\Volume{9dfe258a-8f1d-46db-a680-b9e8d6dbf73d}\a", @"\\?\Volume{9dfe258a-8f1d-46db-a680-b9e8d6dbf73d}\a")]
    [InlineData(@"\\.\Volume{9dfe258a-8f1d-46db-a680-b9e8d6dbf73d}\a", @"\\?\Volume{9dfe258a-8f1d-46db-a680-b9e8d6dbf73d}\a")]
    [InlineData(@"\\?\C:/p", @"\\?\C:/p")]
    [InlineData(@"\\?\C:", @"\\?\C:")]
    [InlineData(@"C:\p\Out", @"C:\p\Out")]
    [InlineData(@"\\server\share\a", @"\\server\share\a")]
    [InlineData(@"\??\C:\a", @"\??\C:\a")]
    public void A_resolved_windows_path_is_compared_in_one_form_whatever_its_prefix(string path, string compared) =>
        Assert.Equal(compared, OwnedFolder.WindowsCompared(path));

    // The first part of a target as LinkTarget gives it names a volume only as Volume{ and a GUID in its usual form.
    [Theory]
    [InlineData(@"Volume{9dfe258a-8f1d-46db-a680-b9e8d6dbf73d}\a\b", "Volume{9dfe258a-8f1d-46db-a680-b9e8d6dbf73d}")]
    [InlineData(@"Volume{9dfe258a-8f1d-46db-a680-b9e8d6dbf73d}\", "Volume{9dfe258a-8f1d-46db-a680-b9e8d6dbf73d}")]
    [InlineData("volume{9DFE258A-8F1D-46DB-A680-B9E8D6DBF73D}", "volume{9DFE258A-8F1D-46DB-A680-B9E8D6DBF73D}")]
    [InlineData(@"Volume{0}\a", null)]
    [InlineData(@"Volume{9dfe258a8f1d46dba680b9e8d6dbf73d}\a", null)]
    [InlineData(@"a\Volume{9dfe258a-8f1d-46db-a680-b9e8d6dbf73d}", null)]
    [InlineData(@"\\?\Volume{9dfe258a-8f1d-46db-a680-b9e8d6dbf73d}\a", null)]
    [InlineData(@"C:\a", null)]
    public void A_target_names_a_volume_only_by_its_guid_first(string target, string? name) =>
        Assert.Equal(name, OwnedFolder.VolumeName(target));

    // The path the file system names for where a link to a volume path finally leads is followed whole, on a drive or a
    // share, and not when it is the link itself, as for a volume mounted on a folder with no drive letter, which would
    // read the same link again (raf:28d02f6084).
    [Theory]
    [InlineData(@"C:\p\J", @"C:\Users\runneradmin\Real", @"C:\ Users\runneradmin\Real")]
    [InlineData(@"C:\p\J", @"\\?\D:\Real", @"D:\ Real")]
    [InlineData(@"C:\p\J", @"D:\", @"D:\ ")]
    [InlineData(@"C:\p\J", @"\\server\share\Real", @"\\server\share\ Real")]
    [InlineData(@"C:\mnt", @"C:\mnt", "none")]
    [InlineData(@"C:\mnt", @"\\?\c:\MNT\", "none")]
    [InlineData(@"\\?\C:\mnt", @"C:\mnt", "none")]
    [InlineData(@"C:\p\J", $@"\\?\{Volume}\Real", "none")]
    [InlineData(@"C:\p\J", @"Real", "none")]
    public void The_final_path_of_a_link_to_a_volume_path_is_followed_unless_it_is_the_link(string link, string final, string expected)
    {
        var found = OwnedFolder.FinalTarget(link, final);

        Assert.Equal(expected, found is { } path ? $"{path.Root} {string.Join('\\', path.Parts)}" : "none");
    }

    // A target that reads Volume{guid}\Real is read in one order: where the file system says the link finally leads,
    // when that is there and is not the link; else the volume path, when the volume is there; else the target as
    // relative. Each row: where the link finally leads ("none" when that cannot be had), whether the volume is there,
    // and the root and parts the link leads to (raf:ad47c14670, raf:28d02f6084, #738).
    [Theory]
    [InlineData(@"C:\p", $@"C:\p\{Volume}\Real", true, $@"C:\ p\{Volume}\Real")] // a relative link to a folder named like the volume
    [InlineData(@"C:\p", $@"C:\p\{Volume}\Real", false, $@"C:\ p\{Volume}\Real")] // the same, with no such volume
    [InlineData(@"C:\p", @"D:\Real", true, @"D:\ Real")] // a junction to a volume with a drive letter
    [InlineData(@"C:\p", @"\\server\share\Real", true, @"\\server\share\ Real")]
    [InlineData(@"C:\p", @"C:\p\Alias", true, $@"\\?\{Volume}\ Real")] // the volume is mounted on the link itself
    [InlineData(@"C:\p", @"C:\p\Alias", false, $@"C:\ p\{Volume}\Real")]
    [InlineData(@"C:\p", "none", true, $@"\\?\{Volume}\ Real")] // no drive letter, or not there yet, or leads nowhere
    [InlineData(@"C:\p", "none", false, $@"C:\ p\{Volume}\Real")] // only the relative reading is left
    [InlineData(@"\??\C:\p", "none", false, "none")] // a folder whose root the walk does not know
    public void A_target_named_like_a_volume_is_read_in_one_order(string folder, string final, bool volumeThere, string expected)
    {
        var found = OwnedFolder.ReadVolumeTarget(folder, folder + @"\Alias", $@"{Volume}\Real", final == "none" ? null : final, volumeThere);

        Assert.Equal(expected, found is { } path ? $"{path.Root} {string.Join('\\', path.Parts)}" : "none");
    }

    // Each shape of a Windows link's target is one of three things to the walk: followed from its text; followed to where
    // the file system says the link finally leads, for a text the tool does not read; or a link the walk cannot follow,
    // when neither names its end. Each row: the target, where the link finally leads ("none" when that cannot be had),
    // whether the volume is there, and the reading.
    [Theory]
    [InlineData("Real", "none", false, @"Followed C:\ p\Real")]
    [InlineData(@"D:\Out", "none", false, @"Followed D:\ Out")]
    [InlineData(@"\\server\share\Out", "none", false, @"Followed \\server\share\ Out")]
    [InlineData(@"\??\D:\Out", @"D:\Out", false, @"Followed D:\ Out")]
    [InlineData(@"\??\D:\Out", "none", false, "Unfollowed")]
    [InlineData("C:Out", @"C:\cwd\Out", false, @"Followed C:\ cwd\Out")]
    [InlineData("C:Out", "none", false, "Unfollowed")]
    [InlineData("Out/Gen", "none", false, "Unfollowed")]
    [InlineData(@"\\?\UNC\server\share\a\..\b", @"\\server\share\b", false, @"Followed \\server\share\ b")]
    [InlineData(@"\??\D:\Out", @"C:\p\A", false, "Unfollowed")]
    [InlineData($@"{Volume}\Out", "none", true, $@"Followed \\?\{Volume}\ Out")]
    [InlineData($@"{Volume}\Out", @"D:\Out", true, @"Followed D:\ Out")]
    public void A_windows_link_is_followed_from_its_text_or_where_it_leads_or_not_at_all(string target, string final, bool volumeThere, string expected)
    {
        var reading = OwnedFolder.ReadOnWindows(@"C:\p", @"C:\p\A", target, () => final == "none" ? null : final, _ => volumeThere);

        Assert.Equal(expected, reading.Kind == OwnedFolder.PartKind.Followed ? $"Followed {reading.Root} {string.Join('\\', reading.Parts)}" : reading.Kind.ToString());
    }

    // A link under a root the walk does not know, named like a volume that is not there, with no end named: not followed.
    [Fact]
    public void A_windows_link_under_an_unknown_root_with_no_end_is_not_followed() =>
        Assert.Equal(OwnedFolder.PartKind.Unfollowed, OwnedFolder.ReadOnWindows(@"\??\C:\p", @"\??\C:\p\A", $@"{Volume}\Out", () => null, _ => false).Kind);

    // On Windows, through a real link: a folder given with the \\?\ prefix and reached through a link with a relative
    // target resolves to the string the folder named directly with the prefix does.
    [Fact]
    public void On_Windows_a_path_given_with_the_long_path_prefix_keeps_it_through_a_link()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows has the \\\\?\\ prefix.");
        var directory = Directory.CreateTempSubdirectory("oahu-target-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "Out"));
            NativePipelineTests.Linked(Path.Combine(directory.FullName, "Alias"), "Out");
            var prefixed = @"\\?\" + directory.FullName;

            var through = OwnedFolder.Resolve(Path.Combine(prefixed, "Alias", "Gen")).Path;

            Assert.Equal(OwnedFolder.Resolve(Path.Combine(prefixed, "Out", "Gen")).Path, through);
            Assert.StartsWith(@"\\?\", through, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // On Windows, through real links: a target on a share, here the drive's own administrative share, is followed from
    // the share, and not taken as a path from the link's root; one that starts at a single separator is.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void On_Windows_a_link_to_a_share_or_to_a_path_from_the_root_leads_where_windows_writes(bool share)
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows reads a link's target as a Windows path.");
        var directory = Directory.CreateTempSubdirectory("oahu-target-");
        try
        {
            var root = Path.GetPathRoot(directory.FullName)!;
            var under = directory.FullName[root.Length..];
            Directory.CreateDirectory(Path.Combine(directory.FullName, "Out"));
            Directory.CreateDirectory(Path.Combine(directory.FullName, "Real", "Nested"));
            NativePipelineTests.Linked(Path.Combine(directory.FullName, "Hop"), Path.Combine("Real", "Nested"));
            var target = share ? $@"\\localhost\{root[0]}$\{under}\Out" : $@"\{under}\Hop\..\Out";
            var alias = Path.Combine(directory.FullName, "Alias");
            NativePipelineTests.Linked(alias, target);
            var expected = share ? Path.Combine(target, "Gen") : Path.Combine(directory.FullName, "Out", "Gen");
            try
            {
                File.WriteAllText(Path.Combine(alias, "probe"), "");
            }
            catch (Exception exception) when (share && exception is IOException or UnauthorizedAccessException)
            {
                Assert.Skip("This system does not let the test reach its drive's administrative share.");
            }

            Assert.True(File.Exists(Path.Combine(directory.FullName, "Out", "probe")));
            Assert.Equal(expected, OwnedFolder.Resolve(Path.Combine(alias, "Gen")).Path, ignoreCase: true);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // How an open through a link made as a file's failed says whether a file is there, with no need to read it: one
    // held with no reading shared, or that denies reading, is reached; one not there, or a path Windows does not take,
    // is not (#805).
    [Theory]
    [InlineData("none", 0, true)]
    [InlineData("IOException", unchecked((int)0x80070020), true)]
    [InlineData("IOException", unchecked((int)0x80070021), true)]
    [InlineData("UnauthorizedAccessException", unchecked((int)0x80070005), true)]
    [InlineData("SecurityException", 0, true)]
    [InlineData("FileNotFoundException", unchecked((int)0x80070002), false)]
    [InlineData("DirectoryNotFoundException", unchecked((int)0x80070003), false)]
    [InlineData("IOException", unchecked((int)0x800700A1), false)]
    [InlineData("IOException", unchecked((int)0x8007007B), false)]
    [InlineData("IOException", unchecked((int)0x80070780), false)]
    public void An_open_through_a_file_link_reached_a_file_unless_nothing_was_there(string failure, int result, bool reached)
    {
        Exception? exception = failure switch
        {
            "none" => null,
            "IOException" => new IOException("The open failed.", result),
            "UnauthorizedAccessException" => new UnauthorizedAccessException("The open failed."),
            "SecurityException" => new System.Security.SecurityException("The open failed."),
            "FileNotFoundException" => new FileNotFoundException("The open failed."),
            "DirectoryNotFoundException" => new DirectoryNotFoundException("The open failed."),
            _ => throw new ArgumentOutOfRangeException(nameof(failure), failure, "A failure the test does not make."),
        };

        Assert.Equal(reached, OwnedFolder.FileReached(exception));
    }
}

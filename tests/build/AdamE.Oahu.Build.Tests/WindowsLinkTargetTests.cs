using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// Each row of the table of shapes a Windows link's stored target can have, read as Windows follows it, on every system:
/// the strings are read as Windows paths whatever the system the test runs on (reviews raf:b68944fe63, raf:8ae0b7c1a2,
/// raf:8297a174d4).
/// </summary>
public sealed class WindowsLinkTargetTests
{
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
    [InlineData(@"C:\p", @"\\server", "none")]
    [InlineData(@"C:\p", @"Volume{0}\a", @"C:\ p\Volume{0}\a")]
    public void A_target_is_followed_from_the_root_its_shape_gives(string folder, string target, string expected)
    {
        var follow = OwnedFolder.FollowOnWindows(folder, target);

        Assert.Equal(expected, follow is { } found ? $"{found.Root} {string.Join('\\', found.Parts)}" : "none");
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
    [InlineData(@"\\.\C:\a", "Other")]
    [InlineData("//?/C:/a", "Other")]
    [InlineData(@"\\?", "Other")]
    public void Each_path_has_one_shape(string path, string kind) =>
        Assert.Equal(kind, OwnedFolder.WindowsShape(path).Kind.ToString());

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
            catch (IOException) when (share)
            {
                Assert.Skip("This system does not let the test reach its drive's administrative share.");
            }

            Assert.True(File.Exists(Path.Combine(directory.FullName, "Out", "probe")));
            Assert.Equal(expected, OwnedFolder.Resolve(Path.Combine(alias, "Gen")), ignoreCase: true);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}

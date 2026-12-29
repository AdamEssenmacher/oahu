using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AdamE.Oahu.Cli;

internal sealed record PreviewAsset(string Id, string Title, string Contract, string Source, string Host,
    string Platform, string Framework, string Appearance, string Screenshot, int Width, int Height, double Scale);

internal sealed record PreviewBatch(int SchemaVersion, bool Complete, List<PreviewAsset> Renders)
{
    public const string FileName = "previews.json";

    // Keep user input out of path segments. Include original casing and the project path in the
    // suffix so same-named projects and IDs that normalize to the same filename remain distinct.
    public static string Stem(Fixture fixture, string appearance, string project)
    {
        var root = Directory.Exists(project) ? project : Path.GetDirectoryName(project)!;
        var relative = Path.GetRelativePath(root, fixture.Project).Replace(Path.DirectorySeparatorChar, '/');
        var key = $"{relative}\0{fixture.Framework}\0{fixture.Platform}\0{fixture.Id}";
        var suffix = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        var id = Regex.Replace(fixture.Id, @"[^a-zA-Z0-9_.-]", "_");
        return $"{fixture.Platform}-{id[..Math.Min(id.Length, 80)]}-{appearance}-{suffix}";
    }

    public void Save(string directory, Report report)
    {
        string path = Path.GetFullPath(Path.Combine(directory, FileName));
        var json = JsonSerializer.SerializeToUtf8Bytes(this, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        WriteFile(path, json);
        report.Show("manifest", path);
    }

    public static (int Width, int Height) ReadDimensions(ReadOnlySpan<byte> png)
    {
        if (png.Length < 45 || !png[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !png[12..16].SequenceEqual("IHDR"u8) || !png[^8..^4].SequenceEqual("IEND"u8))
            throw new InvalidDataException("Missing or incomplete preview PNG.");
        return (BinaryPrimitives.ReadInt32BigEndian(png[16..]), BinaryPrimitives.ReadInt32BigEndian(png[20..]));
    }

    public static void WriteFile(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(staging, bytes);
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}

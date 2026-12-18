#:property PublishAot=false

using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

// Read metadata only. Never load or execute an assembly from the feed.
using var symbols = ZipFile.OpenRead(args[0]);
using var package = ZipFile.OpenRead(Path.ChangeExtension(args[0], ".nupkg"));
var name = args[1];
using var pdb = ReadEntry(symbols, name);
using var dll = ReadEntry(package, Path.ChangeExtension(name, ".dll"));
using var provider = MetadataReaderProvider.FromPortablePdbStream(pdb);
using var pe = new PEReader(dll);
var reader = provider.GetMetadataReader();
var id = new BlobContentId(reader.DebugMetadataHeader!.Id);
var entry = pe.ReadDebugDirectory().Single(item => item.IsPortableCodeView);
var codeView = pe.ReadCodeViewDebugDirectoryData(entry);
if (codeView.Guid != id.Guid || entry.Stamp != id.Stamp || codeView.Age != 1 ||
    reader.MethodDebugInformation.Count != pe.GetMetadataReader().MethodDefinitions.Count)
{
    throw new InvalidDataException($"Portable PDB does not match the assembly for {name}");
}

static MemoryStream ReadEntry(ZipArchive archive, string name)
{
    using var stream = (archive.GetEntry(name) ?? throw new InvalidDataException($"Missing {name}")).Open();
    var result = new MemoryStream();
    stream.CopyTo(result);
    result.Position = 0;
    return result;
}

#:project ../../../src/build/AdamE.Oahu.Build/AdamE.Oahu.Build.csproj

using AdamE.Oahu.Build;

// The Kotlin half of the fixture. The Swift half is the Swift emitter's own output, which the build tool's test
// SwiftStemLimitFixture writes, as tests/conformance/native-device-names/README.md says.
if (args.Length != 2 || args[0] != "kotlin")
{
    Console.Error.WriteLine("Usage: Generate.cs kotlin <output-directory>");
    return 1;
}

string outputDirectory = args[1];
Directory.CreateDirectory(outputDirectory);
if (Directory.EnumerateFileSystemEntries(outputDirectory).Any())
{
    Console.Error.WriteLine($"Output directory must be empty: {outputDirectory}");
    return 1;
}

var writer = new NativeSourceWriter(outputDirectory);

string[] reservedNames =
[
    "Aux", "Con", "Nul", "Prn",
    "Com1", "Com2", "Com3", "Com4", "Com5", "Com6", "Com7", "Com8", "Com9",
    "Lpt0", "Lpt1", "Lpt2", "Lpt3", "Lpt4", "Lpt5", "Lpt6", "Lpt7", "Lpt8", "Lpt9",
];

List<string> consumer = ["package devicecheck", "", "fun main() {"];

string longestName = new('A', 200);
string[] typeNames = [.. reservedNames, longestName];
foreach (string name in typeNames)
{
    writer.WriteKotlin(name, $"package devicecheck\n\ndata class {name}(val value: Int)\n");
    consumer.Add($"    check({name}(42).value == 42)");
}

var actualFileNames = Directory.EnumerateFiles(outputDirectory)
    .Select(Path.GetFileName)
    .ToHashSet(StringComparer.Ordinal);
foreach (string expectedFileName in reservedNames.Select(name => name + "_.kt").Append(longestName + ".kt"))
{
    if (!actualFileNames.Contains(expectedFileName))
    {
        throw new InvalidOperationException($"Expected the source writer to produce {expectedFileName}.");
    }
}

consumer.Add($"    println(\"Loaded {typeNames.Length} types\")");
consumer.Add("}");

string consumerPath = Path.Combine(outputDirectory, "Probe.kt");
using var output = new StreamWriter(File.Open(consumerPath, FileMode.CreateNew, FileAccess.Write, FileShare.None));
foreach (string line in consumer)
    output.WriteLine(line);
return 0;

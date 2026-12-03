#:project ../../../src/build/AdamE.Oahu.Build/AdamE.Oahu.Build.csproj

using AdamE.Oahu.Build;

if (args.Length != 2 || args[0] is not ("swift" or "kotlin"))
{
    Console.Error.WriteLine("Usage: Generate.cs <swift|kotlin> <output-directory>");
    return 1;
}

bool swift = args[0] == "swift";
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

List<string> consumer = [];
if (!swift)
{
    consumer.Add("package devicecheck");
    consumer.Add("");
    consumer.Add("fun main() {");
}

string longestName = new('A', 200);
string[] typeNames = [.. reservedNames, longestName];
foreach (string name in typeNames)
{
    if (swift)
    {
        writer.WriteSwift(name, $"struct {name} {{ let value: Int }}\n");
        consumer.Add($"precondition({name}(value: 42).value == 42)");
    }
    else
    {
        writer.WriteKotlin(name, $"package devicecheck\n\ndata class {name}(val value: Int)\n");
        consumer.Add($"    check({name}(42).value == 42)");
    }
}

var actualFileNames = Directory.EnumerateFiles(outputDirectory)
    .Select(Path.GetFileName)
    .ToHashSet(StringComparer.Ordinal);
string extension = swift ? ".swift" : ".kt";
foreach (string expectedFileName in reservedNames.Select(name => name + "_" + extension).Append(longestName + extension))
{
    if (!actualFileNames.Contains(expectedFileName))
    {
        throw new InvalidOperationException($"Expected the source writer to produce {expectedFileName}.");
    }
}

if (swift)
{
    consumer.Add($"print(\"Loaded {typeNames.Length} types\")");
}
else
{
    consumer.Add($"    println(\"Loaded {typeNames.Length} types\")");
    consumer.Add("}");
}

string consumerPath = Path.Combine(outputDirectory, swift ? "main.swift" : "Probe.kt");
using var output = new StreamWriter(File.Open(consumerPath, FileMode.CreateNew, FileAccess.Write, FileShare.None));
foreach (string line in consumer)
    output.WriteLine(line);
return 0;

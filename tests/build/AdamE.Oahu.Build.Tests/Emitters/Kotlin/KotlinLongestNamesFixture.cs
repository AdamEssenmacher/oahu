using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Build.Emitters.Kotlin;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Build.Tests.Emitters.Kotlin;

/// <summary>
/// The Kotlin emitter's output at the longest names it accepts, as <c>docs/contracts.md#names</c> sets them: a record
/// and an enum whose source file stems are the 200 characters the core allows, whose codecs' class files are the longest
/// a type has; a union of a 200-character name with a case whose class file, the union's name, <c>$</c>, the case's and
/// <c>.class</c>, is the 255 characters a build can write (<c>OAHU400</c>); a union of a one-letter name with the
/// longest case it may have; and a model whose screen provider's source file stem is 200 characters, with a holder of
/// each stream kind. The test checks the names the emitter plans, and that one more character is refused on each. With
/// <c>OAHU_KOTLIN_LONGEST_NAMES_OUT</c> set to a folder that is empty or does not exist, it also writes there, under
/// <c>kotlin</c>, the files of the run's package, which the Gradle module <c>src/android/oahu-emitter-longest</c>
/// compiles to loose class files and loads, and <c>class-files.txt</c>, the class files the emitter predicts for them.
/// The files are never checked in: a path that long does not check out on Windows without <c>core.longpaths</c>.
/// </summary>
public sealed class KotlinLongestNamesFixture
{
    private const string OutVariable = "OAHU_KOTLIN_LONGEST_NAMES_OUT";

    private const string Package = "conformance.longest";

    private const int Stem = NativeSourceWriter.MaxFileStemLength;

    // A union's name and its case's together, without the 7 characters of $ and .class: the class file U$C.class has 255.
    private const int UnionAndCase = KotlinClassFiles.MaxNameLength - 7;

    // A model's provider's source file is the model's name and ScreenProvider, the longest file a model has.
    private static readonly int Model = Stem - KotlinScreenProvider.ClassName("").Length;

    // The names at their limits, which the Gradle module's test spells out.
    private static readonly string Record = Padded("LongestRecord", 'r', Stem);

    private static readonly string Enum = Padded("LongestEnum", 'e', Stem);

    private static readonly string Union = Padded("LongestUnion", 'u', Stem);

    private static readonly string UnionCase = Padded("LongestUnionCase", 'c', UnionAndCase - Stem);

    private const string Short = "L";

    private static readonly string ShortCase = Padded("LongestCase", 'c', UnionAndCase - Short.Length);

    private static readonly string ModelName = Padded("LongestModel", 'm', Model);

    [Fact]
    public void Each_name_at_its_limit_is_generated_and_each_class_file_name_fits()
    {
        var (emitted, set) = Emit(Record, Enum, Union, UnionCase, ShortCase, ModelName);

        Assert.Empty(emitted.Diagnostics);
        var stems = emitted.Files.Select(file => file.Path.FileStem).ToList();
        Assert.Equal(new[] { Record, Enum, Union, ModelName + "ScreenProvider" }.Order(StringComparer.Ordinal), stems.Where(stem => stem.Length == Stem).Order(StringComparer.Ordinal));
        Assert.Contains(Short, stems);
        Assert.Contains(ModelName, stems);

        // Each kind's longest class file: a type's codec, a union case's at the limit, a model's holders.
        var classes = ClassFiles(set);
        Assert.Equal(KotlinClassFiles.MaxNameLength, classes.Max(name => name.Length));
        Assert.Equal(
            new[] { $"{Short}${ShortCase}.class", $"{Union}${UnionCase}.class" },
            classes.Where(name => name.Length == KotlinClassFiles.MaxNameLength).Order(StringComparer.Ordinal));
        Assert.Contains($"{Record}Codec.class", classes);
        Assert.Contains($"{Enum}Codec.class", classes);
        Assert.Equal(
            new[] { $"{ModelName}$Companion.class", $"{ModelName}$_Editable.class" },
            classes.Where(name => name.StartsWith(ModelName, StringComparison.Ordinal) && name.Length == ModelName.Length + "$_Editable.class".Length).Order(StringComparer.Ordinal));
        Assert.Contains($"{ModelName}$_Rows.class", classes);
        Assert.Contains($"{ModelName}$_Value.class", classes);

        // The catalog's constants, as the emitter counts them, are at least the 6,056 its class was measured to have.
        var model = Assert.Single(set.Contracts).Stamp.Model;
        Assert.Equal(6586, KotlinCatalog.Constants(model, [.. Previews(set).Select(preview => (preview, preview.Name))]));

        if (Environment.GetEnvironmentVariable(OutVariable) is not { Length: > 0 } folder)
            return;
        Write(folder, emitted, classes);
    }

    // One character more than each limit, on that name alone, is refused as one diagnostic: the core's OAHU232 for a
    // source file's stem, and OAHU400 for a union case's class file. A union of a 200-character name with a case one
    // character too long is A_case_whose_class_file_name_is_too_long_is_reported's, and a union one character too long
    // A_type_whose_source_file_name_is_too_long_is_not_also_a_class_file_name_too_long's, of KotlinEmitterTests.
    [Theory]
    [InlineData("record", "OAHU232")]
    [InlineData("enum", "OAHU232")]
    [InlineData("case", "OAHU400")]
    [InlineData("model", "OAHU232")]
    public void One_character_more_is_refused(string longer, string id)
    {
        var (emitted, _) = Emit(
            longer == "record" ? Record + "r" : Record,
            longer == "enum" ? Enum + "e" : Enum,
            Union,
            UnionCase,
            longer == "case" ? ShortCase + "c" : ShortCase,
            longer == "model" ? ModelName + "m" : ModelName);

        var diagnostic = Assert.Single(emitted.Diagnostics);
        Assert.Equal(id, diagnostic.Id);
        var expected = longer switch
        {
            "record" => $"type {Record}r: the source file {Record}r.kt has a stem of 201 characters, and the limit is 200.",
            "enum" => $"type {Enum}e: the source file {Enum}e.kt has a stem of 201 characters, and the limit is 200.",
            "case" => $"type {Short}, {ShortCase}c: the class file {Short}${ShortCase}c.class has a name of 256 characters",
            _ => $"contract Conformance.I{ModelName}m: the source file {ModelName}mScreenProvider.kt has a stem of 201 characters, and the limit is 200.",
        };
        Assert.Contains(expected, diagnostic.Message, StringComparison.Ordinal);
    }

    // A folder that holds anything is refused before a file is written, so that the fixture never mixes its files with
    // another's or replaces one.
    [Fact]
    public void A_folder_that_is_not_empty_is_refused_and_keeps_what_it_holds()
    {
        var folder = Directory.CreateTempSubdirectory("oahu-longest-names-").FullName;
        try
        {
            var kept = Path.Combine(folder, "Keep.txt");
            File.WriteAllText(kept, "Keep this\n");
            var (emitted, set) = Emit(Record, Enum, Union, UnionCase, ShortCase, ModelName);

            var refused = Assert.Throws<InvalidOperationException>(() => Write(folder, emitted, ClassFiles(set)));

            Assert.Equal($"{folder} must be empty or not exist.", refused.Message);
            Assert.Equal([kept], Directory.GetFileSystemEntries(folder));
            Assert.Equal("Keep this\n", File.ReadAllText(kept));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // A contract with a state of each type and a stream of each kind, so that its model has every holder, and a Task
    // method, whose suspend form adds no class file.
    private static (Emitted Emitted, ContractSet Set) Emit(string record, string @enum, string union, string unionCase, string shortCase, string model)
    {
        var signature = string.Join(
            "\n",
            $"oahu 3 contract {model}",
            $"stream 0 state OfRecord: {record}",
            $"stream 1 state OfEnum: {@enum}",
            $"stream 2 state OfUnion: {union}",
            $"stream 3 state OfShort: {Short}",
            "stream 4 editable Title: string",
            "stream 5 list Rows: Row",
            "stream 6 events Pinged: int",
            "member 0 edit Title: stream 4",
            "member 1 method Ping(times: int) task",
            $"type {record} = record {{Value: int}}",
            $"type {@enum} = enum {{First, Second}}",
            $"type {union} = union {{{unionCase} {{Value: int}}, Other {{}}}}",
            $"type {Short} = union {{{shortCase} {{Value: int}}}}",
            "type Row = keyed record {Key: string, Value: int}");
        var set = EmitContextTests.Set(($"Conformance.I{model}", signature));
        return (
            EmitContext.Run(
                new KotlinEmitter(), set, new Dictionary<string, string> { [KotlinEmitter.PackageOption] = Package }, TestContext.Current.CancellationToken,
                Previews(set)),
            set);
    }

    /// <summary>The number of the model's previews, whose catalog the module builds each of: the most a test makes.</summary>
    internal const int PreviewCount = 300;

    // The model's previews, PreviewNNN of the ID longest-NNN and the title "Preview N", each of values of its own number
    // N: the record, the union's case and the short union's case of N, the enum's entry N % 2, the title "Preview N" and
    // one row, of the key "a" and the value N; so that each preview's base64 is a constant of its own, as an app's are.
    private static CapturedPreview[] Previews(ContractSet set) =>
    [
        .. Enumerable.Range(0, PreviewCount).Select(number =>
        {
            var name = $"Preview{number:000}";
            return new CapturedPreview(
                $"longest-{number:000}", $"Preview {number}", name, $"Conformance.LongestPreviews.{name}", set.Contracts[0],
                new EquatableArray<CapturedStream>(
                [
                    Captured(0, writer => Nested(writer, () => writer.WriteInt(number))),
                    Captured(1, writer => writer.WriteIndex(number % 2, 2)),
                    Captured(2, writer => Nested(writer, () =>
                    {
                        writer.WriteIndex(0, 2);
                        writer.WriteInt(number);
                    })),
                    Captured(3, writer => Nested(writer, () =>
                    {
                        writer.WriteIndex(0, 1);
                        writer.WriteInt(number);
                    })),
                    Captured(4, writer => writer.WriteString($"Preview {number}")),
                    Captured(5, writer => writer.WriteBatch<Keyed>(
                        [new ListOp<Keyed>.Clear(), new ListOp<Keyed>.Insert(0, new Keyed("a", number))],
                        (each, row) => Nested(each, () =>
                        {
                            each.WriteString(row.Key);
                            each.WriteInt(row.Value);
                        }))),
                ]),
                "/longest/previews.json");
        }),
    ];

    private sealed record Keyed(string Key, int Value) : IOahuKeyed;

    private static CapturedStream Captured(int number, Action<OahuWriter> write) =>
        new(number, new EquatableArray<byte>([.. new OahuWriter().WriteMessage(write, (writer, each) => each(writer))]));

    private static void Nested(OahuWriter writer, Action fields)
    {
        writer.EnterNested();
        fields();
        writer.ExitNested();
    }

    // The class files of the run's package, as the emitter predicts them, which the module compiles; not the screen
    // provider's, which needs Android and Compose, and whose longest, NScreenProvider$createScreen$2.class, has 221
    // characters for this model.
    private static List<string> ClassFiles(ContractSet set)
    {
        var model = Assert.Single(set.Contracts).Stamp.Model;
        return [.. model.Types.SelectMany(KotlinClassFiles.Of).Select(each => each.Name).Concat(KotlinClassFiles.Of(model)).Concat(KotlinClassFiles.OfCatalog(model)).Order(StringComparer.Ordinal)];
    }

    private static void Write(string folder, Emitted emitted, List<string> classes)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new InvalidOperationException($"{folder} must be empty or not exist.");
        var sources = Path.Combine(folder, "kotlin");
        foreach (var file in emitted.Files.Where(file => !IsProvider(file)).Concat(emitted.PreviewFiles))
        {
            var path = Path.Combine(sources, Path.Combine(file.Path.Relative.Split('/')));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Text);
        }

        File.WriteAllText(Path.Combine(folder, "class-files.txt"), string.Concat(classes.Select(name => $"{Package.Replace('.', '/')}/{name}\n")));
    }

    private static bool IsProvider(OutputFile file) =>
        file.Path.Relative.StartsWith(KotlinScreenProvider.Package.Replace('.', '/') + "/", StringComparison.Ordinal);

    // A readable name padded to a length.
    private static string Padded(string name, char pad, int length) => name + new string(pad, length - name.Length);
}

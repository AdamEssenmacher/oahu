using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AdamE.Oahu.Build.Emitters.Kotlin;
using Xunit;

namespace AdamE.Oahu.Build.Tests.Emitters.Kotlin;

/// <summary>
/// The Kotlin sources that the JVM conformance module <c>src/android/oahu-emitter-vectors</c> compiles and tests, each
/// the emitter's output for one contract, kept in an owned folder of the repository: <c>src/oahu/kotlin</c>, the value
/// types and codecs of one contract that uses every record, union and enum of
/// <c>tests/conformance/wire-format/vectors.json</c>, which the module runs that file's vectors through; and
/// <c>src/oahu-names/kotlin</c>, the types of a contract whose names hide what generated code refers to, which the
/// module's own code names by their full names. This test checks that each folder is what the emitter writes now. Run
/// it with <c>OAHU_WRITE_KOTLIN_VECTORS=1</c> to write the folders instead, then review the change.
/// </summary>
public sealed class KotlinConformanceSourcesTests
{
    private const string WriteVariable = "OAHU_WRITE_KOTLIN_VECTORS";

    /// <summary>
    /// Names Kotlin takes only as the emitter writes them. Types named as what generated code refers to: Kotlin's
    /// <c>String</c>, <c>List</c>, <c>Unit</c>, <c>Any</c> and <c>Nothing</c>, the runtime's <c>OahuReader</c> and
    /// <c>OahuGeneratedApi</c> and <c>OahuBytes</c>, <c>java.time.Duration</c>, <c>Instant</c>, <c>LocalDate</c> and
    /// <c>LocalTime</c>, <c>JvmField</c>. Fields named for hard
    /// keywords, for packages and for a data class's own members. A union with a case named as a record another case
    /// holds; a row's union with a case named <c>Companion</c>. An enum whose entries are every Kotlin keyword, of
    /// <see cref="KotlinEmitterTests.Keywords"/>, and a record with a field of each; an enum whose entries are the enum's
    /// own functions, <c>Companion</c> and the enum's name.
    /// </summary>
    internal static readonly string Names = """
        oahu 4 contract Names
        stream 0 state Text: String
        stream 1 state Outcome: Results
        stream 2 state Boxes: Box
        stream 3 state Kinds: OahuReader
        stream 4 state Times: Instant
        stream 5 state Modes: Mode
        stream 6 state Wording: Words
        stream 7 state Units: Unit
        stream 8 state Words: Keyword
        stream 9 state Spellings: Keywords
        stream 10 state Days: LocalDate
        stream 11 state Blobs: OahuBytes
        type String = record {Value: string, In: int, Fun: list<string>, When: list<String>?}
        type Results = union {Destination {Where: Destination, Kotlin: string}, Error {Message: string, Java: Duration?}}
        type Destination = record {Folder: string, Com: List}
        type List = record {Items: list<int>}
        type Duration = enum {Short, Long}
        type Box = keyed union {Companion {Key: string, Size: int, Is: bool}, Empty {Key: string}}
        type OahuReader = enum {Some, Other}
        type Instant = record {At: instant, Took: duration, Mark: JvmField, Api: OahuGeneratedApi}
        type JvmField = record {Object: color}
        type OahuGeneratedApi = union {Val {Var: double}}
        type Mode = enum {values, valueOf, compareTo, Companion, Mode}
        type Words = record {Copy: int, Component1: int, HashCode: int, ToString: int, Equals: int, Class: int, This: string, Super: bool}
        type Unit = record {Any: Any, Nothing: Nothing?}
        type Any = enum {One}
        type Nothing = record {}
        """ + "\n" +
        $"type Keyword = enum {{{string.Join(", ", KotlinEmitterTests.Keywords)}}}\n" +
        $"type Keywords = record {{{string.Join(", ", KotlinEmitterTests.Keywords.Select(word => $"{char.ToUpperInvariant(word[0])}{word[1..]}: int"))}}}\n" +
        "type LocalDate = record {On: day, At: time, Clock: LocalTime?}\n" +
        "type LocalTime = enum {Early, Late}\n" +
        "type OahuBytes = record {Content: bytes, Maybe: bytes?, Parts: list<bytes>}";

    /// <summary>
    /// The widest data classes the JVM loads: a record, and a union's case, of 124 non-null <c>long</c> fields and an
    /// <c>int</c>, whose <c>copy$default</c> takes 255 parameter slots, the most a method may have.
    /// </summary>
    internal static readonly string Limits =
        "oahu 4 contract Limits\nstream 0 state Widest: Widest\nstream 1 state Cases: Wide\n" +
        $"type Widest = record {{{Widest}}}\n" +
        $"type Wide = union {{Widest {{{Widest}}}, Narrow {{}}}}";

    /// <summary>
    /// A model with a member of each kind, named to hide what its file refers to: a hard keyword for a state, an
    /// editable, events, a keyed list and a method's parameter; an editable whose JVM getter is its own name, isOpen;
    /// a stream named as the constructor's port; streams and methods named as what the model and its nested holders call,
    /// openSubscription, call, close, subscribeEvents, Compose's mutableStateOf and Kotlin's checkNotNull; and types named as Flow, MutableState, KProperty,
    /// OahuConnection, OahuPort, T, the holders' type parameter, and Preview and Companion, the model's nested classes.
    /// Its preview's functions are named as what they call on the preview port: setState, setList, onEdit, onMethod and
    /// emitPublish, beside publish. Every value kind a stream or a method carries is
    /// here: unit, nullable, a list, a duration, a keyed union's rows, beside Names' Box, the same type.
    /// Return, Call, SubscribeEvents and CallAwaited return a Task, so each has a suspend form, awaitX, of no value, of a
    /// value, of a list and of a record; CallAwaited is named as what each suspend form calls on the connection.
    /// </summary>
    internal static readonly string Members = """
        oahu 4 contract Members
        stream 0 state Fun: Flow
        stream 1 editable Is: string
        stream 2 editable IsOpen: bool
        stream 3 events Object: MutableState
        stream 4 events Pinged: unit
        stream 5 list In: Box
        stream 6 state Port: T?
        stream 7 state OpenSubscription: list<OahuConnection>
        stream 8 editable Lasts: duration?
        stream 9 state Preview: Preview
        stream 10 list List: Box
        stream 11 state State: Companion?
        stream 12 events Publish: Companion?
        member 0 method Return() task
        member 1 edit Is: stream 1
        member 2 edit IsOpen: stream 2
        member 3 method Call(when: KProperty) task
        member 4 edit Lasts: stream 8
        member 5 method Close(port: OahuPort?)
        member 6 method SubscribeEvents(value: list<duration?>) task
        member 7 method MutableStateOf(value: int)
        member 8 method CheckNotNull(value: string?)
        member 9 method Edit(value: string)
        member 10 method Method()
        member 11 method CallAwaited(value: Flow) task
        type Flow = record {Value: int}
        type MutableState = enum {Set, Unset}
        type Box = keyed union {Companion {Key: string, Size: int, Is: bool}, Empty {Key: string}}
        type T = record {Connection: string}
        type OahuConnection = record {Reader: int}
        type Preview = record {Configure: int}
        type Companion = enum {Only}
        type KProperty = union {Some {}, None {}}
        type OahuPort = enum {Here}
        """;

    private static string Widest => string.Join(", ", Enumerable.Range(0, 124).Select(index => string.Create(CultureInfo.InvariantCulture, $"L{index}: long")).Append("Last: int"));

    /// <summary>
    /// Two models named as the nested classes of a model, whose own names those classes hide inside them: the preview
    /// factory of each still builds and returns the model.
    /// </summary>
    internal static readonly string Preview = "oahu 4 contract Preview\nstream 0 state Shown: Shown\ntype Shown = record {Size: int}";

    internal static readonly string Companion = "oahu 4 contract Companion\nstream 0 editable Title: string\nmember 0 edit Title: stream 0";

    /// <summary>
    /// The contract of the recorded sessions in <c>tests/conformance/sessions</c>, as each session file gives its
    /// signature; every file must give the same one. The module's session player plays each file through its model.
    /// </summary>
    internal static string Sessions()
    {
        var signatures = Directory.GetFiles(Path.Combine(Root, "tests", "conformance", "sessions"), "*.json")
            .Select(path => string.Join("\n", JsonNode.Parse(File.ReadAllText(path))!["signature"]!.AsArray().Select(line => (string)line!)))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return Assert.Single(signatures);
    }

    /// <summary>
    /// A model named as the runtime's class every model holds, whose file imports that class under an alias; with a
    /// state named as its preview function's parameter, value, and a method named, and taking a value named, as its
    /// preview handler's parameter, handler.
    /// </summary>
    internal static readonly string Connection = "oahu 4 contract OahuConnection\nstream 0 state Value: int\nmember 0 method Handler(handler: int)";

    /// <summary>
    /// Two contracts whose screen providers the Compose module compiles and runs against its test screens: Welcome, and
    /// Context, named as the Android type a provider refers to, which its provider imports under an alias.
    /// </summary>
    internal static readonly string Welcome = "oahu 4 contract Welcome\nstream 0 state Greeting: string\nmember 0 method Wave()";

    internal static readonly string Context = "oahu 4 contract Context\nstream 0 state Shown: int";

    /// <summary>
    /// The contract of the examples in docs/contracts.md's Awaiting a call and Cancelling an awaited call, whose
    /// Kotlin the Compose module's tests compile against its generated model.
    /// </summary>
    internal static readonly string Editor =
        "oahu 4 contract Editor\nstream 0 state Status: SaveStatus\nmember 0 method Save() task\nmember 1 method Load() task\n" +
        "type SaveStatus = enum {Editing, Saving, Saved, Refused}";

    public static TheoryData<string> Folders => new() { "oahu", "oahu-catalog", "oahu-catalog-previews", "oahu-names", "oahu-nested", "oahu-screens", "oahu-sessions" };

    // The JVM module compiles each folder but the Compose module's, which holds screen providers. A provider needs
    // Android and Compose, so the JVM module's folders hold what the emitter writes in the run's package alone.
    private static (string Folder, bool Providers) FolderOf(string root) => root == "oahu-screens"
        ? (Path.Combine(Root, "src", "android", "oahu-compose", "src", root, "kotlin"), true)
        : (Path.Combine(Root, "src", "android", "oahu-emitter-vectors", "src", root, "kotlin"), false);

    [Theory]
    [MemberData(nameof(Folders))]
    public void The_conformance_module_s_generated_folder_is_what_the_emitter_writes(string root)
    {
        // The catalog's previews folder holds the preview files of the catalog's run, under the name it is owned by.
        var previewsFolder = root.EndsWith("-previews", StringComparison.Ordinal);
        var (set, package) = SetOf(previewsFolder ? root[..^"-previews".Length] : root);
        var emitted = EmitContext.Run(
            new KotlinEmitter(), set, new Dictionary<string, string> { [KotlinEmitter.PackageOption] = package }, TestContext.Current.CancellationToken,
            root.StartsWith("oahu-catalog", StringComparison.Ordinal) ? CatalogConformance.Previews(set) : []);
        Assert.Empty(emitted.Diagnostics);

        var (folder, providers) = FolderOf(root);
        var files = (previewsFolder ? emitted.PreviewFiles : emitted.Files)
            .Where(file => providers || !file.Path.Relative.StartsWith("com/adamessenmacher/oahu/screens/", StringComparison.Ordinal))
            .ToList();
        var owner = previewsFolder ? NativePipeline.PreviewsName(emitted.Language) : emitted.Language;
        if (Environment.GetEnvironmentVariable(WriteVariable) == "1")
        {
            var written = OwnedFolder.Write(folder, owner, files, [], TestContext.Current.CancellationToken);
            Assert.Empty(written.Diagnostics);
            return;
        }

        var result = OwnedFolder.Check(folder, owner, files, [], TestContext.Current.CancellationToken);
        Assert.True(
            result.IsCurrent,
            $"The folder {folder} is not what the Kotlin emitter writes. Run the tests with {WriteVariable}=1 to write it, " +
            $"then review the change. {string.Join("; ", result.Changes.Select(change => $"{change.Kind} {change.Path}").Concat(result.Diagnostics.Select(diagnostic => diagnostic.ToString())))}");
    }

    private static (ContractSet Set, string Package) SetOf(string root) => root switch
    {
        "oahu" => (Set(), "conformance.values"),
        "oahu-catalog" => (EmitContextTests.Set((CatalogConformance.FullName, CatalogConformance.Signature)), "conformance.catalog"),
        "oahu-names" => (EmitContextTests.Set(("Conformance.INames", Names), ("Conformance.ILimits", Limits), ("Conformance.IMembers", Members)), "conformance.names"),
        "oahu-nested" => (EmitContextTests.Set(("Conformance.IPreview", Preview), ("Conformance.ICompanion", Companion), ("Conformance.IOahuConnection", Connection)), "conformance.nested"),
        "oahu-sessions" => (EmitContextTests.Set(("Sessions.ISessionViewModel", Sessions())), "conformance.sessions"),
        _ => (EmitContextTests.Set(("Conformance.IWelcome", Welcome), ("Conformance.IContext", Context), ("Conformance.IEditor", Editor)), "conformance.screens"),
    };

    // The class files each conformance module's build writes for its generated folders, as KotlinClassFiles predicts
    // them, one per line; the module's ClassFilesTest lists what its build wrote and compares, so the prediction
    // cannot drift. The Compose module's folder holds screen providers, which only it compiles.
    [Theory]
    [InlineData("oahu-emitter-vectors")]
    [InlineData("oahu-compose")]
    public void A_conformance_module_s_class_files_are_what_the_emitter_predicts(string module)
    {
        var lines = new SortedSet<string>(StringComparer.Ordinal);
        var roots = module == "oahu-compose" ? new[] { "oahu-screens" } : ["oahu", "oahu-catalog", "oahu-names", "oahu-nested", "oahu-sessions"];
        foreach (var root in roots)
        {
            var (set, package) = SetOf(root);
            var folder = package.Replace('.', '/');
            foreach (var type in set.Contracts.SelectMany(contract => contract.Stamp.Model.Types).DistinctBy(type => type.Name))
                lines.UnionWith(KotlinClassFiles.Of(type).Select(each => $"{folder}/{each.Name}"));
            foreach (var contract in set.Contracts)
            {
                lines.UnionWith(KotlinClassFiles.Of(contract.Stamp.Model).Select(name => $"{folder}/{name}"));
                if (root == "oahu-catalog")
                    lines.UnionWith(KotlinClassFiles.OfCatalog(contract.Stamp.Model).Select(name => $"{folder}/{name}"));
                if (module == "oahu-compose")
                    lines.UnionWith(KotlinClassFiles.OfProvider(contract.Stamp.Model).Select(name => $"{KotlinScreenProvider.Package.Replace('.', '/')}/{name}"));
            }
        }

        var text = string.Concat(lines.Select(line => line + "\n"));
        var path = Path.Combine(Root, "src", "android", module, "src", "test", "resources", "class-files.txt");
        if (Environment.GetEnvironmentVariable(WriteVariable) == "1")
        {
            File.WriteAllText(path, text);
            return;
        }

        Assert.True(
            File.Exists(path) && File.ReadAllText(path) == text,
            $"The file {path} is not the class files the emitter predicts. Run the tests with {WriteVariable}=1 to write it, then review the change.");
    }

    // Every checked-in generated file uses every name it imports: an import the file does not write elsewhere is one a
    // generated file asked for before it knew it would write it. A run that writes the folders skips it: it may read a
    // folder before another theory writes it again.
    [Theory]
    [MemberData(nameof(Folders))]
    public void No_checked_in_file_imports_a_name_it_does_not_use(string root)
    {
        Assert.SkipWhen(
            Environment.GetEnvironmentVariable(WriteVariable) == "1",
            $"{WriteVariable}=1 writes the folders, so this run does not check their imports. Run the tests again without it.");

        var folder = FolderOf(root).Folder;
        Assert.True(Directory.Exists(folder), $"The folder {folder} is missing. Run the tests with {WriteVariable}=1 to write it.");
        var files = Directory.GetFiles(folder, "*.kt", SearchOption.AllDirectories);

        Assert.NotEmpty(files);
        Assert.All(files, file => Assert.Empty(UnusedImports(File.ReadAllText(file)).Select(name => $"{Path.GetFileName(file)}: {name}")));
    }

    // Every name a checked-in generated file writes on its own, not after a dot, is one it declares, one it imports by
    // name or a name its package generates: so no declaration of the app's, in the run's package or the providers', and
    // no name of the Kotlin library's default imports, which a package's own declaration hides, is ever found in its
    // place. A name after a dot is resolved on what is before it, so it is out of reach of any of them.
    [Theory]
    [MemberData(nameof(Folders))]
    public void Every_name_a_checked_in_file_writes_alone_is_declared_imported_or_generated(string root)
    {
        Assert.SkipWhen(
            Environment.GetEnvironmentVariable(WriteVariable) == "1",
            $"{WriteVariable}=1 writes the folders, so this run does not check their names. Run the tests again without it.");

        var folder = FolderOf(root).Folder;
        var files = Directory.GetFiles(folder, "*.kt", SearchOption.AllDirectories);
        // A catalog's package is the one its model's folder generates too, which its debug source set compiles with it.
        var package = root.EndsWith("-previews", StringComparison.Ordinal) ? FolderOf(root[..^"-previews".Length]).Folder : folder;
        var packageFiles = files.Concat(package == folder ? [] : Directory.GetFiles(package, "*.kt", SearchOption.AllDirectories)).ToList();

        Assert.NotEmpty(files);
        Assert.All(files, file => Assert.Empty(
            UnresolvedNames(
                    File.ReadAllText(file),
                    PackageNames(packageFiles.Where(other => Path.GetRelativePath(other.StartsWith(folder, StringComparison.Ordinal) ? folder : package, Path.GetDirectoryName(other)!) ==
                        Path.GetRelativePath(folder, Path.GetDirectoryName(file)!))))
                .Select(name => $"{Path.GetFileName(file)}: {name}")));
    }

    /// <summary>The top-level names a package's generated files declare: each file's type or model, and a type's codec.</summary>
    internal static IReadOnlySet<string> PackageNames(IEnumerable<string> stems) =>
        stems.Select(Path.GetFileNameWithoutExtension).SelectMany(stem => new[] { stem!.TrimEnd('_'), stem.TrimEnd('_') + "Codec" }).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The names a generated Kotlin file writes alone, not after a dot, an at sign's annotation included, that it neither
    /// declares nor imports and its package does not generate, and that are no keyword: each would be found by Kotlin's
    /// scopes, where a declaration of the app's can stand first. Strings and comments are left out; so are a named
    /// argument, a label and a lambda's or a function's parameter, which the file declares.
    /// </summary>
    internal static IEnumerable<string> UnresolvedNames(string text, IReadOnlySet<string> package)
    {
        var lines = text.Split('\n');
        var known = new HashSet<string>(package, StringComparer.Ordinal);
        foreach (var line in lines.Where(line => line.StartsWith("import ", StringComparison.Ordinal)))
        {
            var parts = line.Split(' ');
            known.Add(parts.Length == 4 ? parts[3] : parts[1][(parts[1].LastIndexOf('.') + 1)..]);
        }

        var body = string.Join('\n', lines.Where(line => !line.StartsWith("import ", StringComparison.Ordinal) && !line.StartsWith("package ", StringComparison.Ordinal)));
        body = Regex.Replace(body, @"/\*.*?\*/", "", RegexOptions.Singleline);
        body = Regex.Replace(body, @"//[^\n]*", "");
        body = Regex.Replace(body, @"""(?:[^""\\]|\\.)*""", "\"\"");

        // What the file declares: classes, objects, functions, properties, parameters, lambda parameters, type parameters
        // and an enum's entries, one to a line, with or without arguments, which are strings.
        foreach (var pattern in new[]
        {
            @"\b(?:class|object|interface|fun|val|var)\s+(?:<[^>]*>\s*)?`?(\w+)`?",
            @"[(,]\s*(?:@\w+\s+)?(?:(?:public|private|internal|override|vararg)\s+)*(?:val\s+|var\s+)?`?(\w+)`?\s*:",
            @"[{,]\s*`?(\w+)`?\s*(?=,|->)",
            @"(?m)^\s+`?(\w+)`?,\s*$",
            @"(?m)^\s+`?(\w+)`?\(""""(?:, """")*\),\s*$",
        })
        {
            foreach (Match match in Regex.Matches(body, pattern))
                known.Add(match.Groups[1].Value);
        }

        // A type parameter where a class, an interface or a function declares it, each of its list; a type argument, as
        // the String of _Value<String>, is a use of a name and declares nothing.
        foreach (Match match in Regex.Matches(body, @"\b(?:(?:class|interface)\s+\w+\s*|fun\s*)<([^>]*)>"))
        {
            foreach (var parameter in match.Groups[1].Value.Split(','))
                known.Add(Regex.Match(parameter, @"^\s*(?:(?:in|out|reified)\s+)?(\w+)").Groups[1].Value);
        }

        return Regex.Matches(body, @"(?<![\w.`:])(?>`?([A-Za-z_]\w*)`?)(?!\s*=[^=])")
            .Select(match => match.Groups[1].Value)
            .Where(name => !known.Contains(name) && !KotlinNames.HardKeywords.Contains(name) && !KotlinNames.OtherKeywords.Contains(name) && name is not ("it" or "_" or "file"))
            .Distinct(StringComparer.Ordinal);
    }

    // A type argument is a use, not a declaration: a file whose import of a name it uses only as a type argument is
    // removed, as String in _Value<String>, has that name unresolved, while a class's or a function's type parameters
    // are its own.
    [Fact]
    public void A_name_used_only_as_a_type_argument_is_not_declared_by_it()
    {
        var path = Path.Combine(Root, "src", "android", "oahu-compose", "src", "oahu-screens", "kotlin", "conformance", "screens", "Welcome.kt");
        var text = File.ReadAllText(path);
        Assert.Contains("_Value<String>", text, StringComparison.Ordinal);

        Assert.Contains("String", UnresolvedNames(text.Replace("import kotlin.String\n", "", StringComparison.Ordinal), new HashSet<string>(StringComparer.Ordinal)));
        Assert.Empty(UnresolvedNames(
            "import kotlin.Any\nprivate class Box<T, in A : Any>(value: T) {\n    fun <R> map(read: (T) -> R, other: A): R = read(value)\n}\n",
            new HashSet<string>(StringComparer.Ordinal)));
    }

    /// <summary>The simple names or aliases a Kotlin file imports and writes nowhere else, as a whole word.</summary>
    internal static IEnumerable<string> UnusedImports(string text)
    {
        var lines = text.Split('\n');
        var body = string.Join('\n', lines.Where(line => !line.StartsWith("import ", StringComparison.Ordinal)));
        foreach (var line in lines.Where(line => line.StartsWith("import ", StringComparison.Ordinal)))
        {
            var parts = line.Split(' ');
            var name = parts.Length == 4 ? parts[3] : parts[1][(parts[1].LastIndexOf('.') + 1)..];
            if (!System.Text.RegularExpressions.Regex.IsMatch(body, $@"(?<![\w`]){System.Text.RegularExpressions.Regex.Escape(name)}(?![\w`])"))
                yield return name;
        }
    }

    // The contract plans a file for each type of the vector file and nothing else, so every type is one the suite runs.
    [Fact]
    public void The_contract_uses_every_type_of_the_vector_file()
    {
        var set = Set();
        var types = Assert.Single(set.Contracts).Stamp.Model.Types.Select(type => type.Name).Order(StringComparer.Ordinal);

        Assert.Equal(VectorTypes().Select(type => (string)type!["name"]!).Order(StringComparer.Ordinal), types);
    }

    /// <summary>
    /// One contract with a state of each type of the vector file, in the file's order, so that it reaches every type. A
    /// record whose fields include <c>Key: string</c>, and a union each of whose cases' do, is a row.
    /// </summary>
    internal static ContractSet Set() => EmitContextTests.Set(("Conformance.IWireValues", Signature()));

    /// <summary>The signature of <see cref="Set"/>'s one contract, which the Swift emitter's conformance sources use too.</summary>
    internal static string Signature()
    {
        var types = VectorTypes().ToDictionary(type => (string)type!["name"]!, type => type!.AsObject(), StringComparer.Ordinal);
        var text = new StringBuilder("oahu 4 contract WireValues");
        var stream = 0;
        foreach (var name in types.Keys)
            text.Append('\n').Append($"stream {Count(stream++)} state Of{name}: {name}");

        var reached = new List<string>();
        void Reach(string name)
        {
            if (reached.Contains(name))
                return;
            reached.Add(name);
            foreach (var field in Fields(types[name]))
            {
                foreach (var used in Named((string)field["type"]!, types))
                    Reach(used);
            }
        }

        foreach (var name in types.Keys)
            Reach(name);
        foreach (var name in reached)
            text.Append('\n').Append(Line(types[name]));
        return text.ToString();
    }

    private static string Line(JsonObject type)
    {
        static string FieldsOf(IEnumerable<JsonNode?> fields) =>
            "{" + string.Join(", ", fields.Select(field => $"{field!["name"]}: {field["type"]}")) + "}";
        static bool HasKey(JsonArray fields) => fields.Any(field => (string)field!["name"]! == "Key" && (string)field["type"]! == "string");

        var name = (string)type["name"]!;
        if (type["record"] is JsonArray record)
            return $"type {name} = {(HasKey(record) ? "keyed " : "")}record {FieldsOf(record)}";
        if (type["union"] is JsonArray union)
        {
            var keyed = union.All(@case => HasKey(@case!["fields"]!.AsArray()));
            return $"type {name} = {(keyed ? "keyed " : "")}union {{{string.Join(", ", union.Select(@case => $"{@case!["name"]} {FieldsOf(@case["fields"]!.AsArray())}"))}}}";
        }

        return $"type {name} = enum {{{string.Join(", ", type["enum"]!.AsArray().Select(member => (string)member!))}}}";
    }

    private static IEnumerable<JsonObject> Fields(JsonObject type) =>
        type["record"] is JsonArray record
            ? record.Select(field => field!.AsObject())
            : type["union"] is JsonArray union
                ? union.SelectMany(@case => @case!["fields"]!.AsArray().Select(field => field!.AsObject()))
                : [];

    // The declared names a type expression uses, in order.
    private static IEnumerable<string> Named(string expression, IReadOnlyDictionary<string, JsonObject> types) =>
        expression.Split('<', '>', '?').Where(types.ContainsKey);

    // The file's values nest up to 256 levels deep.
    private static JsonArray VectorTypes() =>
        HeldByAContract(JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "tests", "conformance", "wire-format", "vectors.json")), documentOptions: new System.Text.Json.JsonDocumentOptions { MaxDepth = 512 })!["types"]!.AsArray());

    // The file's types without those that reach bytes through their fields and cases. A contract cannot hold bytes
    // yet, so a signature cannot write one and the emitters have no code for one. The next pull request, which lets a
    // contract hold bytes, removes this.
    private static JsonArray HeldByAContract(JsonArray types)
    {
        var awaiting = new HashSet<string>(StringComparer.Ordinal) { "bytes" };
        bool Awaits(JsonNode? type) =>
            Fields(type!.AsObject()).Any(field => ((string)field["type"]!).Split('<', '>', '?').Any(awaiting.Contains));

        // Grow the set until no other type reaches a name in it.
        while (types.Any(type => !awaiting.Contains((string)type!["name"]!) && Awaits(type) && awaiting.Add((string)type["name"]!)))
        {
        }

        return new JsonArray([.. types.Where(type => !awaiting.Contains((string)type!["name"]!)).Select(type => type!.DeepClone())]);
    }

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);

    internal static string Root { get; } =
        typeof(KotlinConformanceSourcesTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "RepositoryRoot").Value!;
}

using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Analyzers.Tests;
using AdamE.Oahu.Build.Emitters.Kotlin;
using Xunit;

namespace AdamE.Oahu.Build.Tests.Emitters.Kotlin;

/// <summary>
/// The Kotlin emitter's value types and codecs, as text: its option, where each file goes, what each kind of type and
/// value is declared as, how names that hide what generated code refers to are imported, which names it declares and
/// reports, and that a keyword is escaped. The conformance module compiles and runs this output on the JVM.
/// </summary>
public sealed class KotlinEmitterTests
{
    internal static readonly IReadOnlyDictionary<string, string> App = new Dictionary<string, string> { [KotlinEmitter.PackageOption] = "com.example.app" };

    [Fact]
    public void A_run_without_a_package_is_refused_before_the_emitter_runs()
    {
        var emitted = EmitContext.Run(new KotlinEmitter(), EmitContextTests.Set(("App.IClockViewModel", EmitContextTests.Clock)), new Dictionary<string, string>(), TestContext.Current.CancellationToken);

        Assert.Empty(emitted.Files);
        Assert.Equal([new NativeDiagnostic(NativeRules.OptionInvalid, NativeSeverity.Error, "[kotlin] the option package is required.", null)], emitted.Diagnostics);
    }

    [Theory]
    [InlineData("")]
    [InlineData("com..app")]
    [InlineData("com.example.")]
    [InlineData("1app")]
    [InlineData("com.2app")]
    [InlineData("com.my-app")]
    [InlineData("com.fun")]
    [InlineData("when")]
    [InlineData("com._")]
    [InlineData("__")]
    [InlineData("com.ex ample")]
    [InlineData("com.exämple")]
    public void A_package_that_is_not_a_Kotlin_package_name_is_refused(string package)
    {
        var emitted = Run(EmitContextTests.Clock, package);

        Assert.Empty(emitted.Files);
        var refused = Assert.Single(emitted.Diagnostics);
        Assert.Equal(NativeRules.OptionInvalid, refused.Id);
        Assert.StartsWith($"[kotlin] the option package cannot be \"{package}\": a Kotlin package is names set apart by dots", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("kotlin")]
    [InlineData("kotlin.app")]
    [InlineData("java")]
    [InlineData("java.app")]
    [InlineData("java.aux")]
    public void A_package_of_the_Kotlin_library_or_the_JVM_is_refused(string package)
    {
        var refused = Assert.Single(Run(EmitContextTests.Clock, package).Diagnostics);

        Assert.Equal(NativeRules.OptionInvalid, refused.Id);
        Assert.EndsWith("are the Kotlin standard library's and the JVM's own.", refused.Message, StringComparison.Ordinal);
    }

    // The libraries generated files import names from are refused, the package itself and every package inside it, as a
    // generated class could have the full name of one the file imports; a name that only starts as one does, and one of
    // other letter case, which the JVM keeps apart, are other packages.
    [Theory]
    [InlineData("android", false)]
    [InlineData("android.app", false)]
    [InlineData("androidx", false)]
    [InlineData("androidx.compose.runtime", false)]
    [InlineData("kotlinx", false)]
    [InlineData("kotlinx.coroutines.flow", false)]
    [InlineData("android.aux", false)]
    [InlineData("androidxyz", true)]
    [InlineData("androidapp.screens", true)]
    [InlineData("kotlinx_app", true)]
    [InlineData("AndroidX.compose", true)]
    [InlineData("com.example.androidx", true)]
    public void A_package_of_a_library_the_generated_files_import_is_refused(string package, bool accepted)
    {
        var emitted = Run(EmitContextTests.Clock, package);

        if (accepted)
        {
            Assert.Empty(emitted.Diagnostics);
            Assert.NotEmpty(emitted.Files);
            return;
        }

        Assert.Empty(emitted.Files);
        var refused = Assert.Single(emitted.Diagnostics);
        Assert.Equal(NativeRules.OptionInvalid, refused.Id);
        var root = package.Split('.')[0];
        Assert.Equal(
            $"[kotlin] the option package cannot be \"{package}\": the package {root} and the packages inside it are Android's, " +
            "AndroidX's and the Kotlin libraries' own, whose classes the generated files import, and a generated class could " +
            "have one's full name: choose a package of the app's own, such as its application ID, com.example.app.",
            refused.Message);
    }

    // Oahu's package and every package inside it, in any letter case, are Oahu's own: OAHU401. A sibling and a package
    // around Oahu's are other packages, whose files sit beside the providers' folders without clashing.
    [Theory]
    [InlineData("com.adamessenmacher.oahu", false)]
    [InlineData("com.adamessenmacher.oahu.runtime", false)]
    [InlineData("com.adamessenmacher.oahu.compose.abi", false)]
    [InlineData("com.adamessenmacher.oahu.screens", false)]
    [InlineData("com.adamessenmacher.oahu.app", false)]
    [InlineData("Com.AdamEssenmacher.Oahu", false)]
    [InlineData("COM.ADAMESSENMACHER.OAHU.SCREENS", false)]
    [InlineData("com.adamessenmacher.oahu.aux", false)]
    [InlineData("com.adamessenmacher.oahux", true)]
    [InlineData("com.adamessenmacher.oahu_app", true)]
    [InlineData("com.adamessenmacher", true)]
    [InlineData("com", true)]
    [InlineData("oahu.com.adamessenmacher", true)]
    public void A_package_that_is_or_is_inside_Oahu_s_is_refused(string package, bool accepted)
    {
        var emitted = Run(EmitContextTests.Clock, package);

        if (accepted)
        {
            Assert.Empty(emitted.Diagnostics);
            var (providers, files) = Split(emitted);
            var folders = package.Replace('.', '/');
            Assert.Equal([$"{folders}/Clock.kt", $"{folders}/Time.kt", $"{folders}/Zone.kt"], files.Select(file => file.Path.Relative));
            Assert.Equal(["com/adamessenmacher/oahu/screens/ClockScreenProvider.kt"], providers.Select(file => file.Path.Relative));
            return;
        }

        Assert.Empty(emitted.Files);
        var refused = Assert.Single(emitted.Diagnostics);
        Assert.Equal((KotlinRules.PackageInsideOahu, NativeSeverity.Error), (refused.Id, refused.Severity));
        Assert.Equal(
            $"[kotlin] the option package cannot be \"{package}\": the package com.adamessenmacher.oahu and the packages inside it, " +
            "in any letter case, are Oahu's own, of its runtime, its Compose library and the screen providers it generates: " +
            "choose a package of the app's own, such as its application ID, com.example.app.",
            refused.Message);
    }

    [Theory]
    [InlineData("app", "app")]
    [InlineData("com.example.app", "com/example/app")]
    [InlineData("_internal.v2.App", "_internal/v2/App")]
    [InlineData("kotlinxyz.app", "kotlinxyz/app")]
    [InlineData("javax.app", "javax/app")]
    [InlineData("com.value.data", "com/value/data")]
    public void Each_file_is_in_its_package_s_folders_and_named_after_its_type(string package, string folders)
    {
        var emitted = Run(EmitContextTests.Clock, package);

        Assert.Empty(emitted.Diagnostics);
        var (providers, files) = Split(emitted);
        Assert.Equal([$"{folders}/Clock.kt", $"{folders}/Time.kt", $"{folders}/Zone.kt"], files.Select(file => file.Path.Relative));
        Assert.All(files, file => Assert.Contains($"\npackage {package}\n", file.Text, StringComparison.Ordinal));
        Assert.Equal(["com/adamessenmacher/oahu/screens/ClockScreenProvider.kt"], providers.Select(file => file.Path.Relative));
        Assert.Contains($"\nimport {package}.Clock\n", Assert.Single(providers).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_record_is_a_data_class_of_JVM_fields_with_its_codec_beside_it()
    {
        var emitted = Run(EmitContextTests.Clock);

        Assert.Equal(
            """
            // Generated by Oahu from a contract's signature. Do not edit.
            // type Time = record {Hour: int, Zone: Zone}
            @file:OptIn(OahuGeneratedApi::class)

            package com.example.app

            import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
            import com.adamessenmacher.oahu.runtime.OahuReader
            import com.adamessenmacher.oahu.runtime.OahuWriter
            import kotlin.Int
            import kotlin.OptIn
            import kotlin.jvm.JvmField

            public data class Time(
                @JvmField public val hour: Int,
                @JvmField public val zone: Zone,
            )

            internal object TimeCodec {
                fun read(reader: OahuReader): Time = reader.nested {
                    Time(
                        reader.readInt(),
                        ZoneCodec.read(reader),
                    )
                }

                fun write(writer: OahuWriter, value: Time) {
                    writer.nested {
                        writer.writeInt(value.hour)
                        ZoneCodec.write(writer, value.zone)
                    }
                }
            }

            """,
            File(emitted, "Time"));
    }

    [Fact]
    public void An_enum_is_an_enum_class_of_its_members_as_written_and_its_codec_is_the_index()
    {
        var emitted = Run(EmitContextTests.Clock);

        Assert.Equal(
            """
            // Generated by Oahu from a contract's signature. Do not edit.
            // type Zone = enum {Utc, Local}
            @file:OptIn(OahuGeneratedApi::class)

            package com.example.app

            import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
            import com.adamessenmacher.oahu.runtime.OahuReader
            import com.adamessenmacher.oahu.runtime.OahuWriter
            import kotlin.OptIn

            public enum class Zone {
                Utc,
                Local,
            }

            internal object ZoneCodec {
                fun read(reader: OahuReader): Zone = Zone.entries[reader.readIndex(Zone.entries.size)]

                fun write(writer: OahuWriter, value: Zone) {
                    writer.writeIndex(value.ordinal, Zone.entries.size)
                }
            }

            """,
            File(emitted, "Zone"));
    }

    // A row's union declares its key, which each case's Key field overrides; a case with no fields is a data object.
    [Fact]
    public void A_union_is_a_sealed_interface_of_nested_cases_and_a_row_s_declares_its_key()
    {
        var emitted = Run(Vector("keyed-lists-and-unions"));

        Assert.Equal(
            """
            public sealed interface BoardRow {
                public val key: String

                public data class Header(
                    override val key: String,
                    @JvmField public val title: String,
                ) : BoardRow

                public data class Card(
                    override val key: String,
                    @JvmField public val text: String,
                ) : BoardRow
            }

            internal object BoardRowCodec {
                fun read(reader: OahuReader): BoardRow = reader.nested {
                    when (reader.readIndex(2)) {
                        0 -> readCase0(reader)
                        else -> readCase1(reader)
                    }
                }

                fun write(writer: OahuWriter, value: BoardRow) {
                    writer.nested {
                        when (value) {
                            is BoardRow.Header -> writeCase0(writer, value)
                            is BoardRow.Card -> writeCase1(writer, value)
                        }
                    }
                }

                private fun readCase0(reader: OahuReader): BoardRow.Header =
                    BoardRow.Header(
                        reader.readString(),
                        reader.readString(),
                    )

                private fun writeCase0(writer: OahuWriter, value: BoardRow.Header) {
                    writer.writeIndex(0, 2)
                    writer.writeString(value.key)
                    writer.writeString(value.title)
                }

                private fun readCase1(reader: OahuReader): BoardRow.Card =
                    BoardRow.Card(
                        reader.readString(),
                        reader.readString(),
                    )

                private fun writeCase1(writer: OahuWriter, value: BoardRow.Card) {
                    writer.writeIndex(1, 2)
                    writer.writeString(value.key)
                    writer.writeString(value.text)
                }
            }

            """,
            Body(File(emitted, "BoardRow")));
        Assert.Contains(
            """
            public sealed interface Shape {
                public data class Circle(@JvmField public val radius: Double) : Shape

                public data class Square(@JvmField public val side: Double) : Shape

                public data object Nothing : Shape
            }
            """,
            File(emitted, "Shape"),
            StringComparison.Ordinal);
        Assert.Contains("            else -> Shape.Nothing\n", File(emitted, "Shape"), StringComparison.Ordinal);
        Assert.Contains("public data class TaskRow(\n    @JvmField public val key: String,\n", File(emitted, "TaskRow"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_record_with_no_fields_is_a_data_object_and_counts_a_level_of_nesting()
    {
        var emitted = Run("oahu 4 contract Marks\nstream 0 state Mark: Mark\ntype Mark = record {}");

        Assert.Equal(
            """
            public data object Mark

            internal object MarkCodec {
                fun read(reader: OahuReader): Mark = reader.nested {
                    Mark
                }

                fun write(writer: OahuWriter, value: Mark) {
                    writer.nested {}
                }
            }

            """,
            Body(File(emitted, "Mark")));
    }

    [Fact]
    public void A_union_of_one_case_reads_its_index_and_then_the_case()
    {
        var emitted = Run("oahu 4 contract Wraps\nstream 0 state Wrap: Wrapper\ntype Wrapper = union {Only {Value: int}}");

        Assert.Contains("    fun read(reader: OahuReader): Wrapper = reader.nested {\n        reader.readIndex(1)\n        Wrapper.Only(reader.readInt())\n    }\n", File(emitted, "Wrapper"), StringComparison.Ordinal);
        Assert.Contains("                is Wrapper.Only -> {\n                    writer.writeIndex(0, 1)\n                    writer.writeInt(value.value)\n", File(emitted, "Wrapper"), StringComparison.Ordinal);
    }

    // Every kind of value a field can hold, as the field is declared, read and written.
    [Fact]
    public void Each_kind_of_value_is_its_Kotlin_type()
    {
        var everything = File(Run(Vector("every-value-kind")), "Everything");
        var owned = 0;

        foreach (var (field, type, read, write) in new[]
        {
            ("flag", "Boolean", "reader.readBool()", "writer.writeBool(value.flag)"),
            ("count", "Int", "reader.readInt()", "writer.writeInt(value.count)"),
            ("total", "Long", "reader.readLong()", "writer.writeLong(value.total)"),
            ("ratio", "Double", "reader.readDouble()", "writer.writeDouble(value.ratio)"),
            ("text", "String", "reader.readString()", "writer.writeString(value.text)"),
            ("at", "Instant", "reader.readInstant()", "writer.writeInstant(value.at)"),
            ("lasts", "Duration", "readDuration(reader)", "writeDuration(writer, value.lasts)"),
            ("on", "LocalDate", "reader.readDay()", "writer.writeDay(value.on)"),
            ("opens", "LocalTime", "reader.readTime()", "writer.writeTime(value.opens)"),
            ("tint", "OahuColor", "reader.readColor()", "writer.writeColor(value.tint)"),
            ("content", "OahuBytes", "reader.readBytes()", "writer.writeBytes(value.content)"),
            ("maybeCount", "Int?", "reader.readNullable { reader.readInt() }", "writer.writeNullable(value.maybeCount) { _, item1 -> writer.writeInt(item1) }"),
            ("maybeText", "String?", "reader.readNullable { reader.readString() }", "writer.writeNullable(value.maybeText) { _, item1 -> writer.writeString(item1) }"),
            ("maybeContent", "OahuBytes?", "reader.readNullable { reader.readBytes() }", "writer.writeNullable(value.maybeContent) { _, item1 -> writer.writeBytes(item1) }"),
            ("numbers", "List<Int>", "reader.readList { reader.readInt() }", "writer.writeList(value.numbers) { _, item1 -> writer.writeInt(item1) }"),
            ("maybeTexts", "List<String?>", "reader.readList { reader.readNullable { reader.readString() } }",
                "writer.writeList(value.maybeTexts) { _, item1 -> writer.writeNullable(item1) { _, item2 -> writer.writeString(item2) } }"),
            ("grid", "List<List<Long>>", "reader.readList { reader.readList { reader.readLong() } }",
                "writer.writeList(value.grid) { _, item1 -> writer.writeList(item1) { _, item2 -> writer.writeLong(item2) } }"),
            ("maybeNumbers", "List<Int>?", "reader.readNullable { reader.readList { reader.readInt() } }",
                "writer.writeNullable(value.maybeNumbers) { _, item1 -> writer.writeList(item1) { _, item2 -> writer.writeInt(item2) } }"),
            ("corner", "Point", "PointCodec.read(reader)", "PointCodec.write(writer, value.corner)"),
        })
        {
            Assert.Contains($"\n    @JvmField public val {field}: {type},\n", everything, StringComparison.Ordinal);
            if (!read.StartsWith("reader.readNullable", StringComparison.Ordinal) && !read.StartsWith("reader.readList", StringComparison.Ordinal))
            {
                Assert.Contains($"\n            {read},\n", everything, StringComparison.Ordinal);
                Assert.Contains($"\n            {write}\n", everything, StringComparison.Ordinal);
                continue;
            }

            // A list or a nullable value is read and written by functions of its own, numbered in the order of the fields.
            var number = string.Create(CultureInfo.InvariantCulture, $"{owned++}");
            Assert.Contains($"\n            readValue{number}(reader),\n", everything, StringComparison.Ordinal);
            Assert.Contains($"\n            writeValue{number}(writer, value.{field})\n", everything, StringComparison.Ordinal);
            Assert.Contains($"\n    private fun readValue{number}(reader: OahuReader): {type} =\n        {read}\n", everything, StringComparison.Ordinal);
            Assert.Contains(
                $"\n    private fun writeValue{number}(writer: OahuWriter, value: {type}) {{\n        {write.Replace($"(value.{field})", "(value)", StringComparison.Ordinal)}\n    }}\n",
                everything,
                StringComparison.Ordinal);
        }

        Assert.Equal(7, owned);

        Assert.Contains("import java.time.Duration\nimport java.time.Instant\nimport java.time.LocalDate\nimport java.time.LocalTime\n", everything, StringComparison.Ordinal);
        Assert.Contains("import com.adamessenmacher.oahu.runtime.OahuBytes\nimport com.adamessenmacher.oahu.runtime.OahuColor\n", everything, StringComparison.Ordinal);
        Assert.Contains("import kotlin.collections.List\n", everything, StringComparison.Ordinal);
        Assert.Contains("    private fun readDuration(reader: OahuReader): Duration {\n", everything, StringComparison.Ordinal);
        Assert.DoesNotContain("readDuration", File(Run(Vector("every-value-kind")), "Point"), StringComparison.Ordinal);
    }

    // Fields of one list or nullable type share its functions; a type that differs only in being nullable has its own.
    [Fact]
    public void Fields_of_one_list_or_nullable_type_share_its_functions()
    {
        var text = File(Run("oahu 4 contract Shared\nstream 0 state Row: Row\ntype Row = record {A: list<int>, B: int?, C: list<int>, D: list<int>?, E: int?}"), "Row");

        Assert.Contains("        Row(\n            readValue0(reader),\n            readValue1(reader),\n            readValue0(reader),\n            readValue2(reader),\n            readValue1(reader),\n        )\n", text, StringComparison.Ordinal);
        Assert.Contains("            writeValue0(writer, value.c)\n", text, StringComparison.Ordinal);
        Assert.Contains("    private fun readValue2(reader: OahuReader): List<Int>? =\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("readValue3", text, StringComparison.Ordinal);
    }

    // Each name generated code refers to is imported by name; one that a generated name has is imported under an alias.
    [Fact]
    public void A_name_the_package_generates_hides_nothing_generated_code_refers_to()
    {
        var emitted = Run(KotlinConformanceSourcesTests.Names, "conformance.names");
        var text = File(emitted, "String");

        Assert.Empty(emitted.Diagnostics);
        Assert.Contains("@file:OptIn(RuntimeOahuGeneratedApi::class)\n", text, StringComparison.Ordinal);
        Assert.Contains("\nimport com.adamessenmacher.oahu.runtime.OahuGeneratedApi as RuntimeOahuGeneratedApi\n", text, StringComparison.Ordinal);
        Assert.Contains("\nimport com.adamessenmacher.oahu.runtime.OahuReader as RuntimeOahuReader\n", text, StringComparison.Ordinal);
        Assert.Contains("\nimport kotlin.String as KotlinString\n", text, StringComparison.Ordinal);
        Assert.Contains("\nimport kotlin.collections.List as CollectionsList\n", text, StringComparison.Ordinal);
        Assert.Contains("\nimport kotlin.jvm.JvmField as JvmJvmField\n", text, StringComparison.Ordinal);
        Assert.Contains("    @JvmJvmField public val value: KotlinString,\n", text, StringComparison.Ordinal);
        Assert.Contains("    @JvmJvmField public val `when`: CollectionsList<String>?,\n", text, StringComparison.Ordinal);
        Assert.Contains("    fun read(reader: RuntimeOahuReader): String = reader.nested {\n", text, StringComparison.Ordinal);

        var instant = File(emitted, "Instant");
        Assert.Contains("\nimport java.time.Duration as TimeDuration\nimport java.time.Instant as TimeInstant\n", instant, StringComparison.Ordinal);
        Assert.Contains("    @JvmJvmField public val mark: JvmField,\n", instant, StringComparison.Ordinal);

        var day = File(emitted, "LocalDate");
        Assert.Contains("\nimport java.time.LocalDate as TimeLocalDate\nimport java.time.LocalTime as TimeLocalTime\n", day, StringComparison.Ordinal);
        Assert.Contains("    @JvmJvmField public val on: TimeLocalDate,\n    @JvmJvmField public val at: TimeLocalTime,\n    @JvmJvmField public val clock: LocalTime?,\n", day, StringComparison.Ordinal);

        // No import is of a name the package generates, and no package is written before a name outside an import.
        Assert.All(emitted.Files, file => Assert.DoesNotContain(
            file.Text.Split('\n').Where(line => line.StartsWith("import ", StringComparison.Ordinal) && !line.Contains(" as ", StringComparison.Ordinal)),
            line => new[] { "String", "List", "Duration", "Instant", "LocalDate", "LocalTime", "OahuReader", "OahuGeneratedApi", "JvmField", "Box", "Destination" }.Any(name => line.EndsWith("." + name, StringComparison.Ordinal))));
        Assert.All(emitted.Files, file => Assert.DoesNotContain(
            file.Text.Split('\n').Where(line => !line.StartsWith("import ", StringComparison.Ordinal) && !line.StartsWith("package ", StringComparison.Ordinal) && !line.StartsWith("//", StringComparison.Ordinal)),
            line => line.Contains("kotlin.", StringComparison.Ordinal) || line.Contains("java.", StringComparison.Ordinal) || line.Contains("com.", StringComparison.Ordinal) || line.Contains("conformance.", StringComparison.Ordinal)));
    }

    // Inside a union's body a case is found before the package's type of its name, and an alias hides that name in the
    // whole file: so the type is imported under an alias, and written so everywhere in the file.
    [Fact]
    public void A_type_a_case_of_the_file_hides_is_written_by_an_alias_in_the_whole_file()
    {
        var emitted = Run(KotlinConformanceSourcesTests.Names, "conformance.names");

        var results = File(emitted, "Results");
        Assert.Contains("\nimport conformance.names.Destination as NamesDestination\n", results, StringComparison.Ordinal);
        Assert.Contains("        @JvmJvmField public val where: NamesDestination,\n", results, StringComparison.Ordinal);
        Assert.Contains("    private fun readCase0(reader: RuntimeOahuReader): Results.Destination =\n        Results.Destination(\n            DestinationCodec.read(reader),\n", results, StringComparison.Ordinal);
    }

    // The contract's rules refuse a case named as its union, but Kotlin takes it, and the emitter writes it so: the
    // union is aliased in its own file, as for any type a case hides.
    [Fact]
    public void A_case_named_as_its_union_is_a_case_of_it()
    {
        var box = File(Unchecked(("App.IBoxesViewModel", "oahu 4 contract Boxes\nstream 0 state Box: Box\ntype Box = union {Box {Size: int}, Empty {}}")), "Box");

        Assert.Contains("\nimport com.example.app.Box as AppBox\n", box, StringComparison.Ordinal);
        Assert.Contains("public sealed interface Box {\n    public data class Box(@JvmField public val size: Int) : AppBox\n\n    public data object Empty : AppBox\n", box, StringComparison.Ordinal);
        Assert.Contains("    fun read(reader: OahuReader): AppBox = reader.nested {\n", box, StringComparison.Ordinal);
        Assert.Contains("            0 -> readCase0(reader)\n", box, StringComparison.Ordinal);
        Assert.Contains("    private fun readCase0(reader: OahuReader): AppBox.Box =\n        AppBox.Box(reader.readInt())\n", box, StringComparison.Ordinal);
        Assert.Contains("                is AppBox.Empty -> writer.writeIndex(1, 2)\n", box, StringComparison.Ordinal);
    }

    // An alias that a name in the file already has takes underscores until it is free.
    [Fact]
    public void An_alias_a_generated_name_has_takes_underscores()
    {
        var emitted = Run("""
            oahu 4 contract Clash
            stream 0 state Text: String
            stream 1 state Other: KotlinString
            stream 2 state Third: Text
            type String = record {Value: string}
            type KotlinString = record {Value: string}
            type Text = union {KotlinString_ {Value: string}, Other {}}
            """);

        Assert.Empty(emitted.Diagnostics);
        Assert.Contains("\nimport kotlin.String as KotlinString_\n", File(emitted, "String"), StringComparison.Ordinal);
        Assert.Contains("@JvmField public val value: KotlinString_)", File(emitted, "String"), StringComparison.Ordinal);
        var union = File(emitted, "Text");
        Assert.Contains("\nimport kotlin.String as KotlinString__\n", union, StringComparison.Ordinal);
        Assert.Contains("    public data class KotlinString_(@JvmField public val value: KotlinString__) : Text\n", union, StringComparison.Ordinal);
    }

    // Kotlin 2.4.0's keywords as its lexer, KtTokens, lists them, written here and not read from the emitter: the hard
    // ones, KEYWORDS but as?, !in and !is; then the soft and modifier ones, SOFT_KEYWORDS, which hold every modifier
    // keyword that is not a hard one, and the special identifier it.
    internal static readonly string[] HardKeywords =
    [
        "as", "break", "class", "continue", "do", "else", "false", "for", "fun", "if", "in", "interface", "is", "null",
        "object", "package", "return", "super", "this", "throw", "true", "try", "typealias", "typeof", "val", "var",
        "when", "while",
    ];

    internal static readonly string[] OtherKeywords =
    [
        "abstract", "actual", "all", "annotation", "by", "catch", "companion", "const", "constructor", "context",
        "contract", "crossinline", "data", "delegate", "dynamic", "enum", "expect", "external", "field", "file", "final",
        "finally", "get", "import", "infix", "init", "inline", "inner", "internal", "lateinit", "noinline", "open",
        "operator", "out", "override", "param", "private", "property", "protected", "public", "receiver", "reified",
        "sealed", "set", "setparam", "suspend", "tailrec", "value", "vararg", "where", "it",
    ];

    internal static IEnumerable<string> Keywords => HardKeywords.Concat(OtherKeywords);

    public static TheoryData<string> EveryKeyword => [.. Keywords];

    [Fact]
    public void The_emitter_knows_every_keyword_of_Kotlin()
    {
        Assert.Equal(HardKeywords.Order(StringComparer.Ordinal), KotlinNames.HardKeywords.Order(StringComparer.Ordinal));
        Assert.Equal(OtherKeywords.Order(StringComparer.Ordinal), KotlinNames.OtherKeywords.Order(StringComparer.Ordinal));
    }

    // A field whose lower camel spelling is a hard keyword is in backticks where it is declared and read; one that is
    // another keyword is an identifier there, and is written as it is.
    [Theory]
    [MemberData(nameof(EveryKeyword))]
    public void A_field_named_as_a_hard_keyword_is_escaped(string keyword)
    {
        var field = char.ToUpperInvariant(keyword[0]) + keyword[1..];
        var emitted = Run($"oahu 4 contract Words\nstream 0 state Word: Word\ntype Word = record {{{field}: int}}");

        var spelled = HardKeywords.Contains(keyword) ? $"`{keyword}`" : keyword;
        var text = File(emitted, "Word");
        Assert.Contains($"public data class Word(@JvmField public val {spelled}: Int)\n", text, StringComparison.Ordinal);
        Assert.Contains($"writer.writeInt(value.{spelled})\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_field_named_as_a_soft_keyword_or_a_member_of_a_data_class_is_not_escaped()
    {
        var emitted = Run("oahu 4 contract Words\nstream 0 state Word: Word\ntype Word = record {Value: int, Data: int, Copy: int, Component1: int, Field: int, Equals: int, HashCode: int, ToString: int, Companion: int}");

        Assert.Empty(emitted.Diagnostics);
        Assert.Contains(
            "    @JvmField public val value: Int,\n    @JvmField public val data: Int,\n    @JvmField public val copy: Int,\n    @JvmField public val component1: Int,\n" +
            "    @JvmField public val field: Int,\n    @JvmField public val equals: Int,\n    @JvmField public val hashCode: Int,\n    @JvmField public val toString: Int,\n" +
            "    @JvmField public val companion: Int,\n",
            File(emitted, "Word"),
            StringComparison.Ordinal);
    }

    // An enum's entries are written as the contract names them, a keyword of any kind in backticks.
    [Theory]
    [MemberData(nameof(EveryKeyword))]
    public void An_enum_entry_named_as_a_keyword_is_escaped(string keyword)
    {
        var emitted = Run($"oahu 4 contract Modes\nstream 0 state Mode: Mode\ntype Mode = enum {{{keyword}, Other}}");

        Assert.Empty(emitted.Diagnostics);
        Assert.Contains($"public enum class Mode {{\n    `{keyword}`,\n    Other,\n}}\n", File(emitted, "Mode"), StringComparison.Ordinal);
    }

    [Fact]
    public void An_enum_entry_named_as_an_enum_s_function_or_its_enum_is_written_as_it_is()
    {
        var emitted = Run("oahu 4 contract Modes\nstream 0 state Mode: Mode\ntype Mode = enum {values, valueOf, compareTo, Companion, Mode, Value}");

        Assert.Empty(emitted.Diagnostics);
        Assert.Contains("public enum class Mode {\n    values,\n    valueOf,\n    compareTo,\n    Companion,\n    Mode,\n    Value,\n}\n", File(emitted, "Mode"), StringComparison.Ordinal);
    }

    // Kotlin gives every enum entries, name and ordinal, which no entry can have even in backticks: the enum is not
    // generated, and the entry is reported.
    [Theory]
    [InlineData("entries")]
    [InlineData("name")]
    [InlineData("ordinal")]
    public void An_enum_entry_named_as_an_enum_s_own_property_is_reserved(string entry)
    {
        var emitted = Run($"oahu 4 contract Modes\nstream 0 state Mode: Mode\nstream 1 state Point: Point\ntype Mode = enum {{One, {entry}}}\ntype Point = record {{X: int}}");

        Assert.Equal(["com/example/app/Point.kt"], emitted.Files.Select(file => file.Path.Relative));
        var reserved = Assert.Single(emitted.Diagnostics);
        Assert.Equal((EmitRules.ReservedName, NativeSeverity.Error), (reserved.Id, reserved.Severity));
        Assert.Equal($"[kotlin] contract App.IModesViewModel, type Mode, {entry}: the generated name {entry} is reserved in enum com.example.app.Mode", reserved.Message);
    }

    // A type two contracts use with one signature line is one declaration and one file.
    [Fact]
    public void A_type_two_contracts_share_is_one_file()
    {
        var emitted = Run(
            ("App.IOneViewModel", "oahu 4 contract One\nstream 0 state Where: Point\ntype Point = record {X: int, Y: int}"),
            ("App.ITwoViewModel", "oahu 4 contract Two\nstream 0 state At: Point\ntype Point = record {X: int, Y: int}"));

        Assert.Empty(emitted.Diagnostics);
        Assert.Equal(
            ["com/adamessenmacher/oahu/screens/OneScreenProvider.kt", "com/adamessenmacher/oahu/screens/TwoScreenProvider.kt", "com/example/app/One.kt", "com/example/app/Point.kt", "com/example/app/Two.kt"],
            emitted.Files.Select(file => file.Path.Relative));
    }

    // The contracts' rules refuse two types of one name and other lines, and the emitter does not rely on them.
    [Fact]
    public void Two_types_of_one_name_and_other_lines_are_a_clash_of_names()
    {
        var emitted = Unchecked(
            ("App.IOneViewModel", "oahu 4 contract One\nstream 0 state Where: Point\ntype Point = record {X: int, Y: int}"),
            ("App.ITwoViewModel", "oahu 4 contract Two\nstream 0 state At: Point\ntype Point = record {X: double, Y: double}"));

        var clash = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.NameClash, clash.Id);
        Assert.Equal(
            "[kotlin] contract App.ITwoViewModel, type Point: the generated name Point is, in package com.example.app, the name Point too, generated for contract App.IOneViewModel, type Point",
            clash.Message);
    }

    [Fact]
    public void A_type_named_as_another_type_s_codec_is_a_clash_of_names()
    {
        var emitted = Run("oahu 4 contract Orders\nstream 0 state Order: Order\nstream 1 state Codec: OrderCodec\ntype Order = record {Id: int}\ntype OrderCodec = enum {One}");

        var clash = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.NameClash, clash.Id);
        Assert.StartsWith("[kotlin] contract App.IOrdersViewModel, type OrderCodec: the generated name OrderCodec is, in package com.example.app, the name OrderCodec too, generated for contract App.IOrdersViewModel, type Order", clash.Message, StringComparison.Ordinal);
    }

    // Class files are in one folder, which the disk may compare ignoring letter case: Ordercodec.class beside
    // OrderCodec.class is a clash.
    [Fact]
    public void A_type_named_as_another_type_s_codec_in_other_letter_case_is_a_clash_of_names()
    {
        var emitted = Run("oahu 4 contract Orders\nstream 0 state Order: Order\nstream 1 state Codec: Ordercodec\ntype Order = record {Id: int}\ntype Ordercodec = enum {One}");

        Assert.Equal(["com/example/app/Order.kt"], emitted.Files.Select(file => file.Path.Relative));
        var clash = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.NameClash, clash.Id);
        Assert.Equal(
            "[kotlin] contract App.IOrdersViewModel, type Ordercodec: the generated name Ordercodec is, in package com.example.app, the name OrderCodec too, generated for contract App.IOrdersViewModel, type Order",
            clash.Message);
    }

    // A union's cases are class files of the union's name and theirs, U$C.class, so two cases of one name in other
    // letter case are a clash, which the contracts' rules refuse too and the emitter does not rely on.
    [Fact]
    public void Two_cases_of_one_name_in_other_letter_case_are_a_clash_of_names()
    {
        var emitted = Unchecked(("App.IStepsViewModel", "oahu 4 contract Steps\nstream 0 state Step: Step\ntype Step = union {Done {}, DONE {}}"));

        Assert.Empty(emitted.Files);
        var clash = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.NameClash, clash.Id);
        Assert.Equal(
            "[kotlin] contract App.IStepsViewModel, type Step, DONE: the generated name DONE is, in union com.example.app.Step, the name Done too, generated for contract App.IStepsViewModel, type Step, Done",
            clash.Message);
    }

    // A case whose name clashes declares nothing more, neither its fields nor its JVM limit, so one clash is one
    // diagnostic, as a type's and a model member's is.
    [Fact]
    public void A_case_whose_name_clashes_declares_nothing_more()
    {
        var emitted = Unchecked(("App.IStepsViewModel", "oahu 4 contract Steps\nstream 0 state Step: Step\ntype Step = union {Done {Count: int}, DONE {Count: int, count: int}}"));

        Assert.Empty(emitted.Files);
        var clash = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.NameClash, clash.Id);
        Assert.Contains("the generated name DONE is, in union com.example.app.Step, the name Done too", clash.Message, StringComparison.Ordinal);
    }

    // Two fields of one Kotlin name, which the contracts' rules refuse and the emitter does not rely on, are a clash in
    // the record's scope, which compares with letter case, as its JVM fields are of one class.
    [Fact]
    public void Two_fields_of_one_Kotlin_name_are_a_clash_of_names()
    {
        var emitted = Unchecked(("App.IShapesViewModel", "oahu 4 contract Shapes\nstream 0 state Shape: Shape\ntype Shape = record {Fun: int, fun: int}"));

        Assert.Empty(emitted.Files);
        var clash = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.NameClash, clash.Id);
        Assert.Equal(
            "[kotlin] contract App.IShapesViewModel, type Shape, fun: the generated name fun is, in record com.example.app.Shape, the name fun too, generated for contract App.IShapesViewModel, type Shape, Fun",
            clash.Message);
    }

    // A union's case is a class file of the union's name, $ and the case's: 255 characters with .class is the most a
    // build can write, though the union's source file, of a 200-character stem, fits. One more is OAHU400 on the case.
    [Theory]
    [InlineData(48, true)]
    [InlineData(49, false)]
    public void A_case_whose_class_file_name_is_too_long_is_reported(int caseLength, bool accepted)
    {
        var union = "U" + new string('n', 199);
        var @case = "C" + new string('c', caseLength - 1);
        var emitted = Unchecked(("App.IStepsViewModel", $"oahu 4 contract Steps\nstream 0 state Step: {union}\ntype {union} = union {{{@case} {{}}, Done {{}}}}"));

        var name = $"{union}${@case}.class";
        Assert.Equal(accepted ? 255 : 256, name.Length);
        if (accepted)
        {
            Assert.Empty(emitted.Diagnostics);
            Assert.Contains(emitted.Files, file => file.Path.Stem == union);
            return;
        }

        Assert.DoesNotContain(emitted.Files, file => file.Path.Stem == union || file.Path.Stem == "Steps");
        var refused = Assert.Single(emitted.Diagnostics);
        Assert.Equal((KotlinRules.ClassFileNameTooLong, NativeSeverity.Error), (refused.Id, refused.Severity));
        Assert.Equal(
            $"[kotlin] contract App.IStepsViewModel, type {union}, {@case}: the class file {name} has a name of 256 characters, " +
            "and a build writes class files to a folder, where a file's name has at most 255: shorten the union's or the " +
            "case's name, which together have at most 248",
            refused.Message);
    }

    // A union whose cases clash is that clash alone, though its cases' class files are too long too.
    [Fact]
    public void A_union_whose_cases_clash_is_not_also_a_class_file_name_too_long()
    {
        var union = "U" + new string('n', 199);
        var tail = new string('c', 60);
        var emitted = Unchecked(("App.IStepsViewModel", $"oahu 4 contract Steps\nstream 0 state Step: {union}\ntype {union} = union {{Ca{tail} {{}}, CA{tail} {{}}}}"));

        Assert.DoesNotContain(emitted.Files, file => file.Path.Stem == union);
        Assert.Equal([EmitRules.NameClash], emitted.Diagnostics.Select(diagnostic => diagnostic.Id));
    }

    // A record that refers to a union a rule refused is still planned, and names the union and its codec, though their
    // file is not: the name scan takes them as the package's, and the run is the union's OAHU400 alone.
    [Fact]
    public void A_record_that_refers_to_a_refused_union_is_held_to_the_name_scan_without_the_union_s_names()
    {
        var @case = "C" + new string('C', 242);
        var emitted = Run($"oahu 4 contract Steps\nstream 0 state Value: T\ntype T = record {{Value: Choice}}\ntype Choice = union {{{@case} {{}}, Done {{}}}}");

        Assert.Equal([KotlinRules.ClassFileNameTooLong], emitted.Diagnostics.Select(diagnostic => diagnostic.Id));
        Assert.Contains(emitted.Files, file => file.Path.Stem == "T");
        Assert.DoesNotContain(emitted.Files, file => file.Path.Stem == "Choice");
        Assert.Equal(["Choice", "ChoiceCodec"], RefusedNames(emitted).Order(StringComparer.Ordinal));
    }

    // A type whose source file's name is too long is the core's OAHU232 alone, though its class files are longer still.
    [Fact]
    public void A_type_whose_source_file_name_is_too_long_is_not_also_a_class_file_name_too_long()
    {
        var union = "U" + new string('n', 200);
        var emitted = Unchecked(("App.IStepsViewModel", $"oahu 4 contract Steps\nstream 0 state Step: {union}\ntype {union} = union {{C{new string('c', 60)} {{}}}}"));

        Assert.Equal([EmitRules.StemTooLong], emitted.Diagnostics.Select(diagnostic => diagnostic.Id));
    }

    // Fields of one type named with a prefix and an index, as F0: int, F1: int.
    private static IEnumerable<string> Numbered(string prefix, string type, int count) =>
        Enumerable.Range(0, count).Select(index => string.Create(CultureInfo.InvariantCulture, $"{prefix}{index}: {type}"));

    public static TheoryData<string, int, bool> Widths => new()
    {
        // 124 non-null longs and an int: 1 + 248 + 1 + 4 masks + 1 = 255 slots, the most; one more int is 256.
        { string.Join(", ", Numbered("L", "long", 124).Append("Last: int")), 255, true },
        { string.Join(", ", Numbered("L", "long", 124).Append("Last: int").Append("More: int")), 256, false },
        // Ints alone: 245 take 1 + 245 + 8 + 1 = 255; 246 take 256.
        { string.Join(", ", Numbered("I", "int", 245)), 255, true },
        { string.Join(", ", Numbered("I", "int", 246)), 256, false },
        // A nullable long or double is boxed, of one slot; a double is two.
        { string.Join(", ", Numbered("L", "long", 50).Concat(Numbered("D", "double", 50))
            .Concat(Numbered("N", "long?", 20)).Concat(Numbered("I", "int", 28))), 255, true },
        { string.Join(", ", Numbered("L", "long", 50).Concat(Numbered("D", "double", 50))
            .Concat(Numbered("N", "long?", 20)).Concat(Numbered("I", "int", 29))), 256, false },
    };

    // The data class's copy$default takes the value, the fields, a mask for each 32 fields and a marker: the JVM loads
    // no method of more than 255 parameter slots, so a record or a case that needs more is reported, and not generated.
    [Theory]
    [MemberData(nameof(Widths))]
    public void A_data_class_of_more_parameter_slots_than_the_JVM_loads_is_reported(string fields, int slots, bool loads)
    {
        var count = fields.Split(", ").Length;
        var record = Run($"oahu 4 contract Wide\nstream 0 state Row: Row\nstream 1 state Point: Point\ntype Row = record {{{fields}}}\ntype Point = record {{X: int}}");
        var union = Run($"oahu 4 contract Wide\nstream 0 state Row: Row\nstream 1 state Point: Point\ntype Row = union {{Wide {{{fields}}}, Narrow {{}}}}\ntype Point = record {{X: int}}");

        Assert.Equal(slots, KotlinValueTypes.ParameterSlots(Assert.Single(Assert.Single(record.Contracts.Contracts).Stamp.Model.Types, type => type.Name == "Row").Fields));
        if (loads)
        {
            Assert.Empty(record.Emitted.Diagnostics);
            Assert.Empty(union.Emitted.Diagnostics);
            Assert.Equal(4, record.Emitted.Files.Length);
            Assert.Equal(4, union.Emitted.Files.Length);
            return;
        }

        foreach (var (emitted, origin, what) in new[] { (record.Emitted, "type Row", "record Row"), (union.Emitted, "type Row, Wide", "case Wide of union Row") })
        {
            Assert.Equal(["com/example/app/Point.kt"], emitted.Files.Select(file => file.Path.Relative));
            var wide = Assert.Single(emitted.Diagnostics);
            Assert.Equal((KotlinRules.TooManyParameterSlots, NativeSeverity.Error), (wide.Id, wide.Severity));
            Assert.Equal(
                string.Create(CultureInfo.InvariantCulture, $"[kotlin] contract App.IWideViewModel, {origin}: the data class of {what}, of {count} fields, has a copy$default of {slots} JVM parameter ") +
                "slots, more than the 255 a method may have; a non-null long or double field takes two: move some fields into a record of their own",
                wide.Message);
        }

        (Emitted Emitted, ContractSet Contracts) Run(string signature)
        {
            var set = EmitContextTests.Set(("App.IWideViewModel", signature));
            return (EmitContext.Run(new KotlinEmitter(), set, App, TestContext.Current.CancellationToken), set);
        }
    }

    // The data classes a probe compiled at the JVM's limit on one constant, 65,535 bytes, and one byte past it, which
    // failed: 244 fields of a record of a 200-character name and one of a record whose name is tuned, in a package of 64
    // characters for the descriptor of copy$default, and, of lists of those records, in one of 47 for copy's signature.
    public static TheoryData<bool, bool, int, string, string> Constants => new()
    {
        { false, false, 156, "copy$default", "descriptor" },
        { false, false, 157, "copy$default", "descriptor" },
        { true, false, 152, "copy$default", "descriptor" },
        { true, false, 153, "copy$default", "descriptor" },
        { false, true, 22, "copy", "signature" },
        { false, true, 23, "copy", "signature" },
        { true, true, 20, "copy", "signature" },
        { true, true, 21, "copy", "signature" },
    };

    [Theory]
    [MemberData(nameof(Constants))]
    public void A_data_class_whose_descriptor_or_signature_is_longer_than_one_constant_is_reported(bool @case, bool lists, int last, string method, string kind)
    {
        var package = "com." + new string('a', lists ? 43 : 60);
        var wide = "R" + new string('e', 199);
        var tuned = "Q" + new string('q', last - 1);
        var fields = string.Join(", ", Enumerable.Range(0, 244).Select(index => $"F{index}: {Spelled(wide)}").Append($"G: {Spelled(tuned)}"));
        var type = @case ? $"union {{C {{{fields}}}, D {{}}}}" : $"record {{{fields}}}";
        var emitted = Run($"oahu 4 contract Wide\nstream 0 state S: T\ntype T = {type}\ntype {wide} = record {{X: int}}\ntype {tuned} = record {{X: int}}", package);

        var bytes = KotlinLimits.Constants(
            package.Replace('.', '/') + (@case ? "/T$C" : "/T"),
            package,
            new Dictionary<string, NamedKind> { ["T"] = @case ? NamedKind.Union : NamedKind.Record, [wide] = NamedKind.Record, [tuned] = NamedKind.Record },
            Fields()).MaxBy(constant => constant.Bytes);
        Assert.Equal((method, kind), (bytes.Method, bytes.Kind));
        if (bytes.Bytes == 65535)
        {
            Assert.Empty(emitted.Diagnostics);
            Assert.Contains(emitted.Files, file => file.Path.Stem == "T");
            return;
        }

        Assert.Equal(65536, bytes.Bytes);
        Assert.DoesNotContain(emitted.Files, file => file.Path.Stem is "T" or "Wide");
        var refused = Assert.Single(emitted.Diagnostics);
        Assert.Equal((KotlinRules.TooLarge, NativeSeverity.Error), (refused.Id, refused.Severity));
        Assert.Equal(
            $"[kotlin] contract App.IWideViewModel, type T{(@case ? ", C" : "")}: the data class of {(@case ? "case C of union T" : "record T")}, of " +
            $"245 fields, has a {method} whose JVM {kind} is 65,536 bytes, more than the 65,535 of one constant of a class file; each " +
            $"field of a record, union or enum spells its type's full name, package {package} included: move some fields into a " +
            "record of their own, or shorten the package or the types' names",
            refused.Message);

        string Spelled(string name) => lists ? $"list<{name}>" : name;

        EquatableArray<FieldModel> Fields()
        {
            var parsed = ContractSignature.Parse($"oahu 4 contract Wide\nstream 0 state S: T\ntype T = record {{{fields}}}\ntype {wide} = record {{X: int}}\ntype {tuned} = record {{X: int}}").Model!;
            return Assert.Single(parsed.Types, each => each.Name == "T").Fields;
        }
    }

    // The constants a probe read from the compiled data class of a field of each kind, with each wildcard it has: a list's
    // item that can have a subclass, a list, a union or an enum, is +, a record's data class is not.
    [Fact]
    public void A_data_class_s_constants_spell_each_kind_of_field_as_the_compiler_does()
    {
        var model = ContractSignature.Parse(
            "oahu 4 contract Wide\nstream 0 state S: T\n" +
            "type T = record {A: list<int>, B: list<int?>, C: list<string>, D: list<U>, E: list<list<R>>, F: list<E>, G: list<color>, " +
            "H: list<instant>, I: list<duration>, J: list<R?>, K: list<list<int>>?, L: int?, M: R, N: list<bool>, O: list<long?>, P: list<double>, " +
            "Q: U, S: list<list<U>>}\ntype U = union {X {}, Y {Z: int}}\ntype R = record {X: int}\ntype E = enum {One, Two}").Model!;
        var kinds = model.Types.ToDictionary(type => type.Name, type => type.Kind, StringComparer.Ordinal);

        Assert.Equal(
            [("constructor", "descriptor", 280), ("copy", "descriptor", 288), ("copy$default", "descriptor", 316), ("constructor", "signature", 626), ("copy", "signature", 634)],
            KotlinLimits.Constants("com/a/T", "com.a", kinds, Assert.Single(model.Types, type => type.Name == "T").Fields));
    }

    // A day is a java.time.LocalDate and a time of day a java.time.LocalTime, final classes, so a list of either has no
    // wildcard: the four fields' descriptors are 21, 21, 16 and 21 bytes, and the list's signature is 39.
    [Fact]
    public void A_data_class_s_constants_spell_a_day_and_a_time_of_day()
    {
        var model = ContractSignature.Parse("oahu 4 contract Wide\nstream 0 state S: T\ntype T = record {A: day, B: time, C: list<day>, D: time?}").Model!;
        var kinds = model.Types.ToDictionary(type => type.Name, type => type.Kind, StringComparer.Ordinal);

        Assert.Equal(
            [("constructor", "descriptor", 82), ("copy", "descriptor", 90), ("copy$default", "descriptor", 118), ("constructor", "signature", 105), ("copy", "signature", 113)],
            KotlinLimits.Constants("com/a/T", "com.a", kinds, Assert.Single(model.Types, type => type.Name == "T").Fields));
    }

    // Bytes are the runtime's OahuBytes, a final class, so a list of them has no wildcard: the three fields' descriptors
    // are 44, 44 and 16 bytes, and the list's signature is 62.
    [Fact]
    public void A_data_class_s_constants_spell_bytes_as_the_runtime_s_class()
    {
        var model = ContractSignature.Parse("oahu 4 contract Wide\nstream 0 state S: T\ntype T = record {A: bytes, B: bytes?, C: list<bytes>}").Model!;
        var kinds = model.Types.ToDictionary(type => type.Name, type => type.Kind, StringComparer.Ordinal);

        Assert.Equal(
            [("constructor", "descriptor", 107), ("copy", "descriptor", 115), ("copy$default", "descriptor", 143), ("constructor", "signature", 153), ("copy", "signature", 161)],
            KotlinLimits.Constants("com/a/T", "com.a", kinds, Assert.Single(model.Types, type => type.Name == "T").Fields));
    }

    // Each count KotlinLimits limits, at its limit and one past it. The limits are pinned here as numbers: a probe compiled
    // each, at its most expensive, once, and KotlinLimits' table says what failed and where.
    public static TheoryData<string, string, bool> Sizes => new()
    {
        { Lists(500), "the model has 500 streams and members, more than the 500", true },
        { Lists(501), "the model has 501 streams and members, more than the 500", false },
        { Edits(250), "", true },
        { Edits(250) + "\nmember 250 method Go()", "the model has 501 streams and members, more than the 500", false },
        { Typed("enum {" + string.Join(", ", Enumerable.Range(0, 2800).Select(Name("E"))) + "}"), "", true },
        { Typed("enum {" + string.Join(", ", Enumerable.Range(0, 2801).Select(Name("E"))) + "}"), "the enum T has 2801 entries, more than the 2800", false },
        { Typed(Union(1900, 1, filled: 500)), "", true },
        { Typed(Union(1901, 1, filled: 500)), "the union T has 1901 cases, more than the 1900", false },
        { Typed(Union(10, 50)), "", true },
        { Typed(Union(10, 50)[..^1] + ", Last {A: int}}"), "the union T has 501 fields in its cases, more than the 500", false },
    };

    // Past a size limit, a model or a type is OAHU404 alone, and none of its files is written.
    [Theory]
    [MemberData(nameof(Sizes))]
    public void A_contract_or_a_type_past_a_size_limit_is_refused(string signature, string counted, bool accepted)
    {
        var emitted = Run(signature);

        if (accepted)
        {
            Assert.Empty(emitted.Diagnostics);
            Assert.Contains(emitted.Files, file => file.Path.Stem == "Big");
            return;
        }

        var refused = Assert.Single(emitted.Diagnostics);
        Assert.Equal((KotlinRules.TooLarge, NativeSeverity.Error), (refused.Id, refused.Severity));
        var (origin, what, remedy) = counted.StartsWith("the model", StringComparison.Ordinal)
            ? ("", "a model's constructor", "split the contract")
            : counted.StartsWith("the enum", StringComparison.Ordinal)
                ? (", type T", "an enum's static initialiser", "split the enum")
                : counted.Contains("fields", StringComparison.Ordinal)
                    ? (", type T", "a union codec's constants", "move some cases' fields into records of their own")
                    : (", type T", "a union codec's write", "split the union");
        Assert.Equal(
            $"[kotlin] contract App.IBigViewModel{origin}: {counted} the Kotlin emitter generates, as {what} must fit the JVM's " +
            $"limits with room to spare: {remedy}",
            refused.Message);
        Assert.DoesNotContain(emitted.Files, file => file.Path.Stem is "Big" or "T" or "TCodec" or "BigScreenProvider");
    }

    // A refused type declares nothing more, so a case of it past its parameter slots is not also OAHU403, and a refused
    // model's clash of a method with a stream's getter is not also OAHU231.
    [Fact]
    public void A_contract_or_a_type_past_a_size_limit_is_one_diagnostic()
    {
        var wide = string.Join(", ", Numbered("I", "int", 246));
        var union = Unchecked(("App.IBigViewModel", $"oahu 4 contract Big\nstream 0 state S: T\ntype T = union {{Wide {{{wide}}}, {Union(1900, 1)[7..^1]}}}"));
        var model = Run(Lists(500).Replace("\ntype Row", "\nstream 500 state Title: string\nmember 0 method GetTitle()\ntype Row", StringComparison.Ordinal));

        Assert.Equal([KotlinRules.TooLarge], union.Diagnostics.Select(diagnostic => diagnostic.Id));
        Assert.Equal([KotlinRules.TooLarge], model.Diagnostics.Select(diagnostic => diagnostic.Id));
    }

    private static Func<int, string> Name(string prefix) => index => string.Create(CultureInfo.InvariantCulture, $"{prefix}{index}");

    private static string Lists(int count) =>
        "oahu 4 contract Big\n" + string.Join("\n", Enumerable.Range(0, count).Select(Name("stream "))
            .Select((stream, index) => string.Create(CultureInfo.InvariantCulture, $"{stream} list L{index}: Row"))) + "\ntype Row = keyed record {Key: string}";

    private static string Edits(int count) =>
        "oahu 4 contract Big\n" +
        string.Join("\n", Enumerable.Range(0, count).Select(index => string.Create(CultureInfo.InvariantCulture, $"stream {index} editable E{index}: int"))) + "\n" +
        string.Join("\n", Enumerable.Range(0, count).Select(index => string.Create(CultureInfo.InvariantCulture, $"member {index} edit E{index}: stream {index}")));

    private static string Typed(string type) => $"oahu 4 contract Big\nstream 0 state S: T\ntype T = {type}";

    // A union of cases named C0, C1 and on, the first `filled` of them with fields of an int each, the rest empty.
    private static string Union(int cases, int fields, int? filled = null) =>
        "union {" + string.Join(", ", Enumerable.Range(0, cases).Select(index =>
            string.Create(CultureInfo.InvariantCulture, $"C{index} {{") +
            (index < (filled ?? cases) ? string.Join(", ", Numbered($"F{index}x", "int", fields)) : "") + "}")) + "}";

    // Each name Windows reserves for a device, as the suffix rule's list spells it, in the letter cases a type takes.
    public static TheoryData<string> DeviceNames => new(NativeSourceWriter.ReservedFileStems.SelectMany(device =>
        new[] { device, device[0] + device[1..].ToLowerInvariant(), device[0] + device[1..2].ToLowerInvariant() + device[2..] }).Distinct(StringComparer.Ordinal));

    // A record, an enum or a union of a device's name compiles to a class file of that name: OAHU402 alone, on the type,
    // and none of its files, nor the model that uses it, is written.
    [Theory]
    [MemberData(nameof(DeviceNames))]
    public void A_type_named_for_a_device_is_refused(string name)
    {
        foreach (var declaration in new[] { "record {Value: int}", "enum {One}", "union {Case {Value: int}}" })
        {
            var emitted = Run($"oahu 4 contract Devices\nstream 0 state Port: {name}\ntype {name} = {declaration}");

            var refused = Assert.Single(emitted.Diagnostics);
            Assert.Equal((KotlinRules.DeviceName, NativeSeverity.Error), (refused.Id, refused.Severity));
            Assert.Equal(
                $"[kotlin] contract App.IDevicesViewModel, type {name}: the Kotlin class {name}, the C# type of that name, compiles to the " +
                $"class file {name}.class, whose name before its first dot is {name.ToUpperInvariant()}, a name Windows reserves for a " +
                "device: a build on Windows may not be able to write it, as one on Windows Server 2022 could not write AUX.class; so " +
                "that a contract builds the same everywhere, the Kotlin emitter refuses each such name on every system, in any letter " +
                "case; rename the C# type",
                refused.Message);
            Assert.DoesNotContain(emitted.Files, file => file.Path.Stem is "Devices" or "DevicesScreenProvider" || file.Path.Stem.StartsWith(name, StringComparison.Ordinal));
        }
    }

    // A contract of a device's name gives a model of that name, whose class file is named so: OAHU402 alone, on the
    // contract, and neither the model nor its provider is written.
    [Theory]
    [MemberData(nameof(DeviceNames))]
    public void A_model_named_for_a_device_is_refused(string name)
    {
        var emitted = Run(($"App.I{name}", $"oahu 4 contract {name}\nstream 0 state Shown: int"), ("App.IOtherViewModel", "oahu 4 contract Other\nstream 0 state Shown: int"));

        var refused = Assert.Single(emitted.Diagnostics);
        Assert.Equal((KotlinRules.DeviceName, NativeSeverity.Error), (refused.Id, refused.Severity));
        Assert.Equal(
            $"[kotlin] contract App.I{name}: the Kotlin class {name}, the model of the C# contract interface App.I{name}, compiles to " +
            $"the class file {name}.class, whose name before its first dot is {name.ToUpperInvariant()}, a name Windows reserves for a " +
            "device: a build on Windows may not be able to write it, as one on Windows Server 2022 could not write AUX.class; so " +
            "that a contract builds the same everywhere, the Kotlin emitter refuses each such name on every system, in any letter " +
            "case; rename the contract interface",
            refused.Message);
        Assert.DoesNotContain(emitted.Files, file => file.Path.Stem.StartsWith(name, StringComparison.Ordinal));
        Assert.Contains(emitted.Files, file => file.Path.Stem == "Other");
    }

    // A name only begins with a device's, or has one only after a dollar sign, in a nested class's file, or names no file
    // of its own: an enum's entry, a field, a stream, a method or its parameter. Each is generated.
    [Fact]
    public void A_name_that_is_no_file_s_device_name_is_generated()
    {
        var emitted = Run(
            "oahu 4 contract Auxiliary\nstream 0 state Aux: Com10\nstream 1 state Con: Lpt\nstream 2 state Prn: Nul1\nstream 3 state Lpt1: Com0\n" +
            "member 0 method Nul(com1: int)\n" +
            "type Com10 = record {Aux: int, Lpt9: string}\ntype Lpt = enum {Aux, Con, Nul}\ntype Nul1 = union {Aux {Com1: int}, Prn {}}\ntype Com0 = record {Value: int}");

        Assert.Empty(emitted.Diagnostics);
        Assert.Equal(
            ["Auxiliary", "AuxiliaryScreenProvider", "Com0", "Com10", "Lpt", "Nul1"],
            emitted.Files.Select(file => file.Path.Stem).Order(StringComparer.Ordinal));
        Assert.Contains("public data class Aux(", Assert.Single(emitted.Files, file => file.Path.Stem == "Nul1").Text, StringComparison.Ordinal);
    }

    // A package with a segment of a device's name is a folder of that name: the option is refused, once, before any
    // file is planned; a segment that only begins with one is not. A package that another rule refuses is told as that
    // rule, as A_package_that_is_or_is_inside_Oahu_s_is_refused and the library tests hold for a segment aux.
    [Theory]
    [InlineData("com.aux.app", "AUX")]
    [InlineData("com.example.LPT1", "LPT1")]
    [InlineData("Nul", "NUL")]
    public void A_package_with_a_device_s_name_is_refused(string package, string device)
    {
        var emitted = Run("oahu 4 contract Home\nstream 0 state Shown: Shown\ntype Shown = record {Size: int}", package);

        var refused = Assert.Single(emitted.Diagnostics);
        Assert.Equal(NativeRules.OptionInvalid, refused.Id);
        Assert.Contains(
            $"the package has a name {device}, in some letter case, which is a folder of the generated files and of the class " +
            "files a build writes, and Windows reserves it for a device: choose a package of other names, such as the app's " +
            "application ID, com.example.app",
            refused.Message,
            StringComparison.Ordinal);
        Assert.Empty(emitted.Files);
    }

    [Fact]
    public void A_package_whose_segment_only_begins_with_a_device_s_name_is_accepted()
    {
        Assert.Empty(Run("oahu 4 contract Home\nstream 0 state Shown: int", "com.auxiliary.com10").Diagnostics);
    }

    // The part of a file's name before its first dot is compared with each device's name, with the ASCII mapping of
    // letter case; any other part is not.
    [Theory]
    [InlineData("Aux.class", "AUX")]
    [InlineData("aux.class", "AUX")]
    [InlineData("AUX.class", "AUX")]
    [InlineData("aUx.kt", "AUX")]
    [InlineData("Nul", "NUL")]
    [InlineData("com1.a.b", "COM1")]
    [InlineData("LPT0.class", "LPT0")]
    [InlineData("Aux_.kt", null)]
    [InlineData("Auxiliary.class", null)]
    [InlineData("Com10.class", null)]
    [InlineData("Com0.class", null)]
    [InlineData("Aux$Case.class", null)]
    [InlineData("Union$Aux.class", null)]
    [InlineData("AuxCodec.class", null)]
    [InlineData("AuxScreenProvider.class", null)]
    [InlineData("Model.Aux", null)]
    [InlineData("\u0131ux.class", null)]
    public void A_file_s_device_name_is_its_name_before_its_first_dot(string file, string? device)
    {
        Assert.Equal(device, KotlinClassFiles.DeviceName(file));
    }

    [Fact]
    public void A_contract_with_no_types_plans_its_model_alone()
    {
        var emitted = Run(EmitContextTests.Board);

        Assert.Empty(emitted.Diagnostics);
        Assert.Equal(["com/adamessenmacher/oahu/screens/BoardScreenProvider.kt", "com/example/app/Board.kt"], emitted.Files.Select(file => file.Path.Relative));
    }

    /// <summary>The screen providers a run emits, in the fixed package, and the rest of its files.</summary>
    internal static (List<OutputFile> Providers, List<OutputFile> Others) Split(Emitted emitted)
    {
        var providers = emitted.Files.Where(file => file.Path.Relative.StartsWith("com/adamessenmacher/oahu/screens/", StringComparison.Ordinal)).ToList();
        return (providers, emitted.Files.Except(providers).ToList());
    }

    private static Emitted Run(string signature, string package = "com.example.app") => Run(package, ("App.I" + Contract(signature) + "ViewModel", signature));

    private static Emitted Run(params (string FullName, string Signature)[] contracts) => Run("com.example.app", contracts);

    private static Emitted Run(string package, params (string FullName, string Signature)[] contracts) =>
        Resolved(EmitContext.Run(new KotlinEmitter(), EmitContextTests.Set(contracts), new Dictionary<string, string> { [KotlinEmitter.PackageOption] = package }, TestContext.Current.CancellationToken));

    // Contracts given to the emitter as their signatures parse, with none of the rules the set checks.
    internal static Emitted Unchecked(params (string FullName, string Signature)[] contracts) => Unchecked("com.example.app", contracts);

    internal static Emitted Unchecked(string package, params (string FullName, string Signature)[] contracts)
    {
        var set = new ContractSet(
            ImmutableArray.Create("App.dll"),
            contracts.Select(contract => new SetContract(
                new StampedContract(contract.FullName, "App", contract.Signature, ContractSignature.Parse(contract.Signature).Model!),
                ImmutableArray.Create("App.dll"))).ToImmutableArray(),
            ImmutableArray<NativeDiagnostic>.Empty);
        return Resolved(EmitContext.Run(new KotlinEmitter(), set, new Dictionary<string, string> { [KotlinEmitter.PackageOption] = package }, TestContext.Current.CancellationToken));
    }

    // Every file of every run the tests make writes no name alone that it neither declares nor imports and its package
    // does not generate, as the checked-in files do not: so every text a test expects is held to it too. A run that
    // fails writes nothing, but its planned files are held to it as well, unless a path rule refused one: then the
    // files it plans may name a type whose own file that rule refused. A type that any other rule refused, which its
    // diagnostic names, has no file either, so its name and its codec's count as its package's: a planned file may
    // still name them, and every other name of every planned file is still held to the scan.
    private static readonly HashSet<string> PathRules = [EmitRules.StemTooLong, EmitRules.PathCollision, EmitRules.UnusablePath];

    private static Emitted Resolved(Emitted emitted)
    {
        if (emitted.Diagnostics.Any(diagnostic => PathRules.Contains(diagnostic.Id)))
            return emitted;
        var refused = RefusedNames(emitted);
        foreach (var folder in emitted.Files.GroupBy(file => Path.GetDirectoryName(file.Path.Relative)))
        {
            var package = new HashSet<string>(KotlinConformanceSourcesTests.PackageNames(folder.Select(file => file.Path.Relative)), StringComparer.Ordinal);
            package.UnionWith(refused);
            Assert.All(folder, file => Assert.Empty(KotlinConformanceSourcesTests.UnresolvedNames(file.Text, package).Select(name => $"{file.Path.Relative}: {name}")));
        }

        return emitted;
    }

    // The names of each type a diagnostic is about, as its message starts "[kotlin] contract App.I…, type T", and of
    // the type's codec: whichever rule it is, the type it names is not generated.
    internal static IReadOnlySet<string> RefusedNames(Emitted emitted) =>
        emitted.Diagnostics
            .Select(diagnostic => Regex.Match(diagnostic.Message, @"^\[kotlin\] contract [^,:]+, type (\w+)[,:]"))
            .Where(match => match.Success)
            .SelectMany(match => new[] { match.Groups[1].Value, match.Groups[1].Value + "Codec" })
            .ToHashSet(StringComparer.Ordinal);

    private static string Contract(string signature) => signature.Split('\n')[0]["oahu 4 contract ".Length..];

    private static string Vector(string name) =>
        System.IO.File.ReadAllText(System.IO.Path.Combine(SignatureTexts.VectorsDirectory, name, "signature.txt")).TrimEnd('\n');

    private static string File(Emitted emitted, string type) =>
        Assert.Single(emitted.Files, file => file.Path.Stem == type).Text;

    // The text after the imports.
    private static string Body(string text) => text[(text.LastIndexOf("\nimport ", StringComparison.Ordinal) + 1)..].Split('\n', 2)[1][1..];
}

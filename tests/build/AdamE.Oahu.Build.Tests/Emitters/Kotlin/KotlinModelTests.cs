using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Analyzers.Tests;
using AdamE.Oahu.Build.Emitters.Kotlin;
using Xunit;

namespace AdamE.Oahu.Build.Tests.Emitters.Kotlin;

public sealed class KotlinModelTests
{
    [Fact]
    public void A_model_is_a_class_of_the_port_that_opens_one_connection()
    {
        var text = Model(Run(EmitContextTests.Board), "Board");

        Assert.Contains("\npublic class Board(port: OahuPort) {\n    private val _connection: OahuConnection = OahuConnection(port)\n", text, StringComparison.Ordinal);
        Assert.Contains("\n    public fun _close() {\n        _connection.close()\n    }\n", text, StringComparison.Ordinal);
        Assert.Contains("\n// oahu 1 contract Board\n// stream 0 state Title: string\n@file:OptIn(OahuGeneratedApi::class)\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_state_is_a_val_of_snapshot_state_its_replay_starts()
    {
        var text = Model(Run(EmitContextTests.Board), "Board");

        Assert.Contains("\n    public val title: String by _Value<String>(_connection, 0) { _reader -> _reader.readString() }\n", text, StringComparison.Ordinal);
        Assert.Contains("connection.openSubscription(stream, read, accept, requiresReplay = true) { _value, _ -> state.value = _value }", text, StringComparison.Ordinal);
        Assert.Contains("state = mutableStateOf(_value)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("_Editable", text, StringComparison.Ordinal);
        Assert.DoesNotContain("_Rows", text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_editable_is_a_var_whose_setter_proposes_through_its_edit()
    {
        var text = Model(Run(Vector("edits-in-declaration-order")), "RenameViewModel");

        Assert.Contains("\n    public var title: String by _Editable<String>(_connection, 0, 1, { _reader -> _reader.readString() }) { _writer, _value -> _writer.writeString(_value) }\n", text, StringComparison.Ordinal);
        Assert.Contains("\n    public var count: Int by _Editable<Int>(_connection, 2, 3, { _reader -> _reader.readInt() }) { _writer, _value -> _writer.writeInt(_value) }\n", text, StringComparison.Ordinal);
        Assert.Contains("private val propose = connection.bindEdit(stream, member, write)", text, StringComparison.Ordinal);
        Assert.Contains(
            "An edit made while another message is being applied, such as from code that runs when a value changes, settles " +
            "before the edit call returns, but the settled value is applied after the current apply, like any message that " +
            "arrives then: until that apply finishes, the editable still gives the old settled value.",
            text.Replace("\n     * ", " ", StringComparison.Ordinal),
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_method_calls_its_member_number_with_its_value()
    {
        var text = Model(Run(Vector("edits-in-declaration-order")), "RenameViewModel");

        // A void method has run when the call returns, and a Task method may still be running: the doc promises neither.
        Assert.Contains(
            "\n    /** Calls Save on the view model without waiting for asynchronous work to finish. */\n    public fun save() {\n        _connection.call(0)\n    }\n",
            text,
            StringComparison.Ordinal);
        Assert.Contains("\n    public fun load() {\n        _connection.call(2)\n    }\n", text, StringComparison.Ordinal);
        Assert.Contains("\n    public fun rename(name: String) {\n        _connection.call(4) { _writer -> _writer.writeString(name) }\n    }\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Events_are_a_flow_and_unit_events_read_no_bytes()
    {
        var text = Model(Run(Vector("every-value-kind")), "KindsViewModel");

        Assert.Contains("\n    public val pinged: Flow<Unit> = _connection.subscribeEvents(1) { }\n", text, StringComparison.Ordinal);
        Assert.Contains("\n    public val origin: Point? by _Value<Point?>(_connection, 2) { _reader -> _reader.readNullable { PointCodec.read(_reader) } }\n", text, StringComparison.Ordinal);
        Assert.Contains(
            "\n    public fun set(values: List<Everything?>?) {\n        _connection.call(0) { _writer -> _writer.writeNullable(values) { _, _item1 -> _writer.writeList(_item1) { _, _item2 -> _writer.writeNullable(_item2) { _, _item3 -> EverythingCodec.write(_writer, _item3) } } } }\n    }\n",
            text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_keyed_list_is_a_val_of_its_rows_by_their_key()
    {
        var text = Model(Run(Vector("keyed-lists-and-unions")), "BoardViewModel");

        Assert.Contains("\n    public val tasks: List<TaskRow> by _Rows<TaskRow>(_connection, 0, { _row -> _row.key }) { _reader -> TaskRowCodec.read(_reader) }\n", text, StringComparison.Ordinal);
        Assert.Contains("\n    public val board: List<BoardRow> by _Rows<BoardRow>(_connection, 1, { _row -> _row.key }) { _reader -> BoardRowCodec.read(_reader) }\n", text, StringComparison.Ordinal);
        Assert.Contains("val rows = connection.subscribeKeyedList(stream, keyOf, read) { _, _rows -> if (::state.isInitialized) state.value = _rows }", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_duration_is_read_and_written_by_the_model_s_own_helpers()
    {
        var text = Model(Run("oahu 1 contract Timer\nstream 0 editable Left: duration\nmember 0 edit Left: stream 0"), "Timer");

        Assert.Contains("{ _reader -> _readDuration(_reader) }) { _writer, _value -> _writeDuration(_writer, _value) }", text, StringComparison.Ordinal);
        Assert.Contains("\n    private fun _readDuration(_reader: OahuReader): Duration {\n", text, StringComparison.Ordinal);
        Assert.Contains("\n    private fun _writeDuration(_writer: OahuWriter, value: Duration) {\n", text, StringComparison.Ordinal);
    }

    // A property named class has the getter getClass(), which every JVM object has, and is reported, as the next test
    // shows; its method and its parameter are tested here alone.
    [Theory]
    [MemberData(nameof(KotlinEmitterTests.EveryKeyword), MemberType = typeof(KotlinEmitterTests))]
    public void A_member_named_as_a_keyword_is_escaped_only_for_a_hard_one(string keyword)
    {
        var name = char.ToUpperInvariant(keyword[0]) + keyword[1..];
        var spelled = KotlinEmitterTests.HardKeywords.Contains(keyword) ? $"`{keyword}`" : keyword;
        var state = keyword == "class" ? "Other" : name;
        var emitted = Run(
            $"oahu 1 contract Words\nstream 0 state {state}: int\nmember 0 method {name}x({keyword}: int)");

        Assert.Empty(emitted.Diagnostics);
        var text = Model(emitted, "Words");
        Assert.Contains($"\n    public val {(keyword == "class" ? "other" : spelled)}: Int by _Value<Int>(", text, StringComparison.Ordinal);
        Assert.Contains($"\n    public fun {keyword}x({spelled}: Int) {{\n        _connection.call(0) {{ _writer -> _writer.writeInt({spelled}) }}\n", text, StringComparison.Ordinal);
    }

    // Kotlin's getter and setter names, as javap shows the compiler gives them.
    [Theory]
    [InlineData("title", "getTitle", "setTitle")]
    [InlineData("isOpen", "isOpen", "setOpen")]
    [InlineData("is2", "is2", "set2")]
    [InlineData("is_x", "is_x", "set_x")]
    [InlineData("isopen", "getIsopen", "setIsopen")]
    [InlineData("is", "getIs", "setIs")]
    [InlineData("xCoord", "getXCoord", "setXCoord")]
    public void A_property_s_JVM_accessors_are_named_as_Kotlin_names_them(string property, string getter, string setter)
    {
        Assert.Equal(getter, KotlinNames.Getter(property));
        Assert.Equal(setter, KotlinNames.Setter(property));
    }

    // A state's getter is getTitle() on the JVM, as is a method GetTitle: the class file cannot have both.
    [Theory]
    [InlineData("state Title: string", "GetTitle()", "getTitle", "Title")]
    [InlineData("editable Title: string", "SetTitle(title: string)", "setTitle", "Title")]
    [InlineData("editable IsOpen: bool", "SetOpen()", "setOpen", "IsOpen")]
    [InlineData("state IsOpen: bool", "IsOpen2()", null, null)]
    public void A_method_named_as_a_stream_s_JVM_accessor_is_a_clash_of_names(string stream, string method, string? jvm, string? origin)
    {
        var edit = stream.StartsWith("editable", StringComparison.Ordinal) ? "member 0 edit " + stream.Split(' ')[1].TrimEnd(':') + ": stream 0\nmember 1" : "member 0";
        var emitted = Run($"oahu 1 contract Screen\nstream 0 {stream}\n{edit} method {method}");

        if (jvm is null)
        {
            Assert.Empty(emitted.Diagnostics);
            return;
        }

        Assert.DoesNotContain(emitted.Files, file => file.Path.Stem == "Screen");
        var clash = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.NameClash, clash.Id);
        Assert.Equal(
            $"[kotlin] contract App.IScreenViewModel, {method.Split('(')[0]}: the generated name {jvm} is, in the JVM methods of com.example.app.Screen, the name {jvm} too, generated for contract App.IScreenViewModel, {origin}",
            clash.Message);
    }

    // Every JVM object has these methods, and a model's class file cannot declare one again with other meaning.
    [Theory]
    [InlineData("state Class: string", "getClass", "Class")]
    [InlineData("method ToString()", "toString", "ToString")]
    [InlineData("method HashCode()", "hashCode", "HashCode")]
    [InlineData("method Equals(other: string)", "equals", "Equals")]
    [InlineData("method Wait()", "wait", "Wait")]
    [InlineData("method Notify()", "notify", "Notify")]
    [InlineData("method NotifyAll()", "notifyAll", "NotifyAll")]
    [InlineData("method Finalize()", "finalize", "Finalize")]
    [InlineData("method Clone()", "clone", "Clone")]
    [InlineData("method GetClass()", "getClass", "GetClass")]
    public void A_member_named_as_a_method_of_every_JVM_object_is_reserved(string member, string jvm, string origin)
    {
        var line = member.StartsWith("state", StringComparison.Ordinal) ? $"stream 0 {member}" : $"member 0 {member}";
        var emitted = Run($"oahu 1 contract Screen\n{line}");

        Assert.Empty(emitted.Files);
        var reserved = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.ReservedName, reserved.Id);
        Assert.Equal($"[kotlin] contract App.IScreenViewModel, {origin}: the generated name {jvm} is reserved in the JVM methods of com.example.app.Screen", reserved.Message);
    }

    // The contracts' rules refuse a type named as its contract, and the emitter does not rely on them.
    [Fact]
    public void A_model_named_as_a_type_in_other_letter_case_is_a_clash_and_not_generated()
    {
        var emitted = KotlinEmitterTests.Unchecked(("App.IClockViewModel", "oahu 1 contract Clock\nstream 0 state Now: CLOCK\ntype CLOCK = record {Hour: int}"));

        Assert.Equal(["com/example/app/CLOCK.kt"], emitted.Files.Select(file => file.Path.Relative));
        var clash = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.NameClash, clash.Id);
        Assert.Equal(
            "[kotlin] contract App.IClockViewModel: the generated name Clock is, in package com.example.app, the name CLOCK too, generated for contract App.IClockViewModel, type CLOCK",
            clash.Message);
    }

    [Fact]
    public void A_model_whose_type_is_not_generated_is_not_generated()
    {
        var emitted = Run("oahu 1 contract Steps\nstream 0 state Mode: Mode\ntype Mode = enum {name}");

        Assert.Empty(emitted.Files);
        Assert.Equal(EmitRules.ReservedName, Assert.Single(emitted.Diagnostics).Id);
    }

    // The contracts' rules refuse two streams or methods whose names differ in letter case alone (OAHU018), and the
    // emitter does not rely on them: the second member's own name clashes, and it declares nothing more, neither its
    // getter, setter or JVM method nor its parameter, so one clash is one diagnostic.
    [Theory]
    [InlineData("stream 0 editable Title: string\nstream 1 editable title: string\nmember 0 edit Title: stream 0\nmember 1 edit title: stream 1", "title", "Title")]
    [InlineData("member 0 method Save(a: int)\nmember 1 method save(a: int)", "save", "Save")]
    public void Two_members_of_one_Kotlin_name_are_one_clash(string lines, string second, string first)
    {
        var emitted = KotlinEmitterTests.Unchecked(("App.IScreenViewModel", $"oahu 1 contract Screen\n{lines}"));

        Assert.Empty(emitted.Files);
        var clash = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.NameClash, clash.Id);
        Assert.Equal(
            $"[kotlin] contract App.IScreenViewModel, {second}: the generated name {second.ToLowerInvariant()} is, in model com.example.app.Screen, the name {first.ToLowerInvariant()} too, generated for contract App.IScreenViewModel, {first}",
            clash.Message);
    }

    // Two contracts' types of one name and other lines are a clash, and the second is not generated: neither is a
    // model of that contract, which would read its stream with the first type's codec.
    [Fact]
    public void A_model_whose_type_lost_a_clash_is_not_generated()
    {
        var emitted = KotlinEmitterTests.Unchecked(
            ("App.IOneViewModel", "oahu 1 contract One\nstream 0 state Where: Point\ntype Point = record {X: int}"),
            ("App.ITwoViewModel", "oahu 1 contract Two\nstream 0 state Where: Point\ntype Point = record {X: int, Y: int}"));

        Assert.Equal(["com/example/app/One.kt", "com/example/app/Point.kt"], emitted.Files.Select(file => file.Path.Relative));
        Assert.Equal(EmitRules.NameClash, Assert.Single(emitted.Diagnostics).Id);
    }

    // A model of events and methods alone writes no holder and no duration helper, and imports nothing it does not use.
    [Fact]
    public void A_model_of_events_and_methods_alone_imports_only_what_it_uses()
    {
        var text = Model(Run("oahu 1 contract Feed\nstream 0 events Said: string\nmember 0 method Say(text: string)\nmember 1 method Stop()"), "Feed");

        Assert.Empty(KotlinConformanceSourcesTests.UnusedImports(text));
        Assert.DoesNotContain("import com.adamessenmacher.oahu.runtime.OahuReader", text, StringComparison.Ordinal);
        Assert.DoesNotContain("KProperty", text, StringComparison.Ordinal);
    }

    private static string Model(Emitted emitted, string name)
    {
        Assert.Empty(emitted.Diagnostics);
        return Assert.Single(emitted.Files, file => file.Path.Stem == name).Text;
    }

    private static Emitted Run(string signature) =>
        EmitContext.Run(
            new KotlinEmitter(),
            EmitContextTests.Set(("App.I" + signature.Split('\n')[0]["oahu 1 contract ".Length..].Replace("ViewModel", "", StringComparison.Ordinal) + "ViewModel", signature)),
            KotlinEmitterTests.App,
            TestContext.Current.CancellationToken);

    private static string Vector(string name) =>
        File.ReadAllText(Path.Combine(SignatureTexts.VectorsDirectory, name, "signature.txt")).TrimEnd('\n');
}

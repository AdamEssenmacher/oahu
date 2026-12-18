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
        Assert.Contains("\n// oahu 4 contract Board\n// stream 0 state Title: string\n@file:OptIn(OahuGeneratedApi::class)\n", text, StringComparison.Ordinal);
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
            $"oahu 4 contract Words\nstream 0 state {state}: int\nmember 0 method {name}x({keyword}: int)");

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

    // A Task method has two functions of its parameter: the one a void method has, unchanged, and a suspend awaitX, which
    // runs the member awaited; a void method has no awaitX.
    [Fact]
    public void A_Task_method_has_a_suspend_form_that_runs_its_member_awaited()
    {
        var text = Model(Run("oahu 4 contract Feed\nstream 0 state Busy: bool\nmember 0 method Refresh() task\nmember 1 method Search(text: string) task\nmember 2 method Stop()"), "Feed");

        Assert.Contains(
            "\n    /** Calls Refresh on the view model without waiting for asynchronous work to finish. */\n    public fun refresh() {\n        _connection.call(0)\n    }\n\n" +
            "    /**\n" +
            "     * Calls Refresh on the view model and waits until this call's work has ended, whatever its outcome, or until the\n" +
            "     * screen closes. It returns no value and says nothing of the outcome, which the model's streams carry. On the UI\n" +
            "     * thread.\n" +
            "     *\n" +
            "     * Cancelling the coroutine does not end the wait: the cancel is sent if the call is still waiting then, a C# method\n" +
            "     * that takes a token sees it, and the call throws the coroutine's CancellationException once the work has ended or\n" +
            "     * the screen has closed.\n" +
            "     */\n" +
            "    public suspend fun awaitRefresh() {\n        _connection.callAwaited(0)\n    }\n",
            text,
            StringComparison.Ordinal);
        Assert.Contains("\n    public fun search(text: String) {\n        _connection.call(1) { _writer -> _writer.writeString(text) }\n    }\n", text, StringComparison.Ordinal);
        Assert.Contains("\n    public suspend fun awaitSearch(text: String) {\n        _connection.callAwaited(1) { _writer -> _writer.writeString(text) }\n    }\n", text, StringComparison.Ordinal);
        Assert.Contains("\n    public fun stop() {\n        _connection.call(2)\n    }\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("awaitStop", text, StringComparison.Ordinal);
        Assert.Equal(2, text.Split("suspend fun").Length - 1);
        // The preview's one handler answers both forms, and awaiting returns once it has run.
        Assert.Contains("/** Answers each call of Refresh with handler. awaitRefresh returns once the handler has run. */", text, StringComparison.Ordinal);
        Assert.Contains("/** Answers each call of Stop with handler. */", text, StringComparison.Ordinal);
        Assert.Empty(KotlinConformanceSourcesTests.UnusedImports(text));
    }

    // The suspend form is await and the contract's name with its first letter in upper case, as a preview's on is.
    [Theory]
    [InlineData("Save", "awaitSave")]
    [InlineData("save", "awaitSave")]
    [InlineData("URLLoad", "awaitURLLoad")]
    [InlineData("x", "awaitX")]
    [InlineData("Fun", "awaitFun")]
    public void A_suspend_form_s_name_is_await_and_the_capitalized_name(string method, string expected)
    {
        Assert.Equal(expected, KotlinModel.AwaitedName(method));
        var text = Model(Run($"oahu 4 contract Feed\nmember 0 method {method}() task"), "Feed");
        Assert.Contains($"\n    public suspend fun {expected}() {{\n", text, StringComparison.Ordinal);
    }

    // A stream or a method of the model named as a Task method's suspend form is a clash, told on the Task method, whose
    // form is declared after every name of the contract, and the model is not generated. Kotlin would compile some of
    // these: a property beside a function of its name, and an overload of other parameters, awaitSave(times: Int)
    // beside a suspend awaitSave(); C# and Swift have no awaitSave, so the contracts' rules see two names. Kotlin refuses
    // a function beside a suspend function of the same parameters. Letter case: AWAITSave is awaitSave in lower camel
    // case, and AwaitURLLoad awaitURLLoad, so each clashes; Await_Save and AwaitSAVE are other names, which compile.
    [Theory]
    [InlineData("Save()", "member 1 method AwaitSave()", "awaitSave", "AwaitSave")]
    [InlineData("Save()", "member 1 method AwaitSave() task", "awaitSave", "AwaitSave")]
    [InlineData("Save()", "member 1 method AwaitSave(times: int)", "awaitSave", "AwaitSave")]
    [InlineData("Save(times: int)", "member 1 method AwaitSave()", "awaitSave", "AwaitSave")]
    [InlineData("Save()", "member 1 method AWAITSave()", "awaitSave", "AWAITSave")]
    [InlineData("save()", "member 1 method AwaitSave()", "awaitSave", "AwaitSave")]
    [InlineData("URLLoad()", "member 1 method AwaitURLLoad()", "awaitURLLoad", "AwaitURLLoad")]
    [InlineData("Save()", "stream 0 state AwaitSave: int", "awaitSave", "AwaitSave")]
    [InlineData("Save()", "stream 0 events AwaitSave: unit", "awaitSave", "AwaitSave")]
    [InlineData("Save()", "stream 0 list AwaitSave: Row", "awaitSave", "AwaitSave")]
    [InlineData("Save()", "stream 0 editable AwaitSave: string\nmember 1 edit AwaitSave: stream 0", "awaitSave", "AwaitSave")]
    [InlineData("Save()", "member 1 method Await_Save()", null, null)]
    [InlineData("Save()", "member 1 method AwaitSAVE()", null, null)]
    [InlineData("Save()", "stream 0 state AwaitSaved: int", null, null)]
    public void A_name_of_a_Task_method_s_suspend_form_is_a_clash_on_the_Task_method(string task, string other, string? clash, string? origin)
    {
        var lines = other.Split('\n');
        var stream = lines[0].StartsWith("stream", StringComparison.Ordinal) ? lines[0] + "\n" : "";
        var members = string.Join("", lines.Where(line => line.StartsWith("member", StringComparison.Ordinal)).Select(line => "\n" + line));
        var row = other.Contains(" list ", StringComparison.Ordinal) ? "\ntype Row = keyed record {Key: string}" : "";
        var emitted = KotlinEmitterTests.Unchecked(("App.IScreenViewModel", $"oahu 4 contract Screen\n{stream}member 0 method {task} task{members}{row}"));

        if (clash is null)
        {
            Assert.Empty(emitted.Diagnostics);
            Assert.Contains(emitted.Files, file => file.Path.Stem == "Screen");
            return;
        }

        Assert.DoesNotContain(emitted.Files, file => file.Path.Stem == "Screen");
        var diagnostic = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.NameClash, diagnostic.Id);
        var name = task.Split('(')[0];
        Assert.Equal(
            $"[kotlin] contract App.IScreenViewModel, {name}: the name {clash} of the suspend form of method {name} is, in model com.example.app.Screen, " +
            $"the name {clash} too, generated for contract App.IScreenViewModel, {origin}",
            diagnostic.Message);
    }

    // A Task method whose own name clashes declares no suspend form, so that one clash is one diagnostic.
    [Fact]
    public void A_Task_method_whose_name_clashes_declares_no_suspend_form()
    {
        var emitted = KotlinEmitterTests.Unchecked(("App.IScreenViewModel", "oahu 4 contract Screen\nmember 0 method Save() task\nmember 1 method save() task"));

        Assert.Empty(emitted.Files);
        Assert.Equal(
            "[kotlin] contract App.IScreenViewModel, save: the generated name save is, in model com.example.app.Screen, the name save too, generated for contract App.IScreenViewModel, Save",
            Assert.Single(emitted.Diagnostics).Message);
    }

    // A Task method GetTitle whose JVM method clashes with a state Title's getter is told once: its suspend form
    // awaitGetTitle, which a method AwaitGetTitle would clash with too, is not declared.
    [Fact]
    public void A_Task_method_whose_JVM_name_clashes_declares_no_suspend_form()
    {
        var emitted = KotlinEmitterTests.Unchecked(("App.IScreenViewModel",
            "oahu 4 contract Screen\nstream 0 state Title: string\nmember 0 method GetTitle() task\nmember 1 method AwaitGetTitle()"));

        Assert.DoesNotContain(emitted.Files, file => file.Path.Stem == "Screen");
        Assert.Equal(
            "[kotlin] contract App.IScreenViewModel, GetTitle: the generated name getTitle is, in the JVM methods of com.example.app.Screen, the name getTitle too, generated for contract App.IScreenViewModel, Title",
            Assert.Single(emitted.Diagnostics).Message);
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
        var emitted = Run($"oahu 4 contract Screen\nstream 0 {stream}\n{edit} method {method}");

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

    // Two streams whose accessors are one JVM method: Kotlin names an editable IsOpen's setter setOpen, as it does an
    // editable Open's. Their getters, isOpen and getOpen, differ, so two states of those names are no clash.
    [Theory]
    [InlineData("editable", "setOpen")]
    [InlineData("state", null)]
    public void Two_streams_whose_accessors_are_one_JVM_method_are_a_clash_of_names(string kind, string? jvm)
    {
        var edits = kind == "editable" ? "\nmember 0 edit IsOpen: stream 0\nmember 1 edit Open: stream 1" : "";
        var emitted = Run($"oahu 4 contract Screen\nstream 0 {kind} IsOpen: bool\nstream 1 {kind} Open: bool{edits}");

        if (jvm is null)
        {
            Assert.Empty(emitted.Diagnostics);
            return;
        }

        Assert.DoesNotContain(emitted.Files, file => file.Path.Stem == "Screen");
        var clash = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.NameClash, clash.Id);
        Assert.Equal(
            $"[kotlin] contract App.IScreenViewModel, Open: the generated name {jvm} is, in the JVM methods of com.example.app.Screen, the name {jvm} too, generated for contract App.IScreenViewModel, IsOpen",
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
        var emitted = Run($"oahu 4 contract Screen\n{line}");

        Assert.Empty(emitted.Files);
        var reserved = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.ReservedName, reserved.Id);
        Assert.Equal($"[kotlin] contract App.IScreenViewModel, {origin}: the generated name {jvm} is reserved in the JVM methods of com.example.app.Screen", reserved.Message);
    }

    // The contracts' rules refuse a type named as its contract, and the emitter does not rely on them.
    [Fact]
    public void A_model_named_as_a_type_in_other_letter_case_is_a_clash_and_not_generated()
    {
        var emitted = KotlinEmitterTests.Unchecked(("App.IClockViewModel", "oahu 4 contract Clock\nstream 0 state Now: CLOCK\ntype CLOCK = record {Hour: int}"));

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
        var emitted = Run("oahu 4 contract Steps\nstream 0 state Mode: Mode\ntype Mode = enum {name}");

        Assert.Empty(emitted.Files);
        Assert.Equal(EmitRules.ReservedName, Assert.Single(emitted.Diagnostics).Id);
    }

    [Fact]
    public void The_companion_builds_a_model_over_a_preview_port_that_configure_seeds()
    {
        var text = Model(Run(EmitContextTests.Board), "Board");

        Assert.Contains(
            "\n    public companion object {\n" +
            "        /**\n",
            text,
            StringComparison.Ordinal);
        Assert.Contains(
            "        public fun preview(configure: Preview.() -> Unit): Board {\n" +
            "            val _port = OahuPreviewPort()\n" +
            "            Preview(_port).configure()\n" +
            "            return Board(_port)\n" +
            "        }\n",
            text,
            StringComparison.Ordinal);
        Assert.Contains("\n    public class Preview internal constructor(private val _port: OahuPreviewPort) {\n", text, StringComparison.Ordinal);
        Assert.Contains("\n        public fun setTitle(value: String) {\n            _port.setState(0) { _writer -> _writer.writeString(value) }\n        }\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_preview_answers_an_editable_s_edit_on_its_member_and_stream()
    {
        var text = Model(Run(Vector("edits-in-declaration-order")), "RenameViewModel");

        Assert.Contains(
            "\n        public fun onCount(settle: (Int) -> Int) {\n" +
            "            _port.onEdit(3, 2, { _reader -> _reader.readInt() }, { _writer, _value -> _writer.writeInt(_value) }, settle)\n" +
            "        }\n",
            text,
            StringComparison.Ordinal);
        Assert.Contains("\n        public fun onSave(handler: () -> Unit) {\n            _port.onMethod(0) { { handler() } }\n        }\n", text, StringComparison.Ordinal);
        Assert.Contains(
            "\n        public fun onRename(handler: (String) -> Unit) {\n" +
            "            _port.onMethod(4) { _reader ->\n" +
            "                val _value = _reader.readString()\n" +
            "                val _action: () -> Unit = { handler(_value) }\n" +
            "                _action\n" +
            "            }\n" +
            "        }\n",
            text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_preview_raises_events_and_sets_a_keyed_list_s_rows()
    {
        var kinds = Model(Run(Vector("every-value-kind")), "KindsViewModel");
        var board = Model(Run(Vector("keyed-lists-and-unions")), "BoardViewModel");

        Assert.Contains("\n        public fun emitPinged() {\n            _port.publish(1) { }\n        }\n", kinds, StringComparison.Ordinal);
        Assert.Contains(
            "\n        public fun setTasks(rows: List<TaskRow>) {\n" +
            "            _port.setList(0, rows, { _row -> _row.key }, { _reader -> TaskRowCodec.read(_reader) }) { _writer, _row -> TaskRowCodec.write(_writer, _row) }\n" +
            "        }\n",
            board,
            StringComparison.Ordinal);
    }

    // A keyed list's preview changes its rows by a batch of operations, on the list's stream, with the runtime's ListOp.
    [Fact]
    public void A_preview_updates_a_keyed_list_by_a_batch_of_operations_on_its_stream()
    {
        var board = Model(Run(Vector("keyed-lists-and-unions")), "BoardViewModel");
        var second = Model(Run("oahu 4 contract Screen\nstream 0 state Title: string\nstream 1 list Rows: Row\ntype Row = keyed record {Key: string}"), "Screen");

        Assert.Contains("\nimport com.adamessenmacher.oahu.runtime.ListOp\n", board, StringComparison.Ordinal);
        Assert.Contains(
            "/**\n         * Changes the keyed list Tasks by one batch of operations, checked against its rows as a device checks a batch: one " +
            "that breaks a rule throws and leaves the rows unchanged. Seed the rows with setTasks first. Once the model is built and " +
            "collects the list, the batch is delivered to it.\n         */\n        public fun updateTasks(",
            board.Replace("\n         * ", " ", StringComparison.Ordinal).Replace("/** ", "/**\n         * ", StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.Contains(
            "\n        public fun updateTasks(operations: List<ListOp<TaskRow>>) {\n" +
            "            _port.updateList(0, operations)\n" +
            "        }\n",
            board,
            StringComparison.Ordinal);
        Assert.Contains("\n        public fun updateRows(operations: List<ListOp<Row>>) {\n            _port.updateList(1, operations)\n", second, StringComparison.Ordinal);
    }

    // A contract's type named ListOp keeps its name; the model's file imports the runtime's under an alias.
    [Fact]
    public void A_type_named_ListOp_is_the_contract_s_and_the_runtime_s_is_imported_under_an_alias()
    {
        var text = Model(
            Run("oahu 4 contract Screen\nstream 0 state Last: ListOp\nstream 1 list Rows: Row\ntype ListOp = record {Size: int}\ntype Row = keyed record {Key: string}"),
            "Screen");

        Assert.Contains("\nimport com.adamessenmacher.oahu.runtime.ListOp as RuntimeListOp\n", text, StringComparison.Ordinal);
        Assert.Contains("\n        public fun updateRows(operations: List<RuntimeListOp<Row>>) {\n", text, StringComparison.Ordinal);
        Assert.Contains("\n        public fun setLast(value: ListOp) {\n", text, StringComparison.Ordinal);
    }

    // A duration's helpers are in the companion object, where the model and its preview both reach them.
    [Fact]
    public void A_duration_s_helpers_are_in_the_companion_object()
    {
        var text = Model(Run("oahu 4 contract Timer\nstream 0 editable Left: duration\nmember 0 edit Left: stream 0"), "Timer");

        var companion = text[text.IndexOf("\n    public companion object {\n", StringComparison.Ordinal)..text.IndexOf("\n    public class Preview ", StringComparison.Ordinal)];
        Assert.Contains("\n        private fun _readDuration(_reader: OahuReader): Duration {\n", companion, StringComparison.Ordinal);
        Assert.Contains("\n        private fun _writeDuration(_writer: OahuWriter, value: Duration) {\n", companion, StringComparison.Ordinal);
        Assert.Contains("{ _reader -> _readDuration(_reader) }) { _writer, _value -> _writeDuration(_writer, _value) }", text, StringComparison.Ordinal);
        Assert.Contains("_port.setState(0) { _writer -> _writeDuration(_writer, value) }", text, StringComparison.Ordinal);
    }

    // A day and a time of day are read and written by the runtime's own calls, with no helper.
    [Fact]
    public void A_day_and_a_time_of_day_are_the_runtime_s_reads_and_writes()
    {
        var text = Model(Run("oahu 4 contract Booking\nstream 0 editable On: day\nmember 0 edit On: stream 0\nmember 1 method Open(at: time?)"), "Booking");

        Assert.Contains("\nimport java.time.LocalDate\nimport java.time.LocalTime\n", text, StringComparison.Ordinal);
        Assert.Contains("{ _reader -> _reader.readDay() }) { _writer, _value -> _writer.writeDay(_value) }", text, StringComparison.Ordinal);
        Assert.Contains("_port.setState(0) { _writer -> _writer.writeDay(value) }", text, StringComparison.Ordinal);
        Assert.Contains("_writer.writeNullable(at) { _, _item1 -> _writer.writeTime(_item1) }", text, StringComparison.Ordinal);
        Assert.DoesNotContain("_readDuration", text, StringComparison.Ordinal);
    }

    // The nested classes Preview and Companion hide a type of the package of their names in the model's class.
    [Fact]
    public void A_type_named_as_a_nested_class_of_the_model_is_imported_under_an_alias()
    {
        var text = Model(
            Run("oahu 4 contract Screen\nstream 0 state Shown: Preview\nstream 1 state Kind: Companion\ntype Preview = record {Size: int}\ntype Companion = enum {One}"),
            "Screen");

        Assert.Contains("\nimport com.example.app.Companion as AppCompanion\n", text, StringComparison.Ordinal);
        Assert.Contains("\nimport com.example.app.Preview as AppPreview\n", text, StringComparison.Ordinal);
        Assert.Contains("\n    public val shown: AppPreview by _Value<AppPreview>(_connection, 0) { _reader -> PreviewCodec.read(_reader) }\n", text, StringComparison.Ordinal);
        Assert.Contains("\n        public fun setKind(value: AppCompanion) {\n", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("state Title: string", "setTitle")]
    [InlineData("events Saved: unit", "emitSaved")]
    [InlineData("list Rows: Row", "setRows updateRows")]
    public void A_preview_s_function_is_its_prefix_and_the_contract_s_name(string stream, string expected)
    {
        var row = stream.Contains("Row", StringComparison.Ordinal) ? "\ntype Row = keyed record {Key: string}" : "";
        var (model, problem) = ContractSignature.Parse($"oahu 4 contract Screen\nstream 0 {stream}\nmember 0 method Go(){row}");

        Assert.Null(problem);

        Assert.Equal([.. expected.Split(' '), "onGo"], KotlinModel.PreviewNames(model!).Select(each => each.Name));
    }

    // Two names that differ in the case of their first letters alone are two members, uRLString and urlString, and
    // one name of the preview, setURLString. The contracts' rules refuse them, and the emitter does not rely on them.
    [Fact]
    public void Two_names_that_are_one_name_of_the_preview_are_a_clash_of_names()
    {
        var emitted = KotlinEmitterTests.Unchecked(("App.IScreenViewModel", "oahu 4 contract Screen\nstream 0 state uRLString: string\nstream 1 state URLString: string"));

        Assert.Empty(emitted.Files);
        var clash = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.NameClash, clash.Id);
        Assert.Equal(
            "[kotlin] contract App.IScreenViewModel, URLString: the generated name setURLString is, in preview com.example.app.Screen.Preview, the name setURLString too, generated for contract App.IScreenViewModel, uRLString",
            clash.Message);
    }

    // The contracts' rules refuse two streams or methods whose names differ in letter case alone (OAHU018), and the
    // emitter does not rely on them: the second member's own name clashes, and it declares nothing more, neither its
    // getter, setter or JVM method nor its parameter, so one clash is one diagnostic.
    [Theory]
    [InlineData("stream 0 editable Title: string\nstream 1 editable title: string\nmember 0 edit Title: stream 0\nmember 1 edit title: stream 1", "title", "Title")]
    [InlineData("member 0 method Save(a: int)\nmember 1 method save(a: int)", "save", "Save")]
    public void Two_members_of_one_Kotlin_name_are_one_clash(string lines, string second, string first)
    {
        var emitted = KotlinEmitterTests.Unchecked(("App.IScreenViewModel", $"oahu 4 contract Screen\n{lines}"));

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
            ("App.IOneViewModel", "oahu 4 contract One\nstream 0 state Where: Point\ntype Point = record {X: int}"),
            ("App.ITwoViewModel", "oahu 4 contract Two\nstream 0 state Where: Point\ntype Point = record {X: int, Y: int}"));

        Assert.Equal(["com/adamessenmacher/oahu/screens/OneScreenProvider.kt", "com/example/app/One.kt", "com/example/app/Point.kt"], emitted.Files.Select(file => file.Path.Relative));
        Assert.Equal(EmitRules.NameClash, Assert.Single(emitted.Diagnostics).Id);
    }

    // A model of events and methods alone writes no holder and no duration helper, and imports nothing it does not use.
    [Fact]
    public void A_model_of_events_and_methods_alone_imports_only_what_it_uses()
    {
        var text = Model(Run("oahu 4 contract Feed\nstream 0 events Said: string\nmember 0 method Say(text: string)\nmember 1 method Stop()"), "Feed");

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
            EmitContextTests.Set(("App.I" + signature.Split('\n')[0]["oahu 4 contract ".Length..].Replace("ViewModel", "", StringComparison.Ordinal) + "ViewModel", signature)),
            KotlinEmitterTests.App,
            TestContext.Current.CancellationToken);

    private static string Vector(string name) =>
        File.ReadAllText(Path.Combine(SignatureTexts.VectorsDirectory, name, "signature.txt")).TrimEnd('\n');
}

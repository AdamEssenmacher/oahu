using System.Collections.Immutable;
using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Build.Emitters.Swift;
using Xunit;

namespace AdamE.Oahu.Build.Tests.Emitters.Swift;

/// <summary>
/// The model the Swift emitter writes for each contract: its class, codecs and preview handle, as text, and the names
/// Swift refuses in it. That the text compiles with warnings as errors, and that a model plays on a preview port, the
/// conformance package <c>tests/swift/EmitterConformance</c> checks, with the models of
/// <see cref="SwiftConformanceSourcesTests.Hostile"/> and <see cref="SwiftConformanceSourcesTests.SelfNamed"/>.
/// </summary>
public sealed class SwiftModelTests
{
    [Fact]
    public void The_example_s_models_are_the_design_s_files()
    {
        var emitted = SwiftEmitterTests.Run(EmitContextTests.Set(("App.IDownloadViewModel", SwiftEmitterTests.Download), ("App.IHistoryViewModel", SwiftEmitterTests.History)));

        Assert.Empty(emitted.Diagnostics);
        Assert.Equal(DownloadViewModelSwift, SwiftEmitterTests.File(emitted, "DownloadViewModel"));
        Assert.Equal(HistoryViewModelSwift, SwiftEmitterTests.File(emitted, "HistoryViewModel"));
    }

    // A model's file is named after its contract's native name, flat beside its types'.
    [Fact]
    public void A_model_s_file_and_its_provider_s_are_named_after_its_contract()
    {
        var emitted = SwiftEmitterTests.Run(EmitContextTests.Set(("App.IHistoryViewModel", SwiftEmitterTests.History)));

        Assert.Equal(["HistoryViewModel.swift", "HistoryViewModelScreenProvider.swift", "Owner.swift"], emitted.Files.Select(file => file.Path.Relative));
    }

    // A name Swift reads as a keyword is in backticks where the model declares and names it, and a bare label where
    // preview passes it; a method's parameter, which has no label, may be named self. Preview, which the model's
    // handle hides, is named through the alias its own file declares.
    [Fact]
    public void Keywords_are_escaped_and_a_type_named_Preview_is_named_through_its_alias()
    {
        var emitted = SwiftEmitterTests.Run(EmitContextTests.Set(("App.IHostile", Hostile)));
        var model = SwiftEmitterTests.File(emitted, "Hostile");

        Assert.Empty(emitted.Diagnostics);
        Assert.Contains("    private(set) var `default`: _OahuOuter_Preview? {\n", model, StringComparison.Ordinal);
        Assert.Contains("    var `class`: [Swift.String] {\n", model, StringComparison.Ordinal);
        Assert.Contains("    let `repeat`: OahuRuntime.OahuEvents<Swift.Void>\n", model, StringComparison.Ordinal);
        Assert.Contains("    func `return`(_ `self`: _OahuOuter_Preview?) {\n", model, StringComparison.Ordinal);
        Assert.Contains("            try Self._writeMember2(&_writer, `self`)\n", model, StringComparison.Ordinal);
        Assert.Contains("        self.`repeat` = connection.openEvents(2, read: Self._readStream2)\n", model, StringComparison.Ordinal);
        Assert.Contains("        let _s3 = connection.openList(3, readRow: _OahuOuter_Preview._read)\n", model, StringComparison.Ordinal);
        Assert.Contains("        _s0.onChange { [weak self] _value in self?.`default` = _value }\n", model, StringComparison.Ordinal);
        Assert.Contains("        `default` _p0: _OahuOuter_Preview? = nil,\n", model, StringComparison.Ordinal);
        Assert.Contains("        func setInit(_ rows: [_OahuOuter_Preview]) {\n", model, StringComparison.Ordinal);
        Assert.Contains("            _port?.setRows(3, rows, writeRow: _OahuOuter_Preview._write)\n", model, StringComparison.Ordinal);
        Assert.Contains("        func updateInit(_ operations: [OahuRuntime.ListOp<_OahuOuter_Preview>]) {\n", model, StringComparison.Ordinal);
        Assert.Contains("        func emitRepeat() {\n", model, StringComparison.Ordinal);
        Assert.Contains("\ntypealias _OahuOuter_Preview = Preview\n", SwiftEmitterTests.File(emitted, "Preview"), StringComparison.Ordinal);

        // The registrar has one underscore: a stream named Registrar is stored in __registrar.
        Assert.Contains("    private let _registrar = Observation.ObservationRegistrar()\n", model, StringComparison.Ordinal);
        Assert.Contains("    private var __registrar: [[ID?]]?\n", model, StringComparison.Ordinal);
    }

    // A preview takes a value for each state, editable and keyed list: nil for a nullable one and [] for a list by
    // default, and no default for any other. An edit is accepted as proposed until the closure answers it.
    [Fact]
    public void A_preview_defaults_nullable_values_and_lists_and_accepts_edits()
    {
        var model = SwiftEmitterTests.File(SwiftEmitterTests.Run(EmitContextTests.Set(("App.IHostile", Hostile))), "Hostile");

        Assert.Contains(
            """
                static func preview(
                    `default` _p0: _OahuOuter_Preview? = nil,
                    `class` _p1: [Swift.String] = [],
                    `init` _p3: [_OahuOuter_Preview] = [],
                    connection _p4: Swift.String,
                    `operator` _p5: Swift.Int32? = nil,
                    registrar _p7: [[ID?]]? = nil,
                    _ _configure: (Preview) -> Swift.Void = { _ in }
                ) -> Hostile {

            """,
            model,
            StringComparison.Ordinal);
        Assert.Contains("        _preview.onClass { _preview, _value in _preview.setClass(_value) }\n        _preview.onOperator { _preview, _value in _preview.setOperator(_value) }\n        _configure(_preview)\n", model, StringComparison.Ordinal);
    }

    // Swift's self, as a stream or a method, is OAHU303, and the contract's model is not written; its types still are.
    [Theory]
    [InlineData("stream 0 state Self: Holder", "stream", "Self")]
    [InlineData("stream 0 state Value: Holder\nmember 0 method SELF()", "method", "SELF")]
    public void A_stream_or_a_method_named_self_is_OAHU303(string members, string kind, string name)
    {
        var emitted = SwiftEmitterTests.Run(EmitContextTests.Set(("App.ISelfish", $"oahu 2 contract Selfish\n{members}\ntype Holder = record {{Name: string}}")));

        Assert.Equal(
            [SwiftEmitterTests.Error(SwiftRules.MemberNamedSelf, $"contract App.ISelfish, {name}: The {kind} '{name}' of 'Selfish' cannot be generated for Swift: a member cannot be named 'self'. Rename it.")],
            emitted.Diagnostics);
        Assert.Equal(["Holder.swift"], emitted.Files.Select(file => file.Path.Relative));
    }

    // A model named like a module, or Self, Any or View, is refused for the reason a type of that name is, in words about
    // the model and its contract, whose interface is what the user renames.
    [Theory]
    [InlineData("Observation", SwiftRules.TypeHidesModule, "generated code names the module 'Observation', and a type of that name hides it")]
    [InlineData("View", SwiftRules.TypeNameRefused, "'View' is the SwiftUI protocol every screen names")]
    public void A_model_named_like_a_module_or_View_is_refused(string name, string id, string why)
    {
        var emitted = SwiftEmitterTests.Run(EmitContextTests.Set(($"App.I{name}", $"oahu 2 contract {name}\nstream 0 state Value: Holder\ntype Holder = record {{Name: string}}")));

        Assert.Equal(
            [SwiftEmitterTests.Error(id, $"contract App.I{name}: The model '{name}' of contract App.I{name} cannot be generated for Swift: {why}. Rename the interface.")],
            emitted.Diagnostics);
        Assert.Equal(["Holder.swift"], emitted.Files.Select(file => file.Path.Relative));
    }

    // A model is written only when each of its types is: one the emitter refuses leaves the model out too.
    [Fact]
    public void A_model_whose_type_is_refused_is_not_written()
    {
        var emitted = SwiftEmitterTests.Run(EmitContextTests.Set(("App.IOnce", "oahu 2 contract Once\nstream 0 state Value: View\nstream 1 state Other: Holder\ntype View = record {Name: string}\ntype Holder = record {Name: string}")));

        Assert.Equal(SwiftRules.TypeNameRefused, Assert.Single(emitted.Diagnostics).Id);
        Assert.Equal(["Holder.swift"], emitted.Files.Select(file => file.Path.Relative));
    }

    // A model and a type of one name, in one module, are the core's clash; the set's rules refuse it, so only a set
    // they did not check has it.
    [Fact]
    public void A_model_named_as_another_contract_s_type_clashes()
    {
        var emitted = SwiftEmitterTests.Run(SwiftEmitterTests.Unchecked(
            ("App.IFirst", "oahu 2 contract First\nstream 0 state Value: Second\ntype Second = record {Name: string}"),
            ("App.ISecond", "oahu 2 contract Second\nstream 0 state Value: string")));

        Assert.Equal(
            [SwiftEmitterTests.Error(EmitRules.NameClash, "contract App.ISecond: the generated name Second is, in the Swift module, the name Second too, generated for contract App.IFirst, type Second")],
            emitted.Diagnostics);
        Assert.Equal(["First.swift", "FirstScreenProvider.swift", "Second.swift"], emitted.Files.Select(file => file.Path.Relative).Order(StringComparer.Ordinal));
    }

    // A model named Preview, which its own handle hides inside it, names itself there through its alias, which its file
    // declares.
    [Fact]
    public void A_model_named_Preview_names_itself_through_its_alias()
    {
        var emitted = SwiftEmitterTests.Run(EmitContextTests.Set(("App.IPreview", SelfNamed)));
        var model = SwiftEmitterTests.File(emitted, "Preview");

        Assert.Empty(emitted.Diagnostics);
        Assert.Contains("\nfinal class Preview: Observation.Observable {\n", model, StringComparison.Ordinal);
        Assert.Contains("    ) -> _OahuOuter_Preview {\n", model, StringComparison.Ordinal);
        Assert.Contains("        return _OahuOuter_Preview(connection: OahuRuntime.OahuConnection(previewPort: _port))\n", model, StringComparison.Ordinal);
        Assert.Contains("                try _OahuOuter_Preview._writeStream0(&_writer, value)\n", model, StringComparison.Ordinal);
        Assert.Contains("            _port?.on(1, read: _OahuOuter_Preview._readMember1) { _port, _value in perform(Preview(_port), _value) }\n", model, StringComparison.Ordinal);
        Assert.EndsWith("}\n\ntypealias _OahuOuter_Preview = Preview\n", model, StringComparison.Ordinal);
    }

    // A method that returns a Task has two functions of one name and parameter: the one a void method has, and an async
    // one that awaits the call through runAwaited, with the same member number and writer.
    [Fact]
    public void A_Task_method_with_a_value_is_a_function_and_an_async_function()
    {
        var model = SwiftEmitterTests.File(SwiftEmitterTests.Run(EmitContextTests.Set(("App.ICalls", Calls))), "Calls");

        Assert.Contains(
            """
                /// The method `Load`. This form starts the call and returns: what the method changes before its first
                /// wait has reached the model by then. It does not wait for the method's work; the `async` form does.
                func load(_ query: Swift.String) {
                    _connection.run(2) { (_writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        try Self._writeMember2(&_writer, query)
                    }
                }

                /// The method `Load`, awaited. It returns when this call's `Task` has ended, whatever its outcome, after what
                /// the method changed has reached the model, or when the screen closes. It returns no value and says nothing of the
                /// outcome, which the model's streams carry. Cancelling the Swift task does not cancel the method and does not end
                /// the wait.
                func load(_ query: Swift.String) async {
                    await _connection.runAwaited(2) { (_writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        try Self._writeMember2(&_writer, query)
                    }
                }

                /// The method `Refresh`.
            """,
            model,
            StringComparison.Ordinal);
    }

    // Each Task method's async function runs, through runAwaited, what its other function runs through run: with no
    // value, with one, and named as a keyword with a parameter named self.
    [Theory]
    [InlineData("func refresh()")]
    [InlineData("func load(_ query: Swift.String)")]
    [InlineData("func `return`(_ `self`: Swift.String?)")]
    public void A_Task_method_s_async_function_awaits_its_other_function_s_call(string head)
    {
        var model = SwiftEmitterTests.File(SwiftEmitterTests.Run(EmitContextTests.Set(("App.ICalls", Calls))), "Calls");

        var plain = Body(model, $"    {head} {{\n");
        var awaited = Body(model, $"    {head} async {{\n");
        Assert.Contains("_connection.run(", plain, StringComparison.Ordinal);
        Assert.Equal(plain.Replace("_connection.run(", "await _connection.runAwaited(", StringComparison.Ordinal), awaited);
    }

    // A void method has one function, an edit none of its own, and only the Task methods' async functions await a call.
    [Fact]
    public void A_void_method_and_an_edit_have_no_async_function()
    {
        var model = SwiftEmitterTests.File(SwiftEmitterTests.Run(EmitContextTests.Set(("App.ICalls", Calls))), "Calls");

        Assert.Single(Occurrences(model, "    func save("));
        Assert.Contains("    /// The method `Save`.\n    func save() {\n        _connection.run(1) { (_: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in }\n    }\n", model, StringComparison.Ordinal);
        Assert.Equal(3, Occurrences(model, ") async {\n").Count);
        Assert.Equal(3, Occurrences(model, "await _connection.runAwaited(").Count);
        Assert.Contains("            _connection.run(0) { (_writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in\n                try Self._writeStream1(&_writer, _value)\n", model, StringComparison.Ordinal);
    }

    // A contract with no Task method has no async function, and the preview handle answers a Task method as any.
    [Fact]
    public void Only_a_Task_method_has_an_async_function()
    {
        var voids = SwiftEmitterTests.File(SwiftEmitterTests.Run(EmitContextTests.Set(("App.IHistoryViewModel", SwiftEmitterTests.History))), "HistoryViewModel");
        var calls = SwiftEmitterTests.File(SwiftEmitterTests.Run(EmitContextTests.Set(("App.ICalls", Calls))), "Calls");

        Assert.DoesNotContain("async", voids, StringComparison.Ordinal);
        Assert.DoesNotContain("runAwaited", voids, StringComparison.Ordinal);
        Assert.Contains("        func onLoad(_ perform: @escaping @Swift.MainActor (Preview, Swift.String) -> Swift.Void) {\n            _port?.on(2, read: Calls._readMember2) { _port, _value in perform(Preview(_port), _value) }\n", calls, StringComparison.Ordinal);
        Assert.Contains("        func onRefresh(_ perform: @escaping @Swift.MainActor (Preview) -> Swift.Void) {\n            _port?.on(3) { _port in perform(Preview(_port)) }\n", calls, StringComparison.Ordinal);
    }

    // The body of the function whose declaration line is given, without its braces.
    private static string Body(string model, string declaration)
    {
        var start = Assert.Single(Occurrences(model, declaration)) + declaration.Length;
        return model[start..model.IndexOf("\n    }\n", start, StringComparison.Ordinal)];
    }

    private static List<int> Occurrences(string text, string value)
    {
        var found = new List<int>();
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + 1, StringComparison.Ordinal))
            found.Add(at);
        return found;
    }

    // An editable and its edit, a void method, and Task methods with a value, with none, and named as a keyword.
    private const string Calls = """
        oahu 2 contract Calls
        stream 0 state Value: string
        stream 1 editable Name: string
        member 0 edit Name: stream 1
        member 1 method Save()
        member 2 method Load(query: string) task
        member 3 method Refresh() task
        member 4 method Return(self: string?) task
        """;

    internal const string SelfNamed = """
        oahu 2 contract Preview
        stream 0 editable Title: string
        member 0 edit Title: stream 0
        member 1 method Rename(title: string)
        """;

    internal const string Hostile = """
        oahu 2 contract Hostile
        stream 0 state Default: Preview?
        stream 1 editable Class: list<string>
        stream 2 events Repeat: unit
        stream 3 list Init: Preview
        stream 4 state Connection: string
        stream 5 editable Operator: int?
        stream 6 events Preview: ID
        stream 7 state Registrar: list<list<ID?>>?
        member 0 edit Class: stream 1
        member 1 edit Operator: stream 5
        member 2 method Return(self: Preview?)
        member 3 method Close()
        member 4 method Run(value: list<ID>)
        member 5 method Value(connection: string)
        type Preview = keyed union {Card {Key: string, Owner: ID}, Header {Key: string}}
        type ID = record {Number: long}
        """;

    private const string DownloadViewModelSwift = """
        // Generated by AdamE.Oahu.Build. Do not edit.
        //
        // oahu 2 contract DownloadViewModel
        // stream 0 state FileName: string
        // stream 1 state Status: DownloadStatus
        // stream 2 editable Note: string
        // stream 3 events Messages: string
        // stream 4 events Finished: unit
        // stream 5 list Parts: PartRow
        // member 0 edit Note: stream 2
        // member 1 method Cancel()
        // member 2 method SaveTo(destination: Destination)
        // member 3 method Retry() task
        // type DownloadStatus = union {Waiting {}, Running {Fraction: double, Attempt: int}, Failed {Reason: string, ReportedBy: Owner?}, Default {Took: duration, At: instant}}
        // type Owner = record {Name: string, Manager: Owner?}
        // type PartRow = keyed record {Key: string, Name: string, Bytes: long, Tint: color}
        // type Destination = record {Folder: string, Overwrite: bool, Priority: Priority, Tags: list<string>}
        // type Priority = enum {Low, Normal, High, Default}

        import OahuRuntime
        import Observation

        @Swift.MainActor
        final class DownloadViewModel: Observation.Observable {
            /// The state `FileName`.
            private(set) var fileName: Swift.String {
                get {
                    _registrar.access(self, keyPath: \.fileName)
                    return __fileName
                }
                set(_value) {
                    _registrar.withMutation(of: self, keyPath: \.fileName) { __fileName = _value }
                }
            }

            /// The state `Status`.
            private(set) var status: DownloadStatus {
                get {
                    _registrar.access(self, keyPath: \.status)
                    return __status
                }
                set(_value) {
                    _registrar.withMutation(of: self, keyPath: \.status) { __status = _value }
                }
            }

            /// The editable value `Note`. Reading it gives the value the view model settled on. Setting it proposes a
            /// value: the view model has settled before the setter returns. An edit made while another message is being applied,
            /// such as from code that runs when a value changes, settles before the setter returns too, but the settled value is
            /// applied after the current apply, like any message that arrives then: until that apply finishes, reading gives the
            /// old settled value.
            var note: Swift.String {
                get {
                    _registrar.access(self, keyPath: \.note)
                    return __note
                }
                set(_value) {
                    _connection.run(0) { (_writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        try Self._writeStream2(&_writer, _value)
                    }
                    if __note != _value {
                        _registrar.withMutation(of: self, keyPath: \.note) {}
                    }
                }
            }

            /// The events `Messages`.
            let messages: OahuRuntime.OahuEvents<Swift.String>

            /// The events `Finished`.
            let finished: OahuRuntime.OahuEvents<Swift.Void>

            /// The keyed list `Parts`.
            private(set) var parts: OahuRuntime.OahuKeyedList<PartRow> {
                get {
                    _registrar.access(self, keyPath: \.parts)
                    return __parts
                }
                set(_value) {
                    _registrar.withMutation(of: self, keyPath: \.parts) { __parts = _value }
                }
            }

            /// The method `Cancel`.
            func cancel() {
                _connection.run(1) { (_: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in }
            }

            /// The method `SaveTo`.
            func saveTo(_ destination: Destination) {
                _connection.run(2) { (_writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                    try Self._writeMember2(&_writer, destination)
                }
            }

            /// The method `Retry`. This form starts the call and returns: what the method changes before its first
            /// wait has reached the model by then. It does not wait for the method's work; the `async` form does.
            func retry() {
                _connection.run(3) { (_: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in }
            }

            /// The method `Retry`, awaited. It returns when this call's `Task` has ended, whatever its outcome, after what
            /// the method changed has reached the model, or when the screen closes. It returns no value and says nothing of the
            /// outcome, which the model's streams carry. Cancelling the Swift task does not cancel the method and does not end
            /// the wait.
            func retry() async {
                await _connection.runAwaited(3) { (_: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in }
            }

            /// Closes the screen's connection. The screen's handle calls it; a preview or a test that made the model may.
            func _close() {
                _connection.close()
            }

            let _connection: OahuRuntime.OahuConnection
            private let _registrar = Observation.ObservationRegistrar()
            private var __fileName: Swift.String
            private var __status: DownloadStatus
            private var __note: Swift.String
            private var __parts: OahuRuntime.OahuKeyedList<PartRow>

            init(connection: OahuRuntime.OahuConnection) {
                _connection = connection
                let _s0 = connection.openState(0, read: Self._readStream0)
                let _s1 = connection.openState(1, read: Self._readStream1)
                let _s2 = connection.openState(2, read: Self._readStream2)
                self.messages = connection.openEvents(3, read: Self._readStream3)
                self.finished = connection.openEvents(4, read: Self._readStream4)
                let _s5 = connection.openList(5, readRow: PartRow._read)
                __fileName = _s0.initial
                __status = _s1.initial
                __note = _s2.initial
                __parts = _s5.initial
                _s0.onChange { [weak self] _value in self?.fileName = _value }
                _s1.onChange { [weak self] _value in self?.status = _value }
                _s2.onChange { [weak self] _value in
                    guard let self else { return }
                    self._registrar.withMutation(of: self, keyPath: \.note) { self.__note = _value }
                }
                _s5.onChange { [weak self] _value in self?.parts = _value }
            }

            nonisolated static func _readStream0(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Swift.String {
                try reader.readString()
            }

            nonisolated static func _writeStream0(_ writer: inout OahuRuntime.OahuWriter, _ value: Swift.String) throws(OahuRuntime.OahuWriteError) {
                try writer.writeString(value)
            }

            nonisolated static func _readStream1(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> DownloadStatus {
                try DownloadStatus._read(&reader)
            }

            nonisolated static func _writeStream1(_ writer: inout OahuRuntime.OahuWriter, _ value: DownloadStatus) throws(OahuRuntime.OahuWriteError) {
                try DownloadStatus._write(&writer, value)
            }

            nonisolated static func _readStream2(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Swift.String {
                try reader.readString()
            }

            nonisolated static func _writeStream2(_ writer: inout OahuRuntime.OahuWriter, _ value: Swift.String) throws(OahuRuntime.OahuWriteError) {
                try writer.writeString(value)
            }

            nonisolated static func _readStream3(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Swift.String {
                try reader.readString()
            }

            nonisolated static func _writeStream3(_ writer: inout OahuRuntime.OahuWriter, _ value: Swift.String) throws(OahuRuntime.OahuWriteError) {
                try writer.writeString(value)
            }

            nonisolated static func _readStream4(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Swift.Void {
            }

            nonisolated static func _readMember2(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Destination {
                try Destination._read(&reader)
            }

            nonisolated static func _writeMember2(_ writer: inout OahuRuntime.OahuWriter, _ value: Destination) throws(OahuRuntime.OahuWriteError) {
                try Destination._write(&writer, value)
            }

            /// A model on a preview port, with no C# behind it, for a SwiftUI preview or a test. It starts with the values
            /// given. Until the closure says otherwise, an edit is accepted as proposed and a method does nothing.
            static func preview(
                fileName _p0: Swift.String,
                status _p1: DownloadStatus,
                note _p2: Swift.String,
                parts _p5: [PartRow] = [],
                _ _configure: (Preview) -> Swift.Void = { _ in }
            ) -> DownloadViewModel {
                let _port = OahuRuntime.OahuPreviewPort()
                let _preview = Preview(_port)
                _preview.setFileName(_p0)
                _preview.setStatus(_p1)
                _preview.setNote(_p2)
                _preview.setParts(_p5)
                _preview.onNote { _preview, _value in _preview.setNote(_value) }
                _configure(_preview)
                return DownloadViewModel(connection: OahuRuntime.OahuConnection(previewPort: _port))
            }

            /// Plays the view model for a model that `preview` made: gives the streams values and answers the members.
            /// It holds the port weakly; once the model is gone, its calls do nothing.
            @Swift.MainActor
            struct Preview {
                private weak var _port: OahuRuntime.OahuPreviewPort?

                fileprivate init(_ port: OahuRuntime.OahuPreviewPort) {
                    _port = port
                }

                func setFileName(_ value: Swift.String) {
                    _port?.setState(0) { (_writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        try DownloadViewModel._writeStream0(&_writer, value)
                    }
                }

                func setStatus(_ value: DownloadStatus) {
                    _port?.setState(1) { (_writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        try DownloadViewModel._writeStream1(&_writer, value)
                    }
                }

                func setNote(_ value: Swift.String) {
                    _port?.setState(2) { (_writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        try DownloadViewModel._writeStream2(&_writer, value)
                    }
                }

                func emitMessages(_ value: Swift.String) {
                    _port?.emit(3) { (_writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        try DownloadViewModel._writeStream3(&_writer, value)
                    }
                }

                func emitFinished() {
                    _port?.emit(4) { (_: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in }
                }

                func setParts(_ rows: [PartRow]) {
                    _port?.setRows(5, rows, writeRow: PartRow._write)
                }

                func updateParts(_ operations: [OahuRuntime.ListOp<PartRow>]) {
                    _port?.updateRows(5, operations)
                }

                /// Answers an edit of `Note`. Without it, the edit is accepted as proposed.
                func onNote(_ perform: @escaping @Swift.MainActor (Preview, Swift.String) -> Swift.Void) {
                    _port?.on(0, read: DownloadViewModel._readStream2) { _port, _value in perform(Preview(_port), _value) }
                }

                func onCancel(_ perform: @escaping @Swift.MainActor (Preview) -> Swift.Void) {
                    _port?.on(1) { _port in perform(Preview(_port)) }
                }

                func onSaveTo(_ perform: @escaping @Swift.MainActor (Preview, Destination) -> Swift.Void) {
                    _port?.on(2, read: DownloadViewModel._readMember2) { _port, _value in perform(Preview(_port), _value) }
                }

                func onRetry(_ perform: @escaping @Swift.MainActor (Preview) -> Swift.Void) {
                    _port?.on(3) { _port in perform(Preview(_port)) }
                }
            }
        }

        """;

    private const string HistoryViewModelSwift = """
        // Generated by AdamE.Oahu.Build. Do not edit.
        //
        // oahu 2 contract HistoryViewModel
        // stream 0 state Owners: list<Owner>
        // stream 1 state Selected: Owner?
        // member 0 method Select(owner: Owner?)
        // type Owner = record {Name: string, Manager: Owner?}

        import OahuRuntime
        import Observation

        @Swift.MainActor
        final class HistoryViewModel: Observation.Observable {
            /// The state `Owners`.
            private(set) var owners: [Owner] {
                get {
                    _registrar.access(self, keyPath: \.owners)
                    return __owners
                }
                set(_value) {
                    _registrar.withMutation(of: self, keyPath: \.owners) { __owners = _value }
                }
            }

            /// The state `Selected`.
            private(set) var selected: Owner? {
                get {
                    _registrar.access(self, keyPath: \.selected)
                    return __selected
                }
                set(_value) {
                    _registrar.withMutation(of: self, keyPath: \.selected) { __selected = _value }
                }
            }

            /// The method `Select`.
            func select(_ owner: Owner?) {
                _connection.run(0) { (_writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                    try Self._writeMember0(&_writer, owner)
                }
            }

            /// Closes the screen's connection. The screen's handle calls it; a preview or a test that made the model may.
            func _close() {
                _connection.close()
            }

            let _connection: OahuRuntime.OahuConnection
            private let _registrar = Observation.ObservationRegistrar()
            private var __owners: [Owner]
            private var __selected: Owner?

            init(connection: OahuRuntime.OahuConnection) {
                _connection = connection
                let _s0 = connection.openState(0, read: Self._readStream0)
                let _s1 = connection.openState(1, read: Self._readStream1)
                __owners = _s0.initial
                __selected = _s1.initial
                _s0.onChange { [weak self] _value in self?.owners = _value }
                _s1.onChange { [weak self] _value in self?.selected = _value }
            }

            nonisolated static func _readStream0(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> [Owner] {
                var _0: [Owner] = []
                var _0l = try reader.readListCount()
                _0.reserveCapacity(_0l.count)
                while reader.nextItem(&_0l) {
                    _0.append(try Owner._read(&reader))
                }
                return _0
            }

            nonisolated static func _writeStream0(_ writer: inout OahuRuntime.OahuWriter, _ value: [Owner]) throws(OahuRuntime.OahuWriteError) {
                var _0l = try writer.writeListCount(value)
                while let _0i = writer.nextItem(&_0l) {
                    try Owner._write(&writer, _0i)
                }
            }

            nonisolated static func _readStream1(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Owner? {
                try reader.readPresence() ? try Owner._read(&reader) : nil
            }

            nonisolated static func _writeStream1(_ writer: inout OahuRuntime.OahuWriter, _ value: Owner?) throws(OahuRuntime.OahuWriteError) {
                if let _0 = value {
                    writer.writePresence(true)
                    try Owner._write(&writer, _0)
                } else {
                    writer.writePresence(false)
                }
            }

            nonisolated static func _readMember0(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Owner? {
                try reader.readPresence() ? try Owner._read(&reader) : nil
            }

            nonisolated static func _writeMember0(_ writer: inout OahuRuntime.OahuWriter, _ value: Owner?) throws(OahuRuntime.OahuWriteError) {
                if let _0 = value {
                    writer.writePresence(true)
                    try Owner._write(&writer, _0)
                } else {
                    writer.writePresence(false)
                }
            }

            /// A model on a preview port, with no C# behind it, for a SwiftUI preview or a test. It starts with the values
            /// given. Until the closure says otherwise, an edit is accepted as proposed and a method does nothing.
            static func preview(
                owners _p0: [Owner] = [],
                selected _p1: Owner? = nil,
                _ _configure: (Preview) -> Swift.Void = { _ in }
            ) -> HistoryViewModel {
                let _port = OahuRuntime.OahuPreviewPort()
                let _preview = Preview(_port)
                _preview.setOwners(_p0)
                _preview.setSelected(_p1)
                _configure(_preview)
                return HistoryViewModel(connection: OahuRuntime.OahuConnection(previewPort: _port))
            }

            /// Plays the view model for a model that `preview` made: gives the streams values and answers the members.
            /// It holds the port weakly; once the model is gone, its calls do nothing.
            @Swift.MainActor
            struct Preview {
                private weak var _port: OahuRuntime.OahuPreviewPort?

                fileprivate init(_ port: OahuRuntime.OahuPreviewPort) {
                    _port = port
                }

                func setOwners(_ value: [Owner]) {
                    _port?.setState(0) { (_writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        try HistoryViewModel._writeStream0(&_writer, value)
                    }
                }

                func setSelected(_ value: Owner?) {
                    _port?.setState(1) { (_writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        try HistoryViewModel._writeStream1(&_writer, value)
                    }
                }

                func onSelect(_ perform: @escaping @Swift.MainActor (Preview, Owner?) -> Swift.Void) {
                    _port?.on(0, read: HistoryViewModel._readMember0) { _port, _value in perform(Preview(_port), _value) }
                }
            }
        }

        """;
}

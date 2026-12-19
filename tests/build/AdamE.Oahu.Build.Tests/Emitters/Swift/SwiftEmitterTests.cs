using System.Collections.Immutable;
using System.Text.RegularExpressions;
using AdamE.Oahu.Analyzers.Tests;
using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Build.Emitters.Swift;
using Xunit;

namespace AdamE.Oahu.Build.Tests.Emitters.Swift;

/// <summary>
/// The Swift emitter's value types and codecs, as text: the design's example files, file by file; where each file goes;
/// how each kind of type and value is declared, read and written; the names it qualifies, escapes and refuses, with
/// each diagnostic's ID, words and origin; and the cycles of inline storage it stores out of line. The Swift
/// conformance package compiles and runs this output.
/// </summary>
public sealed class SwiftEmitterTests
{
    // The design's example: two contracts that share the record Owner.
    internal const string Download = """
        oahu 4 contract DownloadViewModel
        stream 0 state FileName: string
        stream 1 state Status: DownloadStatus
        stream 2 editable Note: string
        stream 3 events Messages: string
        stream 4 events Finished: unit
        stream 5 list Parts: PartRow
        member 0 edit Note: stream 2
        member 1 method Cancel()
        member 2 method SaveTo(destination: Destination)
        member 3 method Retry() task
        type DownloadStatus = union {Waiting {}, Running {Fraction: double, Attempt: int}, Failed {Reason: string, ReportedBy: Owner?}, Default {Took: duration, At: instant}}
        type Owner = record {Name: string, Manager: Owner?}
        type PartRow = keyed record {Key: string, Name: string, Bytes: long, Tint: color}
        type Destination = record {Folder: string, Overwrite: bool, Priority: Priority, Tags: list<string>}
        type Priority = enum {Low, Normal, High, Default}
        """;

    internal const string History = """
        oahu 4 contract HistoryViewModel
        stream 0 state Owners: list<Owner>
        stream 1 state Selected: Owner?
        member 0 method Select(owner: Owner?)
        type Owner = record {Name: string, Manager: Owner?}
        """;

    [Fact]
    public void The_example_s_value_types_are_the_design_s_files()
    {
        var emitted = Run(EmitContextTests.Set(("App.IDownloadViewModel", Download), ("App.IHistoryViewModel", History)));

        Assert.Empty(emitted.Diagnostics);
        Assert.Equal(
            ["Destination.swift", "DownloadStatus.swift", "DownloadViewModel.swift", "DownloadViewModelScreenProvider.swift", "HistoryViewModel.swift", "HistoryViewModelScreenProvider.swift", "Owner.swift", "PartRow.swift", "Priority.swift"],
            emitted.Files.Select(file => file.Path.Relative).Order(StringComparer.Ordinal));
        Assert.Equal(DestinationSwift, File(emitted, "Destination"));
        Assert.Equal(DownloadStatusSwift, File(emitted, "DownloadStatus"));
        Assert.Equal(OwnerSwift, File(emitted, "Owner"));
        Assert.Equal(PartRowSwift, File(emitted, "PartRow"));
        Assert.Equal(PrioritySwift, File(emitted, "Priority"));
    }

    // Lists inside lists, nullable lists and nullable items, and an instant, whose Foundation the file imports.
    internal const string Values = """
        oahu 4 contract Values
        stream 0 state Value: Nest
        stream 1 state Rows: Board
        stream 2 state Tree: Tree
        stream 3 state Item: Item
        stream 4 state Few: Few
        stream 5 state Keywords: Keywords
        type Nest = record {Grid: list<list<string>?>, Maybe: list<Owner?>?, When: list<instant>, Deep: list<list<list<int>>>}
        type Owner = record {Name: string}
        type Board = keyed union {Header {Key: string, Title: string}, Card {Text: string, Key: string, Owner: ID?}, Ids {Key: string, All: list<ID>}}
        type ID = record {Number: long}
        type Tree = record {Name: string, Left: Branch?, Children: list<Tree>}
        type Branch = union {Leaf {}, Node {Tree: Tree, Next: Branch?}}
        type Item = keyed record {Key: string, Owner: ID, Others: list<ID>, Maybe: ID?}
        type Few = union {Only {}}
        type Keywords = union {Default {Class: string, Inout: int, Self: bool, In: list<Words>?}, Repeat {}}
        type Words = enum {Init, Nil, True}
        """;

    [Fact]
    public void The_emitter_is_Swift_s_takes_the_module_and_plans_one_flat_file_for_each_type_each_model_and_each_provider()
    {
        var emitter = new SwiftEmitter();
        var emitted = Run(EmitContextTests.Set(("App.IValues", Values)));

        Assert.Equal("swift", emitter.Language);
        var option = Assert.Single(emitter.Options);
        Assert.Equal(("module", true), (option.Name, option.Required));
        Assert.Empty(emitted.Diagnostics);
        Assert.Equal(
            ["Board.swift", "Branch.swift", "Few.swift", "ID.swift", "Item.swift", "Keywords.swift", "Nest.swift", "Owner.swift", "Tree.swift", "Values.swift", "ValuesScreenProvider.swift", "Words.swift"],
            emitted.Files.Select(file => file.Path.Relative).Order(StringComparer.Ordinal));
    }

    // A day and a time of day are the runtime's own types, read with try and written without it, as a color is.
    [Fact]
    public void A_day_and_a_time_of_day_are_the_runtime_s_types_and_its_calls()
    {
        var emitted = Run(EmitContextTests.Set(("App.IPlannerViewModel",
            "oahu 4 contract Planner\nstream 0 state Plan: Plan\ntype Plan = record {Due: day, Opens: time, Skip: day?, Times: list<time>}")));

        Assert.Empty(emitted.Diagnostics);
        Assert.Equal(PlanSwift, File(emitted, "Plan"));
    }

    private const string PlanSwift = """
            // Generated by AdamE.Oahu.Build. Do not edit.
            //
            // type Plan = record {Due: day, Opens: time, Skip: day?, Times: list<time>}

            import OahuRuntime

            struct Plan: Swift.Equatable, Swift.Hashable, Swift.Sendable {
                var due: OahuRuntime.OahuDay
                var opens: OahuRuntime.OahuTime
                var skip: OahuRuntime.OahuDay?
                var times: [OahuRuntime.OahuTime]

                init(due: OahuRuntime.OahuDay, opens: OahuRuntime.OahuTime, skip: OahuRuntime.OahuDay?, times: [OahuRuntime.OahuTime]) {
                    self.due = due
                    self.opens = opens
                    self.skip = skip
                    self.times = times
                }

                static func _read(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self {
                    try reader.nested { (reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self in
                        let _0 = try reader.readDay()
                        let _1 = try reader.readTime()
                        let _2: OahuRuntime.OahuDay? = try reader.readPresence() ? try reader.readDay() : nil
                        var _3: [OahuRuntime.OahuTime] = []
                        var _3l = try reader.readListCount()
                        _3.reserveCapacity(_3l.count)
                        while reader.nextItem(&_3l) {
                            _3.append(try reader.readTime())
                        }
                        return Self(due: _0, opens: _1, skip: _2, times: _3)
                    }
                }

                static func _write(_ writer: inout OahuRuntime.OahuWriter, _ value: Self) throws(OahuRuntime.OahuWriteError) {
                    try writer.nested { (writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        writer.writeDay(value.due)
                        writer.writeTime(value.opens)
                        if let _2 = value.skip {
                            writer.writePresence(true)
                            writer.writeDay(_2)
                        } else {
                            writer.writePresence(false)
                        }
                        var _3l = try writer.writeListCount(value.times)
                        while let _3i = writer.nextItem(&_3l) {
                            writer.writeTime(_3i)
                        }
                    }
                }
            }

            """;

    [Fact]
    public void A_run_with_no_module_is_refused_before_the_emitter_runs()
    {
        var emitted = EmitContext.Run(
            new SwiftEmitter(), EmitContextTests.Set(("App.IClockViewModel", EmitContextTests.Clock)), new Dictionary<string, string>(), TestContext.Current.CancellationToken);

        Assert.Empty(emitted.Files);
        Assert.Equal(
            [new NativeDiagnostic(NativeRules.OptionInvalid, NativeSeverity.Error, "[swift] the option module is required.", null)],
            emitted.Diagnostics);
    }

    // A module the generated code can be in: an ASCII identifier, not a keyword, and none of the modules it imports. A
    // type named like the module is allowed, as nothing generated names the module. A lone underscore is the keyword
    // `_`, which an import refuses; a contextual word, such as `actor` or `some`, imports as any name does.
    [Theory]
    [InlineData("App", null)]
    [InlineData("_app2", null)]
    [InlineData("__", null)]
    [InlineData("actor", null)]
    [InlineData("some", null)]
    [InlineData("_", "a Swift module name is an ASCII letter or an underscore and then ASCII letters, digits and underscores, and not a Swift keyword")]
    [InlineData("Clock", null)]
    [InlineData("Time", null)]
    [InlineData("Combine", null)]
    [InlineData("", "a Swift module name is an ASCII letter or an underscore and then ASCII letters, digits and underscores, and not a Swift keyword")]
    [InlineData("2App", "a Swift module name is an ASCII letter or an underscore and then ASCII letters, digits and underscores, and not a Swift keyword")]
    [InlineData("App.Screens", "a Swift module name is an ASCII letter or an underscore and then ASCII letters, digits and underscores, and not a Swift keyword")]
    [InlineData("Caf\u00e9", "a Swift module name is an ASCII letter or an underscore and then ASCII letters, digits and underscores, and not a Swift keyword")]
    [InlineData("class", "a Swift module name is an ASCII letter or an underscore and then ASCII letters, digits and underscores, and not a Swift keyword")]
    [InlineData("Self", "a Swift module name is an ASCII letter or an underscore and then ASCII letters, digits and underscores, and not a Swift keyword")]
    [InlineData("Any", "a Swift module name is an ASCII letter or an underscore and then ASCII letters, digits and underscores, and not a Swift keyword")]
    [InlineData("Swift", "generated code, or the app's screens in the same module, name the module Swift, so the generated files cannot be in a module of that name")]
    [InlineData("Foundation", "generated code, or the app's screens in the same module, name the module Foundation, so the generated files cannot be in a module of that name")]
    [InlineData("Observation", "generated code, or the app's screens in the same module, name the module Observation, so the generated files cannot be in a module of that name")]
    [InlineData("OahuRuntime", "generated code, or the app's screens in the same module, name the module OahuRuntime, so the generated files cannot be in a module of that name")]
    [InlineData("OahuSwiftUI", "generated code, or the app's screens in the same module, name the module OahuSwiftUI, so the generated files cannot be in a module of that name")]
    [InlineData("SwiftUI", "generated code, or the app's screens in the same module, name the module SwiftUI, so the generated files cannot be in a module of that name")]
    public void The_module_is_checked_by_the_core_with_OAHU300(string escaped, string? reason)
    {
        var module = System.Text.RegularExpressions.Regex.Unescape(escaped);
        var emitted = EmitContext.Run(
            new SwiftEmitter(), EmitContextTests.Set(("App.IClockViewModel", EmitContextTests.Clock)), new Dictionary<string, string> { ["module"] = module },
            TestContext.Current.CancellationToken);

        if (reason is null)
        {
            Assert.Empty(emitted.Diagnostics);
            Assert.NotEmpty(emitted.Files);
            return;
        }

        Assert.Empty(emitted.Files);
        Assert.Equal(
            [new NativeDiagnostic(SwiftRules.ModuleRefused, NativeSeverity.Error, $"[swift] the option module cannot be \"{module}\": {reason}.", null)],
            emitted.Diagnostics);
    }

    // A contract with no record, union or enum plans its model and its screen provider alone.
    [Fact]
    public void A_contract_with_no_value_type_plans_its_model_and_its_provider_alone()
    {
        var emitted = Run(EmitContextTests.Set(("App.IBoardViewModel", EmitContextTests.Board)));

        Assert.Empty(emitted.Diagnostics);
        Assert.Equal(["Board.swift", "BoardScreenProvider.swift"], emitted.Files.Select(file => file.Path.Relative));
    }

    [Fact]
    public void Lists_inside_lists_and_nullable_lists_and_items_are_read_and_written_in_loops_written_out()
    {
        Assert.Equal(NestSwift, File(Run(EmitContextTests.Set(("App.IValues", Values))), "Nest"));
    }

    [Fact]
    public void A_keyed_union_switches_for_its_key_and_names_ID_through_the_alias_that_ID_s_file_declares()
    {
        var emitted = Run(EmitContextTests.Set(("App.IValues", Values)));

        Assert.Equal(BoardSwift, File(emitted, "Board"));
        Assert.EndsWith("    }\n}\n\ntypealias _OahuOuter_ID = ID\n", File(emitted, "ID"), StringComparison.Ordinal);
        Assert.Equal(1, Count(File(emitted, "ID"), "typealias"));
    }

    [Fact]
    public void A_keyed_record_names_ID_through_the_alias_in_every_place()
    {
        var item = File(Run(EmitContextTests.Set(("App.IValues", Values))), "Item");

        Assert.Contains("    var owner: _OahuOuter_ID\n    var others: [_OahuOuter_ID]\n    var maybe: _OahuOuter_ID?\n", item, StringComparison.Ordinal);
        Assert.Contains("            let _1 = try _OahuOuter_ID._read(&reader)\n", item, StringComparison.Ordinal);
        Assert.Contains("            let _3: _OahuOuter_ID? = try reader.readPresence() ? try _OahuOuter_ID._read(&reader) : nil\n", item, StringComparison.Ordinal);
        Assert.Contains("            try _OahuOuter_ID._write(&writer, value.owner)\n", item, StringComparison.Ordinal);
        var body = item[item.IndexOf("struct ", StringComparison.Ordinal)..];
        Assert.DoesNotContain(" ID", body, StringComparison.Ordinal);
        Assert.DoesNotContain("[ID", body, StringComparison.Ordinal);
    }

    // A row that names ID only inside a list still declares the alias: the declaration follows the text's use.
    [Fact]
    public void A_row_naming_ID_only_in_a_list_declares_the_alias()
    {
        var emitted = Run(EmitContextTests.Set(("App.IRows", """
            oahu 4 contract Rows
            stream 0 list Rows: Row
            type Row = keyed record {Key: string, Others: list<ID>}
            type ID = record {Number: long}
            """)));

        Assert.Empty(emitted.Diagnostics);
        Assert.Equal(
            """
            // Generated by AdamE.Oahu.Build. Do not edit.
            //
            // type Row = keyed record {Key: string, Others: list<ID>}

            import OahuRuntime

            struct Row: Swift.Equatable, Swift.Hashable, Swift.Sendable, OahuRuntime.OahuKeyedRow {
                var key: Swift.String
                var others: [_OahuOuter_ID]

                init(key: Swift.String, others: [_OahuOuter_ID]) {
                    self.key = key
                    self.others = others
                }

                static func _read(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self {
                    try reader.nested { (reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self in
                        let _0 = try reader.readString()
                        var _1: [_OahuOuter_ID] = []
                        var _1l = try reader.readListCount()
                        _1.reserveCapacity(_1l.count)
                        while reader.nextItem(&_1l) {
                            _1.append(try _OahuOuter_ID._read(&reader))
                        }
                        return Self(key: _0, others: _1)
                    }
                }

                static func _write(_ writer: inout OahuRuntime.OahuWriter, _ value: Self) throws(OahuRuntime.OahuWriteError) {
                    try writer.nested { (writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        try writer.writeString(value.key)
                        var _1l = try writer.writeListCount(value.others)
                        while let _1i = writer.nextItem(&_1l) {
                            try _OahuOuter_ID._write(&writer, _1i)
                        }
                    }
                }
            }

            """,
            File(emitted, "Row"));
        Assert.EndsWith("    }\n}\n\ntypealias _OahuOuter_ID = ID\n", File(emitted, "ID"), StringComparison.Ordinal);
    }

    // Every place a row's own declaration can name ID, in a keyed record's field and a keyed union's payload, uses the
    // alias and declares it; the same places outside a row, and a record a row only holds, name ID bare and declare none.
    [Theory]
    [InlineData("ID")]
    [InlineData("ID?")]
    [InlineData("list<ID>")]
    [InlineData("list<ID>?")]
    [InlineData("list<ID?>")]
    [InlineData("list<list<ID>>")]
    [InlineData("list<list<ID?>?>?")]
    public void The_alias_is_declared_exactly_when_a_row_s_own_text_names_ID(string place)
    {
        foreach (var row in new[] { $"keyed record {{Key: string, Value: {place}}}", $"keyed union {{Box {{Key: string, Value: {place}}}, Other {{Key: string}}}}" })
        {
            var emitted = Run(EmitContextTests.Set(("App.IRows", $"oahu 4 contract Rows\nstream 0 list Rows: Row\ntype Row = {row}\ntype ID = record {{Number: long}}")));

            Assert.Empty(emitted.Diagnostics);
            Assert.Contains("_OahuOuter_ID", File(emitted, "Row"), StringComparison.Ordinal);
            Assert.DoesNotContain(" ID", File(emitted, "Row").Split("\n\n", 2)[1], StringComparison.Ordinal);
            Assert.Contains("\ntypealias _OahuOuter_ID = ID\n", File(emitted, "ID"), StringComparison.Ordinal);
        }

        foreach (var plain in new[] { $"record {{Value: {place}}}", $"union {{Box {{Value: {place}}}, Other {{}}}}" })
        {
            var emitted = Run(EmitContextTests.Set(("App.IPlain", $"oahu 4 contract Plain\nstream 0 state Value: Holder\ntype Holder = {plain}\ntype ID = record {{Number: long}}")));

            Assert.Empty(emitted.Diagnostics);
            Assert.DoesNotContain("_OahuOuter", string.Concat(emitted.Files.Select(file => file.Text)), StringComparison.Ordinal);
        }

        var held = Run(EmitContextTests.Set(("App.IHeld", $"oahu 4 contract Held\nstream 0 list Rows: Row\ntype Row = keyed record {{Key: string, Holder: Holder}}\ntype Holder = record {{Value: {place}}}\ntype ID = record {{Number: long}}")));
        Assert.Empty(held.Diagnostics);
        Assert.DoesNotContain("_OahuOuter", string.Concat(held.Files.Select(file => file.Text)), StringComparison.Ordinal);
    }

    // Every contract of the contract model's vectors, through the emitter: the run's check of aliases holds for each.
    [Theory]
    [MemberData(nameof(SignatureTexts.Vectors), MemberType = typeof(SignatureTexts))]
    public void Each_vector_s_aliases_are_declared_exactly_where_used(string vector) =>
        Run(EmitContextTests.Set(($"Vectors.{vector}", System.IO.File.ReadAllText(Path.Combine(SignatureTexts.VectorsDirectory, vector, "signature.txt")).TrimEnd('\n'))));

    // The alias is written only where some row uses the type: a record that is not a row names ID bare, and then ID's
    // file declares no alias.
    [Fact]
    public void ID_used_by_no_row_is_named_bare_and_has_no_alias()
    {
        var emitted = Run(EmitContextTests.Set(("App.IPlain", """
            oahu 4 contract Plain
            stream 0 state Value: Holder
            type Holder = record {Owner: ID, Owners: list<ID>}
            type ID = record {Number: long}
            """)));

        Assert.Empty(emitted.Diagnostics);
        Assert.Contains("    var owner: ID\n    var owners: [ID]\n", File(emitted, "Holder"), StringComparison.Ordinal);
        Assert.DoesNotContain("typealias", File(emitted, "ID"), StringComparison.Ordinal);
        Assert.DoesNotContain("_OahuOuter", string.Concat(emitted.Files.Select(file => file.Text)), StringComparison.Ordinal);
    }

    // Owner holds itself through an optional: its field is stored out of line. Tree and Branch hold each other inline:
    // Tree's field and Branch's case are out of line; Tree's list of itself is not, as an array stores its items apart.
    [Fact]
    public void A_field_or_case_in_its_type_s_cycle_of_inline_storage_is_stored_out_of_line()
    {
        var emitted = Run(EmitContextTests.Set(("App.IValues", Values)));
        var tree = File(emitted, "Tree");

        Assert.Equal(BranchSwift, File(emitted, "Branch"));
        Assert.Contains("    var name: Swift.String\n    @OahuRuntime.OahuIndirect var left: Branch?\n    var children: [Tree]\n", tree, StringComparison.Ordinal);
        Assert.DoesNotContain("indirect", File(emitted, "Nest"), StringComparison.Ordinal);
        Assert.DoesNotContain("indirect", File(emitted, "Board"), StringComparison.Ordinal);
    }

    // A type that only refers to a cycle, and a list of itself alone, store everything inline.
    [Fact]
    public void A_type_outside_the_cycle_it_refers_to_and_a_list_of_itself_are_stored_inline()
    {
        var emitted = Run(EmitContextTests.Set(("App.ICycles", """
            oahu 4 contract Cycles
            stream 0 state Value: Outside
            type Outside = union {Holds {Owner: Owner, Maybe: Owner?}, Folder {Folder: Folder}}
            type Owner = record {Name: string, Manager: Owner?}
            type Folder = record {Name: string, Children: list<Folder>, Parent: list<Folder?>?}
            """)));

        Assert.Empty(emitted.Diagnostics);
        Assert.DoesNotContain("indirect", File(emitted, "Outside"), StringComparison.Ordinal);
        Assert.DoesNotContain("Indirect", File(emitted, "Folder"), StringComparison.Ordinal);
        Assert.Contains("    @OahuRuntime.OahuIndirect var manager: Owner?\n", File(emitted, "Owner"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_union_case_holding_its_own_union_is_indirect()
    {
        var emitted = Run(EmitContextTests.Set(("App.IExpressions", """
            oahu 4 contract Expressions
            stream 0 state Value: Expression
            type Expression = union {Number {Value: double}, Negate {Operand: Expression}, Add {Left: Expression, Right: Expression?}}
            """)));

        Assert.Contains(
            "    case number(value: Swift.Double)\n    indirect case negate(operand: Expression)\n    indirect case add(left: Expression, right: Expression?)\n",
            File(emitted, "Expression"), StringComparison.Ordinal);
    }

    // One type for each link, numbered by {0}, whose field or case's field is of the next, numbered by {1}: a line of the
    // signature.
    public static TheoryData<string, string> Chains => new()
    {
        { "records through a nullable field", "type T{0} = record {{Next: T{1}?}}" },
        { "unions through a case's field", "type T{0} = union {{Stop {{}}, More {{Next: T{1}}}}}" },
    };

    // The cycles of inline storage are found with a stack of the walk's own. The thread here has a stack of 128 KiB, so
    // that the chain is too long for one call inside another for each type. A stack overflow cannot be caught: if the
    // walk goes back to a call for each type, this test does not fail by name. The test host dies with "Stack overflow"
    // and the run ends with fewer tests than it has.
    [Theory]
    [MemberData(nameof(Chains))]
    public void A_chain_of_types_too_long_for_the_stack_is_emitted_with_each_type_inline(string chain, string line)
    {
        const int Length = 1_500;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var signature = new System.Text.StringBuilder("oahu 4 contract Deep\nstream 0 state Top: T0?\n");
        for (var i = 0; i < Length; i++)
            signature.AppendFormat(culture, line, i, i + 1).Append('\n');
        signature.Append(culture, $"type T{Length} = record {{End: int}}");
        var set = EmitContextTests.Set(("App.IDeep", signature.ToString()));

        var emitted = OnASmallStack(() => Run(set));

        Assert.NotEmpty(chain);
        Assert.Empty(emitted.Diagnostics);
        Assert.Equal(Length + 3, emitted.Files.Length);
        for (var i = 0; i <= Length; i++)
            Assert.DoesNotContain("indirect", File(emitted, $"T{i}"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Finding_the_cycles_of_inline_storage_stops_when_cancelled()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var types = EmitContextTests.Parsed("""
            oahu 4 contract Owners
            stream 0 state Value: Owner
            type Owner = record {Name: string, Manager: Owner?}
            """).Types.ToList();

        Assert.Throws<OperationCanceledException>(() => SwiftEmitter.Cycles(types, cancelled.Token));
    }

    // Each keyword is in backticks where it is declared, after a dot and in a pattern, and bare as a label at a call,
    // but inout. A field or label named self is allowed in a case's payload, where Swift takes it.
    [Fact]
    public void A_keyword_is_escaped_where_declared_and_after_a_dot_and_bare_as_a_call_s_label_but_inout()
    {
        var emitted = Run(EmitContextTests.Set(("App.IValues", Values)));

        Assert.Equal(KeywordsSwift, File(emitted, "Keywords"));
        Assert.Contains("    case `init`\n    case `nil`\n    case `true`\n", File(emitted, "Words"), StringComparison.Ordinal);
        Assert.Contains("        default: return .`true`\n", File(emitted, "Words"), StringComparison.Ordinal);
        Assert.Contains("        case .`init`: writer.writeIndex(0, count: 3)\n", File(emitted, "Words"), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Keywords))]
    public void Every_keyword_is_escaped_as_a_field_an_enum_member_a_case_and_a_label(string keyword)
    {
        var name = char.ToUpperInvariant(keyword[0]) + keyword[1..];
        var emitted = Run(EmitContextTests.Set(("App.IWords", $$$"""
            oahu 4 contract Words
            stream 0 state Value: Holder
            stream 1 state Choice: Choice
            stream 2 state Shape: Shape
            type Holder = record {{{{name}}}: string}
            type Choice = enum {{{{name}}}}
            type Shape = union {{{{name}}} {{{{name}}}: int}}
            """)));

        Assert.Empty(emitted.Diagnostics);
        var escaped = $"`{keyword}`";
        var label = keyword == "inout" ? escaped : keyword;
        var holder = File(emitted, "Holder");
        Assert.Contains($"    var {escaped}: Swift.String\n", holder, StringComparison.Ordinal);
        Assert.Contains($"    init({escaped}: Swift.String) {{\n        self.{escaped} = {escaped}\n", holder, StringComparison.Ordinal);
        Assert.Contains($"            return Self({label}: _0)\n", holder, StringComparison.Ordinal);
        Assert.Contains($"            try writer.writeString(value.{escaped})\n", holder, StringComparison.Ordinal);
        var choice = File(emitted, "Choice");
        Assert.Contains($"    case {escaped}\n", choice, StringComparison.Ordinal);
        Assert.Contains($"        default: return .{escaped}\n", choice, StringComparison.Ordinal);
        Assert.Contains($"        case .{escaped}: writer.writeIndex(0, count: 1)\n", choice, StringComparison.Ordinal);
        var shape = File(emitted, "Shape");
        Assert.Contains($"    case {escaped}({escaped}: Swift.Int32)\n", shape, StringComparison.Ordinal);
        Assert.Contains($"                return .{escaped}({label}: _0)\n", shape, StringComparison.Ordinal);
        Assert.Contains($"            case let .{escaped}(_0):\n", shape, StringComparison.Ordinal);
    }

    public static TheoryData<string> Keywords => [.. SwiftNames.Keywords.Where(keyword => keyword != "self").Order(StringComparer.Ordinal)];

    // Words that are contextual in Swift, and words generated code uses itself, need nothing. HashValue is allowed and
    // emitted as it is: docs/contracts.md, Native keywords, says how a screen reads the field beside Hashable's.
    [Theory]
    [InlineData("Some")]
    [InlineData("Any_")]
    [InlineData("Type")]
    [InlineData("None")]
    [InlineData("Get")]
    [InlineData("Indirect")]
    [InlineData("Value")]
    [InlineData("Reader")]
    [InlineData("Writer")]
    [InlineData("Id")]
    [InlineData("HashValue")]
    [InlineData("Description")]
    public void A_contextual_word_is_not_escaped(string name)
    {
        var emitted = Run(EmitContextTests.Set(("App.IWords", $$$"""
            oahu 4 contract Words
            stream 0 state Value: Holder
            type Holder = record {{{{name}}}: string}
            """)));

        Assert.Empty(emitted.Diagnostics);
        Assert.Contains($"    var {NameTable.LowerCamel(name)}: Swift.String\n", File(emitted, "Holder"), StringComparison.Ordinal);
        Assert.DoesNotContain("`", File(emitted, "Holder"), StringComparison.Ordinal);
    }

    // A member named like one Swift gives every generated type is allowed and emitted as it is, as docs/contracts.md,
    // Native keywords, says: a field hashValue beside Hashable's, an enum member allCases beside CaseIterable's, and a
    // field init, which is a keyword and so in backticks. Only a screen's read without a type to choose by is ambiguous.
    [Fact]
    public void A_member_named_like_a_conformance_s_member_is_allowed_as_it_is()
    {
        var emitted = Run(EmitContextTests.Set(("App.ISame", """
            oahu 4 contract Same
            stream 0 state Value: Holder
            stream 1 state Choice: Choice
            stream 2 list Rows: Row
            type Holder = record {HashValue: string, Init: string, Hash: string}
            type Choice = enum {AllCases, HashValue}
            type Row = keyed record {Key: string, HashValue: long}
            """)));

        Assert.Empty(emitted.Diagnostics);
        Assert.Contains("    var hashValue: Swift.String\n    var `init`: Swift.String\n    var hash: Swift.String\n", File(emitted, "Holder"), StringComparison.Ordinal);
        Assert.Contains("            try writer.writeString(value.hashValue)\n            try writer.writeString(value.`init`)\n", File(emitted, "Holder"), StringComparison.Ordinal);
        Assert.Contains("    case allCases\n    case hashValue\n", File(emitted, "Choice"), StringComparison.Ordinal);
        Assert.Contains("    var hashValue: Swift.Int64\n", File(emitted, "Row"), StringComparison.Ordinal);
    }

    // A type may be named as a name generated code uses from a module, since generated code writes that one with its
    // module and the contract's bare; and Type and Protocol, which Swift refuses only as members.
    [Fact]
    public void A_type_named_like_a_platform_or_runtime_type_is_bare_and_the_platform_s_is_qualified()
    {
        var emitted = Run(EmitContextTests.Set(("App.IHostile", """
            oahu 4 contract Hostile
            stream 0 state Value: Holder
            type Holder = record {Text: String, Moment: Date, Span: Duration, Items: Array, Problem: Error, Outcome: Result, Tint: Color, Reading: OahuReader, Paint: OahuColor, Kind: Type, Shape: Protocol, Blob: Data, Real: Real}
            type String = record {Value: string}
            type Date = record {Value: instant}
            type Duration = record {Value: duration}
            type Array = record {Value: list<string>}
            type Error = record {Message: string}
            type Result = union {Error {Cause: Error}, Ok {}}
            type Color = record {Value: color}
            type OahuReader = record {Value: int}
            type OahuColor = enum {Red}
            type Type = record {Value: bool}
            type Protocol = record {Value: long}
            type Data = record {Value: bytes}
            type Real = record {Text: string, Moment: instant, Span: duration, Number: double, Tint: color, Content: bytes}
            """)));

        Assert.Empty(emitted.Diagnostics);
        Assert.Contains(
            "    var text: String\n    var moment: Date\n    var span: Duration\n    var items: Array\n    var problem: Error\n    var outcome: Result\n" +
            "    var tint: Color\n    var reading: OahuReader\n    var paint: OahuColor\n    var kind: Type\n    var shape: Protocol\n    var blob: Data\n",
            File(emitted, "Holder"), StringComparison.Ordinal);
        Assert.Contains("            let _1 = try Date._read(&reader)\n", File(emitted, "Holder"), StringComparison.Ordinal);
        Assert.Contains(
            "    var text: Swift.String\n    var moment: Foundation.Date\n    var span: Swift.Duration\n    var number: Swift.Double\n    var tint: OahuRuntime.OahuColor\n    var content: Foundation.Data\n",
            File(emitted, "Real"), StringComparison.Ordinal);
        Assert.Contains("    case error(cause: Error)\n", File(emitted, "Result"), StringComparison.Ordinal);
        Assert.Contains("struct String: Swift.Equatable, Swift.Hashable, Swift.Sendable {\n    var value: Swift.String\n", File(emitted, "String"), StringComparison.Ordinal);
        Assert.Contains("struct Data: Swift.Equatable, Swift.Hashable, Swift.Sendable {\n    var value: Foundation.Data\n", File(emitted, "Data"), StringComparison.Ordinal);
    }

    // Bytes are Foundation's Data, read and written with try, since the runtime checks a length on each way; the file
    // imports Foundation for them.
    [Fact]
    public void Bytes_are_foundation_s_data_and_the_runtime_s_calls_with_try()
    {
        var emitted = Run(EmitContextTests.Set(("App.IAlbumViewModel",
            "oahu 4 contract Album\nstream 0 state Photo: bytes\nstream 1 state Shelf: Shelf\ntype Shelf = record {Cover: bytes, Back: bytes?, Pages: list<bytes>}")));

        Assert.Empty(emitted.Diagnostics);
        var shelf = File(emitted, "Shelf");
        Assert.Contains("\n\nimport Foundation\nimport OahuRuntime\n\nstruct Shelf", shelf, StringComparison.Ordinal);
        Assert.Contains("    var cover: Foundation.Data\n    var back: Foundation.Data?\n    var pages: [Foundation.Data]\n", shelf, StringComparison.Ordinal);
        Assert.Contains("            let _0 = try reader.readBytes()\n", shelf, StringComparison.Ordinal);
        Assert.Contains("            let _1: Foundation.Data? = try reader.readPresence() ? try reader.readBytes() : nil\n", shelf, StringComparison.Ordinal);
        Assert.Contains("                _2.append(try reader.readBytes())\n", shelf, StringComparison.Ordinal);
        Assert.Contains("            try writer.writeBytes(value.cover)\n", shelf, StringComparison.Ordinal);
        Assert.Contains("                try writer.writeBytes(_1)\n", shelf, StringComparison.Ordinal);
        Assert.Contains("                try writer.writeBytes(_2i)\n", shelf, StringComparison.Ordinal);
        Assert.DoesNotContain(" writer.writeBytes(", shelf.Replace("try writer.writeBytes(", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("try reader.readBytes()", File(emitted, "Album"), StringComparison.Ordinal);
    }

    // A file imports the modules it names with a qualifier, but Swift, in ordinal order: Foundation only for a date or bytes.
    [Fact]
    public void A_file_imports_exactly_the_modules_it_names_but_Swift()
    {
        var emitted = Run(EmitContextTests.Set(("App.IValues", Values)));

        Assert.Contains("\n\nimport Foundation\nimport OahuRuntime\n\nstruct Nest", File(emitted, "Nest"), StringComparison.Ordinal);
        Assert.Contains("\n\nimport OahuRuntime\n\nstruct Owner", File(emitted, "Owner"), StringComparison.Ordinal);
        Assert.All(emitted.Files, file => Assert.DoesNotContain("import Swift\n", file.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void A_record_with_no_field_has_an_empty_initializer_and_codec()
    {
        var emitted = Run(EmitContextTests.Set(("App.IEmpty", """
            oahu 4 contract Empty
            stream 0 state Value: Nothing
            type Nothing = record {}
            """)));

        Assert.Equal(
            """
            // Generated by AdamE.Oahu.Build. Do not edit.
            //
            // type Nothing = record {}

            import OahuRuntime

            struct Nothing: Swift.Equatable, Swift.Hashable, Swift.Sendable {
                init() {
                }

                static func _read(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self {
                    try reader.nested { (reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self in
                        return Self()
                    }
                }

                static func _write(_ writer: inout OahuRuntime.OahuWriter, _ value: Self) throws(OahuRuntime.OahuWriteError) {
                    try writer.nested { (writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                    }
                }
            }

            """,
            File(emitted, "Nothing"));
    }

    [Fact]
    public void A_union_or_enum_of_one_case_reads_it_as_the_default()
    {
        var emitted = Run(EmitContextTests.Set(("App.IValues", Values), ("App.IOne", """
            oahu 4 contract One
            stream 0 state Value: Single
            type Single = enum {Only}
            """)));

        Assert.Contains("            switch try reader.readIndex(count: 1) {\n            default:\n                return .only\n            }\n", File(emitted, "Few"), StringComparison.Ordinal);
        Assert.Contains("        switch try reader.readIndex(count: 1) {\n        default: return .only\n        }\n", File(emitted, "Single"), StringComparison.Ordinal);
    }

    // The name of a device Windows reserves gets the core's underscore in its file's name, and keeps its own in Swift.
    [Fact]
    public void A_type_named_as_a_Windows_device_is_declared_by_its_name_in_a_file_with_an_underscore()
    {
        var emitted = Run(EmitContextTests.Set(("App.IDevice", """
            oahu 4 contract Device
            stream 0 state Value: Aux
            type Aux = record {Name: string}
            """)));

        var file = Assert.Single(emitted.Files, file => file.Path.Stem == "Aux");
        Assert.Equal("Aux_.swift", file.Path.Relative);
        Assert.Contains("\nstruct Aux: ", file.Text, StringComparison.Ordinal);
    }

    // A file's stem of more than 200 characters is the core's OAHU232, and the emitter adds no rule of its own.
    [Fact]
    public void A_type_whose_file_name_is_too_long_is_the_core_s_to_refuse()
    {
        var name = "L" + new string('o', 200);
        var emitted = Run(EmitContextTests.Set(("App.ILong", $"oahu 4 contract Long\nstream 0 state Value: {name}\ntype {name} = record {{Name: string}}")));

        Assert.DoesNotContain(emitted.Files, file => file.Path.Stem == name);
        Assert.Equal(EmitRules.StemTooLong, Assert.Single(emitted.Diagnostics).Id);
    }

    // Every file is ASCII text with line feeds alone, no trailing space and one line feed at its end.
    [Fact]
    public void Every_file_is_ASCII_with_line_feeds_alone_and_one_at_its_end()
    {
        var files = Run(EmitContextTests.Set(("App.IValues", Values))).Files
            .Concat(Run(EmitContextTests.Set(("App.IDownloadViewModel", Download), ("App.IHistoryViewModel", History))).Files);

        Assert.All(files, file =>
        {
            Assert.All(file.Text, c => Assert.True(c == '\n' || (c >= ' ' && c < 0x7F), $"{file.Path.Relative} has U+{(int)c:X4}"));
            Assert.EndsWith("\n", file.Text, StringComparison.Ordinal);
            Assert.False(file.Text.EndsWith("\n\n", StringComparison.Ordinal), $"{file.Path.Relative} ends with an empty line");
            Assert.DoesNotContain("\n\n\n", file.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(" \n", file.Text, StringComparison.Ordinal);
            Assert.StartsWith("// Generated by AdamE.Oahu.Build. Do not edit.\n//\n// ", file.Text, StringComparison.Ordinal);
        });
    }

    // A type two contracts use with one signature line is one declaration and one file; two types of one name and
    // other lines are a clash, named against the first contract in the set's order, which the file is planned for.
    [Fact]
    public void A_type_two_contracts_share_is_one_file_and_two_types_of_one_name_clash()
    {
        var shared = Run(EmitContextTests.Set(("App.IDownloadViewModel", Download), ("App.IHistoryViewModel", History)));
        var clash = Run(Unchecked(
            ("App.IFirst", "oahu 4 contract First\nstream 0 state Value: Owner\ntype Owner = record {Name: string}"),
            ("App.ISecond", "oahu 4 contract Second\nstream 0 state Value: Owner\ntype Owner = record {Name: string, Age: int}")));

        Assert.Empty(shared.Diagnostics);
        Assert.Single(shared.Files, file => file.Path.Stem == "Owner");
        Assert.Equal(
            [Error(EmitRules.NameClash, "contract App.ISecond, type Owner: the generated name Owner is, in the Swift module, the name Owner too, generated for contract App.IFirst, type Owner")],
            clash.Diagnostics);
        // The second contract's model is not planned: its Owner is not generated.
        Assert.Equal(["First.swift", "FirstScreenProvider.swift", "Owner.swift"], clash.Files.Select(file => file.Path.Relative).Order(StringComparer.Ordinal));
        Assert.Equal("// type Owner = record {Name: string}", Assert.Single(clash.Files, file => file.Path.Stem == "Owner").Text.Split('\n')[2]);
    }

    [Theory]
    [InlineData("Swift")]
    [InlineData("Foundation")]
    [InlineData("Observation")]
    [InlineData("OahuRuntime")]
    [InlineData("OahuSwiftUI")]
    [InlineData("SwiftUI")]
    public void A_type_named_like_a_module_generated_code_names_is_OAHU301(string name)
    {
        var emitted = Run(EmitContextTests.Set(("App.IHidden", $"oahu 4 contract Hidden\nstream 0 state Value: Holder\ntype Holder = record {{Value: {name}}}\ntype {name} = record {{Name: string}}")));

        Assert.Equal(
            [Error(SwiftRules.TypeHidesModule, $"contract App.IHidden, type {name}: The type '{name}' cannot be generated for Swift: generated code names the module '{name}', and a type of that name hides it. Rename the type.")],
            emitted.Diagnostics);
        Assert.Equal(["Holder.swift"], emitted.Files.Select(file => file.Path.Relative));
    }

    [Theory]
    [InlineData("Self", "is a Swift keyword")]
    [InlineData("Any", "is a Swift keyword")]
    [InlineData("View", "is the SwiftUI protocol every screen names")]
    public void A_type_named_Self_Any_or_View_is_OAHU302(string name, string why)
    {
        var emitted = Run(EmitContextTests.Set(("App.IRefused", $"oahu 4 contract Refused\nstream 0 state Value: {name}\ntype {name} = union {{Box {{Size: int}}}}")));

        Assert.Equal(
            [Error(SwiftRules.TypeNameRefused, $"contract App.IRefused, type {name}: The type '{name}' cannot be generated for Swift: '{name}' {why}. Rename the type.")],
            emitted.Diagnostics);
        Assert.Empty(emitted.Files);
    }

    // Each member whose Swift name is self is reported, once, and its type is not generated; the others are.
    [Fact]
    public void A_field_enum_member_or_union_case_named_self_is_OAHU303()
    {
        var emitted = Run(EmitContextTests.Set(("App.IMembers", """
            oahu 4 contract Members
            stream 0 state Holder: Holder
            stream 1 state Loud: Loud
            stream 2 state Choice: Choice
            stream 3 state Shape: Shape
            stream 4 state Fine: Fine
            type Holder = record {Name: string, Self: int}
            type Loud = record {SELF: int}
            type Choice = enum {One, Self}
            type Shape = union {Self {Size: int}, Other {}}
            type Fine = union {Box {Self: int}}
            """)));

        Assert.Equal(
            [
                Error(SwiftRules.MemberNamedSelf, "contract App.IMembers, type Holder, Self: The field 'Self' of 'Holder' cannot be generated for Swift: a member cannot be named 'self'. Rename it."),
                Error(SwiftRules.MemberNamedSelf, "contract App.IMembers, type Loud, SELF: The field 'SELF' of 'Loud' cannot be generated for Swift: a member cannot be named 'self'. Rename it."),
                Error(SwiftRules.MemberNamedSelf, "contract App.IMembers, type Choice, Self: The enum member 'Self' of 'Choice' cannot be generated for Swift: a member cannot be named 'self'. Rename it."),
                Error(SwiftRules.MemberNamedSelf, "contract App.IMembers, type Shape, Self: The union case 'Self' of 'Shape' cannot be generated for Swift: a member cannot be named 'self'. Rename it."),
            ],
            emitted.Diagnostics);
        Assert.Equal(["Fine.swift"], emitted.Files.Select(file => file.Path.Relative));
        Assert.Contains("    case box(`self`: Swift.Int32)\n", emitted.Files[0].Text, StringComparison.Ordinal);
        Assert.Contains("                return .box(self: _0)\n", emitted.Files[0].Text, StringComparison.Ordinal);
    }

    // A keyed union's computed key is named key: a case of that name is refused; in a union that is no row it is a case.
    [Fact]
    public void A_case_named_key_in_a_keyed_union_is_OAHU304()
    {
        var emitted = Run(Unchecked(("App.IRows", """
            oahu 4 contract Rows
            stream 0 list Rows: Row
            stream 1 list Loud: Loud
            stream 2 state Plain: Plain
            type Row = keyed union {Key {Key: string}, Other {Key: string}}
            type Loud = keyed union {KEY {Key: string}}
            type Plain = union {Key {Key: string}}
            """)));

        Assert.Equal(
            [
                Error(SwiftRules.CaseNamedKey, "contract App.IRows, type Row, Key: The case 'Key' of the keyed union 'Row' cannot be generated for Swift: 'key' is the row's key. Rename the case."),
                Error(SwiftRules.CaseNamedKey, "contract App.IRows, type Loud, KEY: The case 'KEY' of the keyed union 'Loud' cannot be generated for Swift: 'key' is the row's key. Rename the case."),
            ],
            emitted.Diagnostics);
        Assert.Contains("    case key(key: Swift.String)\n", File(emitted, "Plain"), StringComparison.Ordinal);
    }

    // Two names that become one in Swift are the core's clash, about the second, in the scope they meet in.
    [Fact]
    public void Two_names_with_one_Swift_spelling_are_OAHU231_in_their_scope()
    {
        var emitted = Run(Unchecked(("App.IClash", """
            oahu 4 contract Clash
            stream 0 state Holder: Holder
            stream 1 state Choice: Choice
            stream 2 state Shape: Shape
            type Holder = record {URL: string, Url: string}
            type Choice = enum {On, ON}
            type Shape = union {Box {Size: int, SIZE: int}, BOX {}}
            """)));

        Assert.Equal(
            [
                Error(EmitRules.NameClash, "contract App.IClash, type Holder, Url: the generated name url is, in record Holder, the name url too, generated for contract App.IClash, type Holder, URL"),
                Error(EmitRules.NameClash, "contract App.IClash, type Choice, ON: the generated name on is, in enum Choice, the name on too, generated for contract App.IClash, type Choice, On"),
                Error(EmitRules.NameClash, "contract App.IClash, type Shape, Box.SIZE: the generated name size is, in case Shape.Box, the name size too, generated for contract App.IClash, type Shape, Box.Size"),
                Error(EmitRules.NameClash, "contract App.IClash, type Shape, BOX: the generated name box is, in union Shape, the name box too, generated for contract App.IClash, type Shape, Box"),
            ],
            emitted.Diagnostics);
        Assert.Empty(emitted.Files);
    }

    // A type whose own name is refused declares nothing more, so its member named self is not reported beside it.
    [Fact]
    public void One_problem_is_one_diagnostic()
    {
        var emitted = Run(EmitContextTests.Set(("App.IOnce", "oahu 4 contract Once\nstream 0 state Value: View\ntype View = record {Self: int}")));

        Assert.Equal(SwiftRules.TypeNameRefused, Assert.Single(emitted.Diagnostics).Id);
    }

    [Fact]
    public void The_Swift_IDs_are_in_Swift_s_range_and_differ()
    {
        string[] ids = [SwiftRules.TypeHidesModule, SwiftRules.TypeNameRefused, SwiftRules.MemberNamedSelf, SwiftRules.CaseNamedKey];

        Assert.Equal(["OAHU301", "OAHU302", "OAHU303", "OAHU304"], ids);
        Assert.All(ids, id => Assert.True(NativeLanguage.Swift.Owns(id)));
    }

    // Runs the emitter, and checks of every run that each alias a file names is declared once in the run, and that
    // each one declared is named.
    internal static Emitted Run(ContractSet set)
    {
        var emitted = EmitContextTests.Run(new SwiftEmitter(), set);
        AliasesDeclaredExactlyWhereUsed(emitted);
        return emitted;
    }

    private static void AliasesDeclaredExactlyWhereUsed(Emitted emitted)
    {
        var declarations = emitted.Files
            .SelectMany(file => Regex.Matches(file.Text, @"^typealias (_OahuOuter_\w+) = (\w+)$", RegexOptions.Multiline))
            .Select(match => (Alias: match.Groups[1].Value, Type: match.Groups[2].Value))
            .ToList();
        var used = emitted.Files
            .SelectMany(file => Regex.Matches(Regex.Replace(file.Text, @"^typealias .*$", "", RegexOptions.Multiline), @"_OahuOuter_\w+"))
            .Select(match => match.Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.All(declarations, declaration => Assert.Equal(SwiftNames.Alias(declaration.Type), declaration.Alias));
        Assert.Equal(declarations.Count, declarations.Select(declaration => declaration.Alias).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(used.Order(StringComparer.Ordinal), declarations.Select(declaration => declaration.Alias).Order(StringComparer.Ordinal));
    }

    internal static string File(Emitted emitted, string stem) => Assert.Single(emitted.Files, file => file.Path.Stem == stem).Text;

    // Runs the code on a thread with a stack of 128 KiB, as the analyzer's tests of a long chain do, and gives what it
    // returns or throws.
    private static T OnASmallStack<T>(Func<T> run)
    {
        T result = default!;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? thrown = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = run();
                }
                catch (Exception exception)
                {
                    thrown = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception);
                }
            },
            maxStackSize: 128 * 1024);
        thread.Start();
        thread.Join();
        thrown?.Throw();
        return result;
    }

    private static int Count(string text, string part) => (text.Length - text.Replace(part, "", StringComparison.Ordinal).Length) / part.Length;

    internal static NativeDiagnostic Error(string id, string message) => new(id, NativeSeverity.Error, "[swift] " + message, EmitContextTests.HandPath);

    // The contracts as one assembly registers them, not checked by the contract set's rules: for names that the set
    // refuses, which an emitter does not rely on.
    internal static ContractSet Unchecked(params (string FullName, string Signature)[] contracts) =>
        new(
            ImmutableArray.Create(EmitContextTests.HandPath),
            contracts.Select(contract => new SetContract(
                new StampedContract(contract.FullName, "App", contract.Signature, ContractSignature.Parse(contract.Signature).Model!),
                ImmutableArray.Create(EmitContextTests.HandPath))).ToImmutableArray(),
            ImmutableArray<NativeDiagnostic>.Empty);

    private const string PrioritySwift = """
            // Generated by AdamE.Oahu.Build. Do not edit.
            //
            // type Priority = enum {Low, Normal, High, Default}

            import OahuRuntime

            enum Priority: Swift.Equatable, Swift.Hashable, Swift.Sendable, Swift.CaseIterable {
                case low
                case normal
                case high
                case `default`

                static func _read(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self {
                    switch try reader.readIndex(count: 4) {
                    case 0: return .low
                    case 1: return .normal
                    case 2: return .high
                    default: return .`default`
                    }
                }

                static func _write(_ writer: inout OahuRuntime.OahuWriter, _ value: Self) throws(OahuRuntime.OahuWriteError) {
                    switch value {
                    case .low: writer.writeIndex(0, count: 4)
                    case .normal: writer.writeIndex(1, count: 4)
                    case .high: writer.writeIndex(2, count: 4)
                    case .`default`: writer.writeIndex(3, count: 4)
                    }
                }
            }

            """;

    private const string DestinationSwift = """
            // Generated by AdamE.Oahu.Build. Do not edit.
            //
            // type Destination = record {Folder: string, Overwrite: bool, Priority: Priority, Tags: list<string>}

            import OahuRuntime

            struct Destination: Swift.Equatable, Swift.Hashable, Swift.Sendable {
                var folder: Swift.String
                var overwrite: Swift.Bool
                var priority: Priority
                var tags: [Swift.String]

                init(folder: Swift.String, overwrite: Swift.Bool, priority: Priority, tags: [Swift.String]) {
                    self.folder = folder
                    self.overwrite = overwrite
                    self.priority = priority
                    self.tags = tags
                }

                static func _read(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self {
                    try reader.nested { (reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self in
                        let _0 = try reader.readString()
                        let _1 = try reader.readBool()
                        let _2 = try Priority._read(&reader)
                        var _3: [Swift.String] = []
                        var _3l = try reader.readListCount()
                        _3.reserveCapacity(_3l.count)
                        while reader.nextItem(&_3l) {
                            _3.append(try reader.readString())
                        }
                        return Self(folder: _0, overwrite: _1, priority: _2, tags: _3)
                    }
                }

                static func _write(_ writer: inout OahuRuntime.OahuWriter, _ value: Self) throws(OahuRuntime.OahuWriteError) {
                    try writer.nested { (writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        try writer.writeString(value.folder)
                        writer.writeBool(value.overwrite)
                        try Priority._write(&writer, value.priority)
                        var _3l = try writer.writeListCount(value.tags)
                        while let _3i = writer.nextItem(&_3l) {
                            try writer.writeString(_3i)
                        }
                    }
                }
            }

            """;

    private const string OwnerSwift = """
            // Generated by AdamE.Oahu.Build. Do not edit.
            //
            // type Owner = record {Name: string, Manager: Owner?}

            import OahuRuntime

            struct Owner: Swift.Equatable, Swift.Hashable, Swift.Sendable {
                var name: Swift.String
                @OahuRuntime.OahuIndirect var manager: Owner?

                init(name: Swift.String, manager: Owner?) {
                    self.name = name
                    self.manager = manager
                }

                static func _read(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self {
                    try reader.nested { (reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self in
                        let _0 = try reader.readString()
                        let _1: Owner? = try reader.readPresence() ? try Owner._read(&reader) : nil
                        return Self(name: _0, manager: _1)
                    }
                }

                static func _write(_ writer: inout OahuRuntime.OahuWriter, _ value: Self) throws(OahuRuntime.OahuWriteError) {
                    try writer.nested { (writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        try writer.writeString(value.name)
                        if let _1 = value.manager {
                            writer.writePresence(true)
                            try Owner._write(&writer, _1)
                        } else {
                            writer.writePresence(false)
                        }
                    }
                }
            }

            """;

    private const string PartRowSwift = """
            // Generated by AdamE.Oahu.Build. Do not edit.
            //
            // type PartRow = keyed record {Key: string, Name: string, Bytes: long, Tint: color}

            import OahuRuntime

            struct PartRow: Swift.Equatable, Swift.Hashable, Swift.Sendable, OahuRuntime.OahuKeyedRow {
                var key: Swift.String
                var name: Swift.String
                var bytes: Swift.Int64
                var tint: OahuRuntime.OahuColor

                init(key: Swift.String, name: Swift.String, bytes: Swift.Int64, tint: OahuRuntime.OahuColor) {
                    self.key = key
                    self.name = name
                    self.bytes = bytes
                    self.tint = tint
                }

                static func _read(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self {
                    try reader.nested { (reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self in
                        let _0 = try reader.readString()
                        let _1 = try reader.readString()
                        let _2 = try reader.readLong()
                        let _3 = try reader.readColor()
                        return Self(key: _0, name: _1, bytes: _2, tint: _3)
                    }
                }

                static func _write(_ writer: inout OahuRuntime.OahuWriter, _ value: Self) throws(OahuRuntime.OahuWriteError) {
                    try writer.nested { (writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        try writer.writeString(value.key)
                        try writer.writeString(value.name)
                        writer.writeLong(value.bytes)
                        writer.writeColor(value.tint)
                    }
                }
            }

            """;

    private const string DownloadStatusSwift = """
            // Generated by AdamE.Oahu.Build. Do not edit.
            //
            // type DownloadStatus = union {Waiting {}, Running {Fraction: double, Attempt: int}, Failed {Reason: string, ReportedBy: Owner?}, Default {Took: duration, At: instant}}

            import Foundation
            import OahuRuntime

            enum DownloadStatus: Swift.Equatable, Swift.Hashable, Swift.Sendable {
                case waiting
                case running(fraction: Swift.Double, attempt: Swift.Int32)
                case failed(reason: Swift.String, reportedBy: Owner?)
                case `default`(took: Swift.Duration, at: Foundation.Date)

                static func _read(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self {
                    try reader.nested { (reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self in
                        switch try reader.readIndex(count: 4) {
                        case 0:
                            return .waiting
                        case 1:
                            let _0 = try reader.readDouble()
                            let _1 = try reader.readInt()
                            return .running(fraction: _0, attempt: _1)
                        case 2:
                            let _0 = try reader.readString()
                            let _1: Owner? = try reader.readPresence() ? try Owner._read(&reader) : nil
                            return .failed(reason: _0, reportedBy: _1)
                        default:
                            let _0 = try reader.readDuration()
                            let _1 = try reader.readInstant()
                            return .`default`(took: _0, at: _1)
                        }
                    }
                }

                static func _write(_ writer: inout OahuRuntime.OahuWriter, _ value: Self) throws(OahuRuntime.OahuWriteError) {
                    try writer.nested { (writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        switch value {
                        case .waiting:
                            writer.writeIndex(0, count: 4)
                        case let .running(_0, _1):
                            writer.writeIndex(1, count: 4)
                            writer.writeDouble(_0)
                            writer.writeInt(_1)
                        case let .failed(_0, _1):
                            writer.writeIndex(2, count: 4)
                            try writer.writeString(_0)
                            if let _1 {
                                writer.writePresence(true)
                                try Owner._write(&writer, _1)
                            } else {
                                writer.writePresence(false)
                            }
                        case let .`default`(_0, _1):
                            writer.writeIndex(3, count: 4)
                            try writer.writeDuration(_0)
                            try writer.writeInstant(_1)
                        }
                    }
                }
            }

            """;

    private const string NestSwift = """
            // Generated by AdamE.Oahu.Build. Do not edit.
            //
            // type Nest = record {Grid: list<list<string>?>, Maybe: list<Owner?>?, When: list<instant>, Deep: list<list<list<int>>>}

            import Foundation
            import OahuRuntime

            struct Nest: Swift.Equatable, Swift.Hashable, Swift.Sendable {
                var grid: [[Swift.String]?]
                var maybe: [Owner?]?
                var when: [Foundation.Date]
                var deep: [[[Swift.Int32]]]

                init(grid: [[Swift.String]?], maybe: [Owner?]?, when: [Foundation.Date], deep: [[[Swift.Int32]]]) {
                    self.grid = grid
                    self.maybe = maybe
                    self.when = when
                    self.deep = deep
                }

                static func _read(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self {
                    try reader.nested { (reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self in
                        var _0: [[Swift.String]?] = []
                        var _0l = try reader.readListCount()
                        _0.reserveCapacity(_0l.count)
                        while reader.nextItem(&_0l) {
                            var _0_1: [Swift.String]? = nil
                            if try reader.readPresence() {
                                var _0_1v: [Swift.String] = []
                                var _0_1l = try reader.readListCount()
                                _0_1v.reserveCapacity(_0_1l.count)
                                while reader.nextItem(&_0_1l) {
                                    _0_1v.append(try reader.readString())
                                }
                                _0_1 = _0_1v
                            }
                            _0.append(_0_1)
                        }
                        var _1: [Owner?]? = nil
                        if try reader.readPresence() {
                            var _1v: [Owner?] = []
                            var _1l = try reader.readListCount()
                            _1v.reserveCapacity(_1l.count)
                            while reader.nextItem(&_1l) {
                                _1v.append(try reader.readPresence() ? try Owner._read(&reader) : nil)
                            }
                            _1 = _1v
                        }
                        var _2: [Foundation.Date] = []
                        var _2l = try reader.readListCount()
                        _2.reserveCapacity(_2l.count)
                        while reader.nextItem(&_2l) {
                            _2.append(try reader.readInstant())
                        }
                        var _3: [[[Swift.Int32]]] = []
                        var _3l = try reader.readListCount()
                        _3.reserveCapacity(_3l.count)
                        while reader.nextItem(&_3l) {
                            var _3_1: [[Swift.Int32]] = []
                            var _3_1l = try reader.readListCount()
                            _3_1.reserveCapacity(_3_1l.count)
                            while reader.nextItem(&_3_1l) {
                                var _3_2: [Swift.Int32] = []
                                var _3_2l = try reader.readListCount()
                                _3_2.reserveCapacity(_3_2l.count)
                                while reader.nextItem(&_3_2l) {
                                    _3_2.append(try reader.readInt())
                                }
                                _3_1.append(_3_2)
                            }
                            _3.append(_3_1)
                        }
                        return Self(grid: _0, maybe: _1, when: _2, deep: _3)
                    }
                }

                static func _write(_ writer: inout OahuRuntime.OahuWriter, _ value: Self) throws(OahuRuntime.OahuWriteError) {
                    try writer.nested { (writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        var _0l = try writer.writeListCount(value.grid)
                        while let _0i = writer.nextItem(&_0l) {
                            if let _0i {
                                writer.writePresence(true)
                                var _0_1l = try writer.writeListCount(_0i)
                                while let _0_1i = writer.nextItem(&_0_1l) {
                                    try writer.writeString(_0_1i)
                                }
                            } else {
                                writer.writePresence(false)
                            }
                        }
                        if let _1 = value.maybe {
                            writer.writePresence(true)
                            var _1l = try writer.writeListCount(_1)
                            while let _1i = writer.nextItem(&_1l) {
                                if let _1i {
                                    writer.writePresence(true)
                                    try Owner._write(&writer, _1i)
                                } else {
                                    writer.writePresence(false)
                                }
                            }
                        } else {
                            writer.writePresence(false)
                        }
                        var _2l = try writer.writeListCount(value.when)
                        while let _2i = writer.nextItem(&_2l) {
                            try writer.writeInstant(_2i)
                        }
                        var _3l = try writer.writeListCount(value.deep)
                        while let _3i = writer.nextItem(&_3l) {
                            var _3_1l = try writer.writeListCount(_3i)
                            while let _3_1i = writer.nextItem(&_3_1l) {
                                var _3_2l = try writer.writeListCount(_3_1i)
                                while let _3_2i = writer.nextItem(&_3_2l) {
                                    writer.writeInt(_3_2i)
                                }
                            }
                        }
                    }
                }
            }

            """;

    private const string BoardSwift = """
            // Generated by AdamE.Oahu.Build. Do not edit.
            //
            // type Board = keyed union {Header {Key: string, Title: string}, Card {Text: string, Key: string, Owner: ID?}, Ids {Key: string, All: list<ID>}}

            import OahuRuntime

            enum Board: Swift.Equatable, Swift.Hashable, Swift.Sendable, OahuRuntime.OahuKeyedRow {
                case header(key: Swift.String, title: Swift.String)
                case card(text: Swift.String, key: Swift.String, owner: _OahuOuter_ID?)
                case ids(key: Swift.String, all: [_OahuOuter_ID])

                var key: Swift.String {
                    switch self {
                    case let .header(_0, _): return _0
                    case let .card(_, _1, _): return _1
                    case let .ids(_0, _): return _0
                    }
                }

                static func _read(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self {
                    try reader.nested { (reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self in
                        switch try reader.readIndex(count: 3) {
                        case 0:
                            let _0 = try reader.readString()
                            let _1 = try reader.readString()
                            return .header(key: _0, title: _1)
                        case 1:
                            let _0 = try reader.readString()
                            let _1 = try reader.readString()
                            let _2: _OahuOuter_ID? = try reader.readPresence() ? try _OahuOuter_ID._read(&reader) : nil
                            return .card(text: _0, key: _1, owner: _2)
                        default:
                            let _0 = try reader.readString()
                            var _1: [_OahuOuter_ID] = []
                            var _1l = try reader.readListCount()
                            _1.reserveCapacity(_1l.count)
                            while reader.nextItem(&_1l) {
                                _1.append(try _OahuOuter_ID._read(&reader))
                            }
                            return .ids(key: _0, all: _1)
                        }
                    }
                }

                static func _write(_ writer: inout OahuRuntime.OahuWriter, _ value: Self) throws(OahuRuntime.OahuWriteError) {
                    try writer.nested { (writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        switch value {
                        case let .header(_0, _1):
                            writer.writeIndex(0, count: 3)
                            try writer.writeString(_0)
                            try writer.writeString(_1)
                        case let .card(_0, _1, _2):
                            writer.writeIndex(1, count: 3)
                            try writer.writeString(_0)
                            try writer.writeString(_1)
                            if let _2 {
                                writer.writePresence(true)
                                try _OahuOuter_ID._write(&writer, _2)
                            } else {
                                writer.writePresence(false)
                            }
                        case let .ids(_0, _1):
                            writer.writeIndex(2, count: 3)
                            try writer.writeString(_0)
                            var _1l = try writer.writeListCount(_1)
                            while let _1i = writer.nextItem(&_1l) {
                                try _OahuOuter_ID._write(&writer, _1i)
                            }
                        }
                    }
                }
            }

            """;

    private const string BranchSwift = """
            // Generated by AdamE.Oahu.Build. Do not edit.
            //
            // type Branch = union {Leaf {}, Node {Tree: Tree, Next: Branch?}}

            import OahuRuntime

            enum Branch: Swift.Equatable, Swift.Hashable, Swift.Sendable {
                case leaf
                indirect case node(tree: Tree, next: Branch?)

                static func _read(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self {
                    try reader.nested { (reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self in
                        switch try reader.readIndex(count: 2) {
                        case 0:
                            return .leaf
                        default:
                            let _0 = try Tree._read(&reader)
                            let _1: Branch? = try reader.readPresence() ? try Branch._read(&reader) : nil
                            return .node(tree: _0, next: _1)
                        }
                    }
                }

                static func _write(_ writer: inout OahuRuntime.OahuWriter, _ value: Self) throws(OahuRuntime.OahuWriteError) {
                    try writer.nested { (writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        switch value {
                        case .leaf:
                            writer.writeIndex(0, count: 2)
                        case let .node(_0, _1):
                            writer.writeIndex(1, count: 2)
                            try Tree._write(&writer, _0)
                            if let _1 {
                                writer.writePresence(true)
                                try Branch._write(&writer, _1)
                            } else {
                                writer.writePresence(false)
                            }
                        }
                    }
                }
            }

            """;

    private const string KeywordsSwift = """
            // Generated by AdamE.Oahu.Build. Do not edit.
            //
            // type Keywords = union {Default {Class: string, Inout: int, Self: bool, In: list<Words>?}, Repeat {}}

            import OahuRuntime

            enum Keywords: Swift.Equatable, Swift.Hashable, Swift.Sendable {
                case `default`(`class`: Swift.String, `inout`: Swift.Int32, `self`: Swift.Bool, `in`: [Words]?)
                case `repeat`

                static func _read(_ reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self {
                    try reader.nested { (reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Self in
                        switch try reader.readIndex(count: 2) {
                        case 0:
                            let _0 = try reader.readString()
                            let _1 = try reader.readInt()
                            let _2 = try reader.readBool()
                            var _3: [Words]? = nil
                            if try reader.readPresence() {
                                var _3v: [Words] = []
                                var _3l = try reader.readListCount()
                                _3v.reserveCapacity(_3l.count)
                                while reader.nextItem(&_3l) {
                                    _3v.append(try Words._read(&reader))
                                }
                                _3 = _3v
                            }
                            return .`default`(class: _0, `inout`: _1, self: _2, in: _3)
                        default:
                            return .`repeat`
                        }
                    }
                }

                static func _write(_ writer: inout OahuRuntime.OahuWriter, _ value: Self) throws(OahuRuntime.OahuWriteError) {
                    try writer.nested { (writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
                        switch value {
                        case let .`default`(_0, _1, _2, _3):
                            writer.writeIndex(0, count: 2)
                            try writer.writeString(_0)
                            writer.writeInt(_1)
                            writer.writeBool(_2)
                            if let _3 {
                                writer.writePresence(true)
                                var _3l = try writer.writeListCount(_3)
                                while let _3i = writer.nextItem(&_3l) {
                                    try Words._write(&writer, _3i)
                                }
                            } else {
                                writer.writePresence(false)
                            }
                        case .`repeat`:
                            writer.writeIndex(1, count: 2)
                        }
                    }
                }
            }

            """;
}

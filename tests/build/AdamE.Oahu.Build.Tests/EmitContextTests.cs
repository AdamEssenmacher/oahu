using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AdamE.Oahu.Analyzers.Model;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The seam between the core and an emitter, run with the fake emitter over contracts whose signatures are written by
/// hand: the options are checked before the emitter runs, the planned files come out in ordinal order with line feeds,
/// every path is checked and named by what it was planned for, the same input gives the same bytes, and an emitter
/// that breaks the seam's rules is refused.
/// </summary>
public sealed class EmitContextTests
{
    internal const string Board = "oahu 3 contract Board\nstream 0 state Title: string";

    internal const string Clock = """
        oahu 3 contract Clock
        stream 0 state Now: Time
        type Time = record {Hour: int, Zone: Zone}
        type Zone = enum {Utc, Local}
        """;

    internal static readonly string HandPath = Path.GetFullPath("App.dll");

    internal static readonly IReadOnlyDictionary<string, string> Module = new Dictionary<string, string> { ["module"] = "App" };

    [Fact]
    public void The_fake_plans_a_shared_file_and_a_file_for_each_contract_and_type_in_ordinal_order()
    {
        var emitted = Run(new FakeEmitter(), Set(("App.IBoardViewModel", Board), ("App.IClockViewModel", Clock)));

        Assert.Empty(emitted.Diagnostics);
        Assert.Equal("swift", emitted.Language);
        Assert.Equal(
            ["Contracts/Board/Board.swift", "Contracts/Clock/Clock.swift", "Contracts/Clock/Types/Time.swift", "Contracts/Clock/Types/Zone.swift", "Oahu.swift"],
            emitted.Files.Select(file => file.Path.Relative));
        Assert.Equal("// fake\n// Board, Clock\n", emitted.Files[^1].Text);
    }

    // What the fake plans is what an owned folder writes: the folder then checks current, with the bytes planned.
    [Fact]
    public void The_planned_files_write_to_an_owned_folder_that_then_checks_current()
    {
        var emitted = Run(new FakeEmitter(), Set(("App.IBoardViewModel", Board), ("App.IClockViewModel", Clock)));
        var folder = Directory.CreateTempSubdirectory("oahu-emit-");
        try
        {
            var written = OwnedFolder.Write(folder.FullName, emitted.Language, emitted.Files, [HandPath], TestContext.Current.CancellationToken);
            var checkedAfter = OwnedFolder.Check(folder.FullName, emitted.Language, emitted.Files, [HandPath], TestContext.Current.CancellationToken);

            Assert.Empty(written.Diagnostics);
            Assert.True(checkedAfter.IsCurrent);
            Assert.All(emitted.Files, file => Assert.Equal(
                Encoding.UTF8.GetBytes(file.Text),
                File.ReadAllBytes(Path.Combine(folder.FullName, file.Path.Relative.Replace('/', Path.DirectorySeparatorChar)))));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_kotlin_emitter_plans_kt_files()
    {
        var emitted = Run(new FakeEmitter("kotlin"), Set(("App.IBoardViewModel", Board)));

        Assert.Equal("kotlin", emitted.Language);
        Assert.Equal(["Contracts/Board/Board.kt", "Oahu.kt"], emitted.Files.Select(file => file.Path.Relative));
    }

    // Determinism: the files are in ordinal order of their paths whatever order the emitter adds them in.
    [Fact]
    public void The_files_are_in_ordinal_order_whatever_order_they_are_added_in()
    {
        var set = Set(("App.IBoardViewModel", Board), ("App.IClockViewModel", Clock));

        var forward = Run(new FakeEmitter(), set);
        var backward = Run(new FakeEmitter { Reversed = true }, set);

        Assert.Equal(forward, backward);
        Assert.Equal(forward.Files.Select(file => file.Path.Relative).Order(StringComparer.Ordinal), forward.Files.Select(file => file.Path.Relative));
    }

    // Determinism: two runs over the same contracts, given in another order and at another time, plan the same bytes.
    [Fact]
    public void The_same_contracts_give_the_same_bytes_whatever_order_they_are_given_in()
    {
        var one = Run(new FakeEmitter(), Set(("App.IBoardViewModel", Board), ("App.IClockViewModel", Clock)));
        var two = Run(new FakeEmitter(), Set(("App.IClockViewModel", Clock), ("App.IBoardViewModel", Board)));

        Assert.Equal(one, two);
        Assert.Equal(Bytes(one), Bytes(two));
    }

    // Determinism: the text is written with line feeds alone, whatever line breaks the emitter writes.
    [Fact]
    public void Line_breaks_are_line_feeds()
    {
        var emitted = Run(
            new DelegateEmitter(context => context.AddFile(Swift([], "Lines"), ModelRef.Run, "one\r\ntwo\rthree\n")),
            Set());

        Assert.Equal("one\ntwo\nthree\n", Assert.Single(emitted.Files).Text);
    }

    [Fact]
    public void A_required_option_not_given_is_reported_and_the_emitter_does_not_run()
    {
        var fake = new FakeEmitter();

        var emitted = EmitContext.Run(fake, Set(("App.IBoardViewModel", Board)), new Dictionary<string, string>(), TestContext.Current.CancellationToken);

        Assert.Null(fake.Kept);
        Assert.Empty(emitted.Files);
        Assert.Equal([new NativeDiagnostic(NativeRules.OptionInvalid, NativeSeverity.Error, "[swift] the option module is required.", null)], emitted.Diagnostics);
    }

    [Fact]
    public void Options_the_emitter_does_not_take_and_values_it_refuses_are_reported_in_order_of_their_names()
    {
        var options = new Dictionary<string, string> { ["zone"] = "x", ["module"] = "", ["also"] = "y" };

        var emitted = EmitContext.Run(new FakeEmitter(), Set(), options, TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                "[swift] the option also is not one the swift emitter takes, which takes header, module.",
                "[swift] the option module cannot be \"\": a module has a name.",
                "[swift] the option zone is not one the swift emitter takes, which takes header, module.",
            ],
            emitted.Diagnostics.Select(diagnostic => diagnostic.Message));
        Assert.All(emitted.Diagnostics, diagnostic => Assert.Equal(NativeRules.OptionInvalid, diagnostic.Id));
    }

    [Fact]
    public void A_validator_may_refuse_with_an_ID_of_the_language()
    {
        var emitter = new DelegateEmitter(_ => { }, "kotlin", new EmitterOption("package", true, _ => ("OAHU401", "it is inside Oahu's own package")));

        var emitted = EmitContext.Run(emitter, Set(), new Dictionary<string, string> { ["package"] = "com.adamessenmacher.oahu.x" }, TestContext.Current.CancellationToken);

        Assert.Equal(
            [new NativeDiagnostic("OAHU401", NativeSeverity.Error, "[kotlin] the option package cannot be \"com.adamessenmacher.oahu.x\": it is inside Oahu's own package.", null)],
            emitted.Diagnostics);
    }

    [Fact]
    public void A_validator_may_not_refuse_with_an_ID_of_another_range()
    {
        var emitter = new DelegateEmitter(_ => { }, "swift", new EmitterOption("module", true, _ => ("OAHU401", "no")));

        Failed(EmitContext.Run(emitter, Set(), Module, TestContext.Current.CancellationToken), typeof(ArgumentException));
    }

    [Fact]
    public void An_emitter_with_two_options_of_one_name_or_of_no_language_is_refused()
    {
        Failed(RunFailing(new DelegateEmitter(_ => { }, "swift", new EmitterOption("a", false), new EmitterOption("a", true)), Set()), typeof(ArgumentException));
        Failed(RunFailing(new DelegateEmitter(_ => { }, "java"), Set()), typeof(ArgumentException));
    }

    [Fact]
    public void An_option_the_emitter_did_not_declare_cannot_be_read()
    {
        Failed(RunFailing(new DelegateEmitter(context => context.Option("module")), Set()), typeof(ArgumentException));
    }

    [Theory]
    [InlineData("swift", "OAHU300")]
    [InlineData("kotlin", "OAHU400")]
    public void A_contract_the_emitter_refuses_is_reported_on_its_assembly_and_has_no_files(string language, string id)
    {
        var emitted = Run(new FakeEmitter(language) { Refuses = "Board" }, Set(("App.IBoardViewModel", Board), ("App.IClockViewModel", Clock)));

        Assert.Equal(
            [new NativeDiagnostic(id, NativeSeverity.Error, $"[{language}] contract App.IBoardViewModel: the fake emitter refuses this contract", HandPath)],
            emitted.Diagnostics);
        Assert.DoesNotContain(emitted.Files, file => file.Path.Relative.StartsWith("Contracts/Board/", StringComparison.Ordinal));
        Assert.Contains(emitted.Files, file => file.Path.Relative.StartsWith("Contracts/Clock/", StringComparison.Ordinal));
    }

    [Fact]
    public void A_diagnostic_names_the_type_and_members_it_is_about()
    {
        var emitted = Run(
            new DelegateEmitter(context =>
            {
                var clock = context.Contracts.Contracts[0];
                context.Report(EmitRules.ReservedName, new ModelRef(clock, "Time", ImmutableArray.Create("Hour")), "one");
                context.Report(EmitRules.ReservedName, new ModelRef(clock, Members: ImmutableArray.Create("Now")), "two");
                context.Report(EmitRules.ReservedName, ModelRef.Run, "three");
            }),
            Set(("App.IClockViewModel", Clock)));

        Assert.Equal(
            ["[swift] contract App.IClockViewModel, type Time, Hour: one", "[swift] contract App.IClockViewModel, Now: two", "[swift] three"],
            emitted.Diagnostics.Select(diagnostic => diagnostic.Message));
        Assert.Equal([HandPath, HandPath, null], emitted.Diagnostics.Select(diagnostic => diagnostic.Assembly));
    }

    [Theory]
    [InlineData("OAHU205")]
    [InlineData("OAHU229")]
    [InlineData("OAHU260")]
    [InlineData("OAHU299")]
    [InlineData("OAHU350")]
    [InlineData("OAHU400")]
    [InlineData("OAHU035")]
    [InlineData("OAHU30")]
    [InlineData("oahu300")]
    public void A_swift_emitter_reports_only_the_common_range_and_its_own(string id)
    {
        Failed(RunFailing(new DelegateEmitter(context => context.Report(id, ModelRef.Run, "no")), Set()), typeof(ArgumentException));
    }

    [Fact]
    public void A_reference_to_no_contract_of_the_set_is_refused()
    {
        var other = Set(("App.IBoardViewModel", Board)).Contracts[0];

        Failed(RunFailing(new DelegateEmitter(context => context.Report(EmitRules.NameClash, new ModelRef(other), "no")), Set(("App.IBoardViewModel", Board))), typeof(ArgumentException));
        Failed(RunFailing(new DelegateEmitter(context => context.Report(EmitRules.NameClash, new ModelRef(null, "Time"), "no")), Set()), typeof(ArgumentException));
        Failed(RunFailing(new DelegateEmitter(context => context.Report(EmitRules.NameClash, new ModelRef(context.Contracts.Contracts[0], "A", ImmutableArray.Create("b", "c", "d")), "no")), Set(("App.IBoardViewModel", Board))), typeof(ArgumentException));
    }

    // A reference names only what the contract's model has: an emitter that names a type or a member the contract
    // does not have has a bug, which fails it.
    [Theory]
    [InlineData("Tiem", "")]
    [InlineData("Time", "Minute")]
    [InlineData("Time", "Hour.More")]
    [InlineData("Zone", "Gmt")]
    [InlineData("Zone", "Utc.More")]
    [InlineData("Pet", "Cat.Age")]
    [InlineData("Pet", "Name")]
    [InlineData("Pet", "Cat.Name.More")]
    [InlineData("", "Later")]
    [InlineData("", "Now.Hour")]
    [InlineData("", "Save.query")]
    [InlineData("", "Find.text")]
    public void A_reference_to_a_name_the_contract_does_not_have_fails_the_emitter(string type, string members) =>
        Failed(RunFailing(new DelegateEmitter(context => context.Report(EmitRules.NameClash, Reference(context, type, members), "no")), Set(("App.IClockViewModel", Rich))), typeof(ArgumentException));

    // The refusal names the contract once, and then what the reference names below it, by its shape.
    [Theory]
    [InlineData("Tiem", "", "Contract App.IClockViewModel has no type Tiem.")]
    [InlineData("Time", "Minute", "Contract App.IClockViewModel has no Time.Minute.")]
    [InlineData("Pet", "Cat.Age", "Contract App.IClockViewModel has no Pet.Cat.Age.")]
    [InlineData("", "Later", "Contract App.IClockViewModel has no Later.")]
    [InlineData("", "Find.text", "Contract App.IClockViewModel has no Find.text.")]
    public void The_refusal_of_a_reference_names_what_it_lacks(string type, string members, string refusal) =>
        Assert.Equal(
            $"[swift] the emitter failed: System.ArgumentException: {refusal} (Parameter 'on')",
            Assert.Single(RunFailing(new DelegateEmitter(context => context.Report(EmitRules.NameClash, Reference(context, type, members), "no")), Set(("App.IClockViewModel", Rich))).Diagnostics).Message);

    [Theory]
    [InlineData("Time", "")]
    [InlineData("Time", "Hour")]
    [InlineData("Zone", "Utc")]
    [InlineData("Pet", "Cat")]
    [InlineData("Pet", "Cat.Name")]
    [InlineData("Pet", "Dog")]
    [InlineData("", "Now")]
    [InlineData("", "Save")]
    [InlineData("", "Find")]
    [InlineData("", "Find.query")]
    [InlineData("", "Title")]
    public void A_reference_to_a_name_the_contract_has_is_taken(string type, string members) =>
        Assert.Single(Run(new DelegateEmitter(context => context.Report(EmitRules.NameClash, Reference(context, type, members), "yes")), Set(("App.IClockViewModel", Rich))).Diagnostics);

    // A contract with a stream, an edit, a method with and without a value, and a record, an enum and a union.
    private const string Rich = """
        oahu 3 contract Clock
        stream 0 state Now: Time
        stream 1 editable Title: string
        stream 2 state Pet: Pet
        member 0 method Save()
        member 1 edit Title: stream 1
        member 2 method Find(query: Query)
        type Time = record {Hour: int, Zone: Zone}
        type Zone = enum {Utc, Local}
        type Pet = union {Cat {Name: string}, Dog {}}
        type Query = record {Text: string}
        """;

    private static ModelRef Reference(EmitContext context, string type, string members) =>
        new(context.Contracts.Contracts[0], type.Length == 0 ? null : type, members.Length == 0 ? ImmutableArray<string>.Empty : [.. members.Split('.')]);

    // A path planned twice is OAHU233, named by what it was planned for both times, and the file is planned once.
    [Fact]
    public void A_path_planned_twice_is_reported_and_planned_once()
    {
        var emitted = Run(new FakeEmitter { PlansSharedTwice = true }, Set(("App.IBoardViewModel", Board)));

        Assert.Equal(
            [new NativeDiagnostic(EmitRules.PathCollision, NativeSeverity.Error, "[swift] the output path Oahu.swift is planned twice, and planned before for the run itself.", null)],
            emitted.Diagnostics);
        Assert.Single(emitted.Files, file => file.Path.Relative == "Oahu.swift");
    }

    // Two paths that are one on a file system that ignores case are OAHU233 on every system, on the later path's origin.
    [Fact]
    public void Paths_one_but_for_letter_case_are_reported_with_both_origins()
    {
        var emitted = Run(
            new DelegateEmitter(context =>
            {
                var (board, clock) = (context.Contracts.Contracts[0], context.Contracts.Contracts[1]);
                context.AddFile(Swift(["a"], "Note"), new ModelRef(clock, "Time"), "");
                context.AddFile(Swift(["A"], "Note"), new ModelRef(board), "");
            }),
            Set(("App.IBoardViewModel", Board), ("App.IClockViewModel", Clock)));

        Assert.Equal(
            [new NativeDiagnostic(EmitRules.PathCollision, NativeSeverity.Error,
                "[swift] contract App.IClockViewModel, type Time: the output path a/Note.swift is the path A on a file system that " +
                "ignores letter case, as the defaults of macOS and Windows do, and planned before for contract App.IBoardViewModel.",
                HandPath)],
            emitted.Diagnostics);
        Assert.Equal(["A/Note.swift"], emitted.Files.Select(file => file.Path.Relative));
    }

    // A path no file system takes is reported with what it was planned for, before anything is written.
    [Fact]
    public void A_path_no_file_system_takes_is_reported_on_its_origin()
    {
        var stem = new string('T', 201);
        var emitted = Run(
            new DelegateEmitter(context =>
            {
                var clock = context.Contracts.Contracts[0];
                context.AddFile(Swift([], stem), new ModelRef(clock, "Time"), "");
                context.AddFile(Swift(["con"], "Time"), new ModelRef(clock, "Time"), "");
                context.AddFile(Swift([], "Aux"), new ModelRef(clock), "");
            }),
            Set(("App.IClockViewModel", Clock)));

        Assert.Equal(
            [
                (EmitRules.StemTooLong, $"[swift] contract App.IClockViewModel, type Time: the source file {stem}.swift has a stem of 201 characters, and the limit is 200."),
                (EmitRules.UnusablePath, "[swift] contract App.IClockViewModel, type Time: the output path has a folder named \"con\". A folder's name is ASCII " +
                    "letters, digits, underscores, hyphens and dots, starts and ends with a letter, a digit or an underscore, has at most 200 " +
                    "characters, and is not, before its first dot, a name Windows reserves for a device."),
            ],
            emitted.Diagnostics.Select(diagnostic => (diagnostic.Id, diagnostic.Message)));
        Assert.All(emitted.Diagnostics, diagnostic => Assert.Equal(HandPath, diagnostic.Assembly));
        Assert.Equal(["Aux_.swift"], emitted.Files.Select(file => file.Path.Relative));
    }

    // A folder or file named with the owned folder's staged suffix is the tool's: OAHU234, on the file's origin.
    [Fact]
    public void A_name_with_the_staged_suffix_is_reported_on_its_origin()
    {
        var emitted = Run(
            new DelegateEmitter(context => context.AddFile(Swift(["X.oahu-tmp"], "Time"), new ModelRef(context.Contracts.Contracts[0], "Time"), "")),
            Set(("App.IClockViewModel", Clock)));

        var problem = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.UnusablePath, problem.Id);
        Assert.StartsWith("[swift] contract App.IClockViewModel, type Time: the output path has a folder named \"X.oahu-tmp\"", problem.Message, StringComparison.Ordinal);
        Assert.Equal(HandPath, problem.Assembly);
        Assert.Empty(emitted.Files);
    }

    // A file with another language's extension is the emitter's bug: AddFile refuses it, and the run gives OAHU211
    // with the exception, and no file, rather than crash.
    [Fact]
    public void A_file_with_another_language_s_extension_fails_the_emitter()
    {
        var emitted = RunFailing(
            new DelegateEmitter(context =>
            {
                context.AddFile(Swift([], "Fine"), ModelRef.Run, "");
                context.AddFile(new OutputPath([], "Board", ".kt"), ModelRef.Run, "");
            }),
            Set());

        Assert.Equal(
            [new NativeDiagnostic(NativeRules.EmitterFailed, NativeSeverity.Error,
                "[swift] the emitter failed: System.ArgumentException: A swift source file has the extension .swift, and not \".kt\". (Parameter 'path')",
                null)],
            emitted.Diagnostics);
        Assert.Empty(emitted.Files);
    }

    [Fact]
    public void A_text_that_is_not_well_formed_UTF16_fails_the_emitter() =>
        Failed(RunFailing(new DelegateEmitter(context => context.AddFile(Swift([], "Board"), ModelRef.Run, "\uD800")), Set()), typeof(ArgumentException));

    // An emitter that throws mid-run: what it reported before is kept, as it may explain the failure, then OAHU211;
    // the files it planned are dropped, and the context it was given takes nothing more.
    [Fact]
    public void An_emitter_that_throws_after_a_report_keeps_the_report_and_plans_nothing()
    {
        var fake = new FakeEmitter { Refuses = "Board", Throws = new InvalidOperationException("the fake emitter's bug") };

        var emitted = RunFailing(fake, Set(("App.IBoardViewModel", Board), ("App.IClockViewModel", Clock)));

        Assert.Equal(
            [
                new NativeDiagnostic("OAHU300", NativeSeverity.Error, "[swift] contract App.IBoardViewModel: the fake emitter refuses this contract", HandPath),
                new NativeDiagnostic(NativeRules.EmitterFailed, NativeSeverity.Error, "[swift] the emitter failed: System.InvalidOperationException: the fake emitter's bug", null),
            ],
            emitted.Diagnostics);
        Assert.Empty(emitted.Files);
        Assert.Throws<InvalidOperationException>(() => fake.Kept!.AddFile(Swift([], "Late"), ModelRef.Run, ""));
    }

    // The exception's message is bounded: its first line, and at most 300 characters of it, one fewer where the
    // 300th is the first half of a surrogate pair, which is never split.
    [Theory]
    [InlineData(400, "", "")]
    [InlineData(299, "\U0001F600", "")]
    [InlineData(298, "\U0001F600", "\U0001F600")]
    [InlineData(300, "\U0001F600", "")]
    public void A_failure_gives_the_first_line_of_the_message_cut_to_300_characters(int letters, string after, string kept)
    {
        var emitted = RunFailing(new DelegateEmitter(_ => throw new FormatException(new string('m', letters) + after + new string('z', 10) + "\nsecond line")), Set());

        Assert.Equal($"[swift] the emitter failed: System.FormatException: {new string('m', Math.Min(letters, 300))}{kept}\u2026", Assert.Single(emitted.Diagnostics).Message);
    }

    [Theory]
    [InlineData("first\r\nsecond")]
    [InlineData("first\nsecond")]
    [InlineData("first\rsecond")]
    [InlineData("first\u0085second")]
    [InlineData("first\u2028second")]
    [InlineData("first\u2029second")]
    public void A_failure_gives_the_first_line_of_the_message(string message)
    {
        var lines = RunFailing(new DelegateEmitter(_ => throw new FormatException(message)), Set());

        Assert.Equal("[swift] the emitter failed: System.FormatException: first", Assert.Single(lines.Diagnostics).Message);
    }

    // Any other control character, as a tab, an escape or a null, is written as an escape in the one line a
    // diagnostic gives.
    [Fact]
    public void A_failure_message_s_other_control_characters_are_escaped()
    {
        var lines = RunFailing(new DelegateEmitter(_ => throw new FormatException("a\tb\u001B[31mc\0d\u0090e")), Set());

        Assert.Equal("[swift] the emitter failed: System.FormatException: a\\tb\\u001B[31mc\\u0000d\\u0090e", Assert.Single(lines.Diagnostics).Message);
    }

    // A value the run gives, an option's name, a validator's words and an emitter's own words keep the whole message
    // on one line: each line break or control character in them is written as an escape, and the rest is kept.
    [Theory]
    [InlineData("App\n", "[swift] the option module cannot be \"App\\n\": a module's name is one line.")]
    [InlineData("App\rIos", "[swift] the option module cannot be \"App\\rIos\": a module's name is one line.")]
    [InlineData("App\u2028Ios", "[swift] the option module cannot be \"App\\u2028Ios\": a module's name is one line.")]
    public void An_option_value_with_a_line_break_gives_one_line(string value, string message)
    {
        var emitter = new DelegateEmitter(_ => { }, "swift", new EmitterOption("module", true, given => given.Any(NativeDiagnostic.IsBreaking) ? (NativeRules.OptionInvalid, "a module's name is one line") : null));

        var emitted = EmitContext.Run(emitter, Set(), new Dictionary<string, string> { ["module"] = value }, TestContext.Current.CancellationToken);

        Assert.Equal([message], emitted.Diagnostics.Select(diagnostic => diagnostic.Message));
    }

    [Fact]
    public void An_unknown_option_s_name_and_a_validator_s_words_with_line_breaks_give_one_line()
    {
        var emitter = new DelegateEmitter(_ => { }, "swift", new EmitterOption("module", true, _ => (NativeRules.OptionInvalid, "first\nsecond")));

        var emitted = EmitContext.Run(emitter, Set(), new Dictionary<string, string> { ["module"] = "App", ["mo\ndule"] = "x" }, TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                "[swift] the option mo\\ndule is not one the swift emitter takes, which takes module.",
                "[swift] the option module cannot be \"App\": first\\nsecond.",
            ],
            emitted.Diagnostics.Select(diagnostic => diagnostic.Message));
    }

    [Fact]
    public void An_emitter_s_words_with_a_line_break_and_a_tab_give_one_line()
    {
        var emitted = Run(new DelegateEmitter(context => context.Report(EmitRules.NameClash, ModelRef.Run, "one\n\ttwo")), Set());

        Assert.Equal("[swift] one\\n\\ttwo", Assert.Single(emitted.Diagnostics).Message);
    }

    // An emitter's own words are cut to 1,000 characters, without splitting a surrogate pair.
    [Theory]
    [InlineData(5000, "", "")]
    [InlineData(999, "\U0001F600", "")]
    [InlineData(998, "\U0001F600", "\U0001F600")]
    public void An_emitter_s_words_are_cut_to_a_thousand_characters(int letters, string after, string kept)
    {
        var emitted = Run(new DelegateEmitter(context => context.Report(EmitRules.NameClash, ModelRef.Run, new string('w', letters) + after + "zz")), Set());

        Assert.Equal($"[swift] {new string('w', Math.Min(letters, 1000))}{kept}\u2026", Assert.Single(emitted.Diagnostics).Message);
    }

    // The rule holds where a diagnostic is made, for every part of the tool: the message, made or copied, is one line,
    // and so is the whole diagnostic as MSBuild reads it, its assembly's path included.
    [Fact]
    public void Every_diagnostic_is_one_line_by_construction()
    {
        var made = new NativeDiagnostic("OAHU206", NativeSeverity.Error, "cannot write:\r\nAccess denied.\u0085", "/tmp/a\nb/App.dll");

        Assert.Equal("cannot write:\\r\\nAccess denied.\\u0085", made.Message);
        Assert.Equal("one\\ntwo", (made with { Message = "one\ntwo" }).Message);
        Assert.Equal("/tmp/a\\nb/App.dll : error OAHU206: cannot write:\\r\\nAccess denied.\\u0085", made.ToString());
        Assert.Equal("/tmp/a\nb/App.dll", made.Assembly);
        Assert.Equal(made, new NativeDiagnostic("OAHU206", NativeSeverity.Error, "cannot write:\\r\\nAccess denied.\\u0085", "/tmp/a\nb/App.dll"));
    }

    // Each member of the emitter the run reads, its language included, fails the emitter when it throws, and so does
    // an exception whose message cannot be read.
    [Fact]
    public void An_emitter_whose_members_throw_fails()
    {
        var noLanguage = EmitContext.Run(new ThrowingEmitter(language: true), Set(), Module, TestContext.Current.CancellationToken);
        var noOptions = EmitContext.Run(new ThrowingEmitter(language: false), Set(), Module, TestContext.Current.CancellationToken);
        var noMessage = RunFailing(new DelegateEmitter(_ => throw new UnreadableException()), Set());

        Assert.Equal(
            [new NativeDiagnostic(NativeRules.EmitterFailed, NativeSeverity.Error, "[unknown] the emitter failed: System.NotSupportedException: no language", null)],
            noLanguage.Diagnostics);
        Failed(noOptions, typeof(NotSupportedException));
        Assert.Equal(
            $"[swift] the emitter failed: {typeof(UnreadableException).FullName}: (its message cannot be read)",
            Assert.Single(noMessage.Diagnostics).Message);
    }

    // A null emitter, set or options is the caller's bug, not the emitter's: it throws.
    [Fact]
    public void A_null_argument_throws()
    {
        Assert.Throws<ArgumentNullException>(() => EmitContext.Run(null!, Set(), Module, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentNullException>(() => EmitContext.Run(new FakeEmitter(), null!, Module, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentNullException>(() => EmitContext.Run(new FakeEmitter(), Set(), null!, TestContext.Current.CancellationToken));
    }

    // A validator that throws fails the emitter too.
    [Fact]
    public void A_validator_that_throws_fails_the_emitter() =>
        Failed(
            EmitContext.Run(new DelegateEmitter(_ => { }, "swift", new EmitterOption("module", true, _ => throw new NotSupportedException("no"))), Set(), Module, TestContext.Current.CancellationToken),
            typeof(NotSupportedException));

    // Only the run's own cancellation leaves it; a cancellation of another token is a failure.
    [Fact]
    public void A_cancellation_of_another_token_fails_the_emitter()
    {
        using var other = new CancellationTokenSource();
        other.Cancel();

        Failed(RunFailing(new DelegateEmitter(_ => other.Token.ThrowIfCancellationRequested()), Set()), typeof(OperationCanceledException));
    }

    // While the run is cancelled, an emitter that throws a cancellation of another token has failed all the same.
    [Fact]
    public void A_cancellation_of_another_token_fails_the_emitter_while_the_run_is_cancelled()
    {
        using var run = new CancellationTokenSource();
        using var other = new CancellationTokenSource();
        other.Cancel();

        var emitted = EmitContext.Run(
            new DelegateEmitter(_ => { run.Cancel(); other.Token.ThrowIfCancellationRequested(); }), Set(), new Dictionary<string, string>(), run.Token);

        Failed(emitted, typeof(OperationCanceledException));
    }

    [Fact]
    public void A_run_cancelled_while_the_emitter_runs_is_cancelled()
    {
        using var source = new CancellationTokenSource();

        Assert.Throws<OperationCanceledException>(() => EmitContext.Run(
            new DelegateEmitter(context => { source.Cancel(); context.Cancellation.ThrowIfCancellationRequested(); }), Set(), new Dictionary<string, string>(), source.Token));
    }

    [Fact]
    public void A_context_kept_past_its_run_takes_nothing_more()
    {
        var fake = new FakeEmitter();
        Run(fake, Set(("App.IBoardViewModel", Board)));
        var kept = fake.Kept!;

        Assert.Throws<InvalidOperationException>(() => kept.AddFile(Swift([], "Late"), ModelRef.Run, ""));
        Assert.Throws<InvalidOperationException>(() => kept.Report(EmitRules.NameClash, ModelRef.Run, "late"));
        Assert.Throws<InvalidOperationException>(() => kept.Option("module"));
        Assert.Throws<InvalidOperationException>(() => kept.Names.Declare("module App", "Late", ModelRef.Run));
    }

    [Fact]
    public void A_cancelled_run_does_not_run_the_emitter()
    {
        var fake = new FakeEmitter();

        Assert.Throws<OperationCanceledException>(() => EmitContext.Run(fake, Set(("App.IBoardViewModel", Board)), Module, new CancellationToken(canceled: true)));
        Assert.Null(fake.Kept);
    }

    // The languages' own ranges are apart from each other, from the core's, 200 to 229, and from the emitters'
    // common range, 230 to 259; and each language's extension is one a path may have.
    [Fact]
    public void Each_language_has_a_range_and_an_extension_of_its_own()
    {
        List<(int First, int Last)> ranges = [.. NativeLanguage.All.Select(language => (language.FirstRule, language.LastRule)), (200, 229), (230, 259)];

        Assert.All(ranges, one => Assert.Single(ranges, other => other.First <= one.Last && one.First <= other.Last));
        Assert.Equal(NativeLanguage.All.Select(language => language.Name).Order(StringComparer.Ordinal), NativeLanguage.All.Select(language => language.Name));
        Assert.Equal(NativeLanguage.All.Select(language => language.Extension), OutputPath.Extensions);
        Assert.Equal(NativeLanguage.All.Count, NativeLanguage.All.Select(language => language.Extension).Distinct().Count());
    }

    // The seam's own IDs, as the design numbers them. The test of the folder's IDs reads every constant of NativeRules
    // and EmitRules, these with them, and keeps them in their ranges and apart.
    [Fact]
    public void The_seam_s_IDs_are_the_design_s() =>
        Assert.Equal(
            ["OAHU205", "OAHU211", "OAHU230", "OAHU231", "OAHU232", "OAHU233", "OAHU234"],
            [NativeRules.OptionInvalid, NativeRules.EmitterFailed, EmitRules.ReservedName, EmitRules.NameClash, EmitRules.StemTooLong, EmitRules.PathCollision, EmitRules.UnusablePath]);

    // A tripwire, not a proof: no source under the build project's Emitters folder names an API that reads the world
    // outside an emitter's context, by its name alone or qualified: the file system, the console, the environment, the
    // clock, the time zone, the current culture, threads or randomness. A text scan cannot see through an alias or a
    // helper, and misses what is not listed. The culture analyzers, errors in that folder by .editorconfig, catch
    // formatting and comparing with the current culture by symbol. The guarantee itself is behaviour: each emitter run
    // twice on one set, under another culture, time zone, working folder and time, plans the same bytes, as
    // EmitterDeterminismTests checks. The build copies the project's sources, less bin and obj, beside the tests: the
    // copy must be there, and only the Emitters folder may be missing, until the first emitter lands.
    [Fact]
    public void No_emitter_source_touches_the_world()
    {
        var project = Path.Combine(AppContext.BaseDirectory, "BuildProject");
        Assert.True(File.Exists(Path.Combine(project, "EmitContext.cs")), $"The build project's sources are not copied to {project}.");
        var folder = Path.Combine(project, "Emitters");
        var sources = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories) : [];

        Assert.Empty(sources.SelectMany(file => Impure(File.ReadAllText(file)).Select(use => $"{Path.GetFileName(file)} uses {use}")));
    }

    [Theory]
    [InlineData("using System.IO;")]
    [InlineData("using System.Net.Http;")]
    [InlineData("using System.Diagnostics;")]
    [InlineData("using System.Threading.Tasks;")]
    [InlineData("using System.Reflection;")]
    [InlineData("var text = File.ReadAllText(path);")]
    [InlineData("var text = System.IO.File.ReadAllText(path);")]
    [InlineData("var text = global::System.IO.File.ReadAllText(path);")]
    [InlineData("var full = Path.GetFullPath(path);")]
    [InlineData("var info = new FileInfo(path);")]
    [InlineData("var info = new DirectoryInfo(path);")]
    [InlineData("var exists = Directory.Exists(path);")]
    [InlineData("using var writer = new StreamWriter(path);")]
    [InlineData("using var reader = new StreamReader(path);")]
    [InlineData("using var stream = new FileStream(path, FileMode.Open);")]
    [InlineData("var now = DateTime.UtcNow;")]
    [InlineData("var now = DateTime.Now;")]
    [InlineData("var now = System.DateTime.UtcNow;")]
    [InlineData("var now = DateTimeOffset.Now;")]
    [InlineData("var now = TimeProvider.System.GetUtcNow();")]
    [InlineData("var watch = Stopwatch.StartNew();")]
    [InlineData("var zone = TimeZoneInfo.Local;")]
    [InlineData("var zone = System.TimeZoneInfo.Local;")]
    [InlineData("var home = Environment.GetEnvironmentVariable(\"HOME\");")]
    [InlineData("var home = System.Environment.GetEnvironmentVariable(\"HOME\");")]
    [InlineData("var base = AppContext.BaseDirectory;")]
    [InlineData("var domain = AppDomain.CurrentDomain;")]
    [InlineData("Console.WriteLine(text);")]
    [InlineData("System.Console.WriteLine(text);")]
    [InlineData("var id = Guid.NewGuid();")]
    [InlineData("var id = Guid.CreateVersion7();")]
    [InlineData("var random = new Random();")]
    [InlineData("var number = Random.Shared.Next();")]
    [InlineData("var bytes = RandomNumberGenerator.GetBytes(4);")]
    [InlineData("Process.Start(\"swift\");")]
    [InlineData("var thread = new Thread(Work);")]
    [InlineData("var thread = Thread.CurrentThread;")]
    [InlineData("ThreadPool.QueueUserWorkItem(Work);")]
    [InlineData("var task = Task.Run(Work);")]
    [InlineData("var task = Task.Factory.StartNew(Work);")]
    [InlineData("Parallel.ForEach(items, Work);")]
    [InlineData("var timer = new Timer(Work);")]
    [InlineData("var culture = CultureInfo.CurrentCulture;")]
    [InlineData("var culture = CultureInfo.CurrentUICulture;")]
    [InlineData("var culture = System.Globalization.CultureInfo.CurrentCulture;")]
    [InlineData("var upper = name.ToUpper();")]
    [InlineData("var lower = name.ToLower();")]
    [InlineData("var text = string.Format(\"{0}\", number);")]
    [InlineData("var text = String.Format(\"{0}\", number);")]
    [InlineData("var order = string.Compare(one, other);")]
    [InlineData("var client = new HttpClient();")]
    public void The_purity_scan_finds_a_use_of_the_world(string source) => Assert.NotEmpty(Impure(source));

    [Theory]
    [InlineData("var header = context.Option(\"header\") ?? \"fake\";")]
    [InlineData("context.AddFile(path, origin, text);")]
    [InlineData("var relative = file.Path.Relative;")]
    [InlineData("var upper = name.ToUpperInvariant();")]
    [InlineData("var text = string.Format(CultureInfo.InvariantCulture, \"{0}\", number);")]
    [InlineData("var order = string.CompareOrdinal(one, other);")]
    [InlineData("var hash = model.Hash.ToString(\"x16\", CultureInfo.InvariantCulture);")]
    [InlineData("context.Cancellation.ThrowIfCancellationRequested();")]
    public void The_purity_scan_passes_what_an_emitter_does(string source) => Assert.Empty(Impure(source));

    // What a source uses that an emitter must not: a namespace or type of the world outside its context, named alone
    // or qualified, or a culture-sensitive call the scan can tell by its text.
    internal static IEnumerable<string> Impure(string source) =>
        WorldUses.Matches(source).Select(match => match.Value).Distinct(StringComparer.Ordinal);

    private static readonly Regex WorldUses = new(
        @"\bSystem\.(?:IO|Net|Diagnostics|Threading\.Tasks|Reflection|Security\.Cryptography)\b" +
        @"|(?<![\w.])(?:global::)?(?:System\.(?:\w+\.)*)?" +
        @"(?:File|Directory|FileInfo|DirectoryInfo|DriveInfo|Path|FileStream|StreamReader|StreamWriter|FileSystemWatcher|" +
        @"Console|Environment|AppContext|AppDomain|DateTime|DateTimeOffset|Stopwatch|TimeProvider|TimeZoneInfo|Random|" +
        @"RandomNumberGenerator|Process|Thread|ThreadPool|Parallel|Timer|HttpClient)\b(?=\s*[.(])" +
        @"|\bnew\s+(?:Random|Thread|Timer|FileInfo|DirectoryInfo|FileStream|StreamReader|StreamWriter|HttpClient)\b" +
        @"|\bTask\s*\.\s*(?:Run|Factory|Delay)\b|\bGuid\s*\.\s*(?:NewGuid|CreateVersion7)\b" +
        @"|\bCultureInfo\s*\.\s*(?:CurrentCulture|CurrentUICulture|DefaultThreadCurrentCulture|DefaultThreadCurrentUICulture)\b" +
        @"|\.\s*(?:ToUpper|ToLower)\s*\(\s*\)|\b[Ss]tring\s*\.\s*(?:Format\s*\((?!\s*CultureInfo)|Compare\s*\()",
        RegexOptions.CultureInvariant);

    // The run failed: OAHU211, last, about no assembly, naming the exception's type; and no file.
    internal static void Failed(Emitted emitted, Type exception)
    {
        var failure = emitted.Diagnostics[^1];
        Assert.Equal(NativeRules.EmitterFailed, failure.Id);
        Assert.Null(failure.Assembly);
        Assert.StartsWith($"[{emitted.Language}] the emitter failed: {exception.FullName}: ", failure.Message, StringComparison.Ordinal);
        Assert.Empty(emitted.Files);
    }

    // Runs the emitter with the module App when it takes a module, and with no option when it takes none; and fails
    // the test if the emitter failed, as an assertion inside a test's emitter does: the run gives that as OAHU211.
    internal static Emitted Run(INativeEmitter emitter, ContractSet set)
    {
        var emitted = RunFailing(emitter, set);
        if (emitted.Diagnostics.FirstOrDefault(diagnostic => diagnostic.Id == NativeRules.EmitterFailed) is { } failed)
            Assert.Fail($"The emitter failed: {failed.Message}");
        return emitted;
    }

    // Runs the emitter as Run does, for a test that expects it to fail. Every diagnostic of every run is one line, as
    // NativeDiagnostic makes it: its message, and the whole of it as MSBuild reads it.
    internal static Emitted RunFailing(INativeEmitter emitter, ContractSet set)
    {
        var emitted = EmitContext.Run(emitter, set, emitter.Options.Any(option => option.Name == "module") ? Module : new Dictionary<string, string>(), TestContext.Current.CancellationToken);
        Assert.All(emitted.Diagnostics, diagnostic => Assert.DoesNotContain(diagnostic.ToString(), NativeDiagnostic.IsBreaking));
        return emitted;
    }

    // The contracts read from one assembly, App, whose signatures are written by hand.
    internal static ContractSet Set(params (string FullName, string Signature)[] contracts)
    {
        var set = ContractSet.Read(
            ["App.dll"],
            path => new AssemblyStamps(
                path,
                Guid.Empty,
                contracts.Select(contract => new StampedContract(contract.FullName, "App", contract.Signature, Parsed(contract.Signature))).OrderBy(contract => contract.FullName, StringComparer.Ordinal).ToImmutableArray(),
                ImmutableArray<NativeDiagnostic>.Empty),
            TestContext.Current.CancellationToken);
        Assert.Empty(set.Diagnostics);
        return set;
    }

    internal static OutputPath Swift(string[] directories, string stem) => new(directories.ToImmutableArray(), stem, ".swift");

    internal static ContractModel Parsed(string signature)
    {
        var (model, problem) = ContractSignature.Parse(signature);
        Assert.Null(problem);
        return model!;
    }

    private static byte[] Bytes(Emitted emitted) =>
        Encoding.UTF8.GetBytes(string.Concat(emitted.Files.Select(file => file.Path.Relative + "\0" + file.Text + "\0")));
}

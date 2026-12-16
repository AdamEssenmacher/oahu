using System.Collections.Immutable;
using Xunit;
using static AdamE.Oahu.Build.Tests.EmitContextTests;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The names an emitter declares: a name a scope reserves is OAHU230, a name declared twice in one scope OAHU231, each
/// on what it was generated for; and the lower-camel spelling every emitter gives a member, by the table both emitters
/// share.
/// </summary>
public sealed class NameTableTests
{
    // The shared table: each emitter spells a member so.
    [Theory]
    [InlineData("Save", "save")]
    [InlineData("ID", "id")]
    [InlineData("URLString", "urlString")]
    [InlineData("IOSSettings", "iosSettings")]
    [InlineData("GetURL", "getURL")]
    [InlineData("X", "x")]
    [InlineData("X2", "x2")]
    [InlineData("Page2Title", "page2Title")]
    [InlineData("URL2Path", "url2Path")]
    [InlineData("IPv4Address", "iPv4Address")]
    [InlineData("A1", "a1")]
    [InlineData("aB", "aB")]
    [InlineData("URL_Path", "url_Path")]
    [InlineData("Save_All", "save_All")]
    public void A_name_in_lower_camel_case(string name, string lowerCamel) => Assert.Equal(lowerCamel, NameTable.LowerCamel(name));

    [Fact]
    public void A_name_the_scope_reserves_is_reported_on_its_origin()
    {
        var emitted = Run(new FakeEmitter(), Set(("App.IOahuViewModel", "oahu 3 contract Oahu\nstream 0 state Title: string")));

        Assert.Equal(
            [new NativeDiagnostic(EmitRules.ReservedName, NativeSeverity.Error, "[swift] contract App.IOahuViewModel: the generated name Oahu is reserved in module App", HandPath)],
            emitted.Diagnostics);
    }

    // A name declared twice in one scope, as an emitter that gives two things one generated name does: reported on
    // the later origin, naming the first.
    [Fact]
    public void A_name_declared_twice_in_a_scope_is_reported_on_the_later_origin()
    {
        var emitted = Run(
            new DelegateEmitter(context =>
            {
                var clock = context.Contracts.Contracts[0];
                context.Names.Open("module App", [], ignoreCase: false);
                context.Names.Declare("module App", "ClockTime", new ModelRef(clock));
                context.Names.Declare("module App", "ClockTime", new ModelRef(clock, "Time"));
            }),
            Set(("App.IClockViewModel", Clock)));

        Assert.Equal(
            [new NativeDiagnostic(EmitRules.NameClash, NativeSeverity.Error,
                "[swift] contract App.IClockViewModel, type Time: the generated name ClockTime is, in module App, the name ClockTime too, " +
                "generated for contract App.IClockViewModel",
                HandPath)],
            emitted.Diagnostics);
    }

    // A name declared with what it is says so, as the later name and as the first: the subject is that name, and the first
    // name is said to be that one. A name declared without, as above, keeps the generated name's words.
    [Fact]
    public void A_name_declared_with_what_it_is_says_so_in_a_clash()
    {
        var emitted = Run(
            new DelegateEmitter(context =>
            {
                var clock = context.Contracts.Contracts[0];
                context.Names.Open("module App", ["Oahu"], ignoreCase: false);
                context.Names.Declare("module App", "ClockScreen", new ModelRef(clock, "Time"));
                context.Names.Declare("module App", "ClockScreen", new ModelRef(clock), "the screen the app writes for contract Clock");
                context.Names.Declare("module App", "ClockFace", new ModelRef(clock), "the face of contract Clock");
                context.Names.Declare("module App", "ClockFace", new ModelRef(clock, "Time"));
                context.Names.Declare("module App", "Oahu", new ModelRef(clock), "the face of contract Oahu");
            }),
            Set(("App.IClockViewModel", Clock)));

        Assert.Equal(
            [
                "[swift] contract App.IClockViewModel: the name ClockScreen of the screen the app writes for contract Clock is, in module App, " +
                "the name ClockScreen too, generated for contract App.IClockViewModel, type Time",
                "[swift] contract App.IClockViewModel, type Time: the generated name ClockFace is, in module App, the name ClockFace too, " +
                "the name of the face of contract Clock, generated for contract App.IClockViewModel",
                "[swift] contract App.IClockViewModel: the name Oahu of the face of contract Oahu is reserved in module App",
            ],
            emitted.Diagnostics.Select(diagnostic => diagnostic.Message));
    }

    // Two contracts that use one type, by one signature line, share it: the set takes them, and the fake declares the
    // type once, as an emitter declares each thing it generates once in each scope.
    [Fact]
    public void A_type_two_contracts_share_is_declared_once()
    {
        var alarm = "oahu 3 contract Alarm\nstream 0 state Next: Time\ntype Time = record {Hour: int, Zone: Zone}\ntype Zone = enum {Utc, Local}";

        var emitted = Run(new FakeEmitter(), Set(("App.IAlarmViewModel", alarm), ("App.IClockViewModel", Clock)));

        Assert.Empty(emitted.Diagnostics);
    }

    // Two members with one lower-camel spelling are one name, here of two contracts' streams declared in one scope.
    [Fact]
    public void Two_members_with_one_lower_camel_spelling_clash()
    {
        var emitted = Run(
            new DelegateEmitter(context =>
            {
                context.Names.Open("members", ["init"], ignoreCase: false);
                foreach (var contract in context.Contracts.Contracts)
                {
                    var stream = contract.Stamp.Model.Streams[0].Name;
                    context.Names.Declare("members", NameTable.LowerCamel(stream), new ModelRef(contract, Members: ImmutableArray.Create(stream)));
                }
            }),
            Set(
                ("App.IAlphaViewModel", "oahu 3 contract Alpha\nstream 0 state URLString: string"),
                ("App.IBetaViewModel", "oahu 3 contract Beta\nstream 0 state UrlString: string"),
                ("App.IGammaViewModel", "oahu 3 contract Gamma\nstream 0 state Init: string")));

        Assert.Equal(
            [
                (EmitRules.NameClash, "[swift] contract App.IBetaViewModel, UrlString: the generated name urlString is, in members, the name urlString too, generated for contract App.IAlphaViewModel, URLString"),
                (EmitRules.ReservedName, "[swift] contract App.IGammaViewModel, Init: the generated name init is reserved in members"),
            ],
            emitted.Diagnostics.Select(diagnostic => (diagnostic.Id, diagnostic.Message)));
    }

    // What Declare returns: true for a name it declares, false for one it reports.
    [Fact]
    public void Declare_says_whether_it_declared_the_name()
    {
        var declared = new List<bool>();

        var emitted = Run(
            new DelegateEmitter(context =>
            {
                context.Names.Open("types", ["Self"], ignoreCase: false);
                declared.Add(context.Names.Declare("types", "Note", ModelRef.Run));
                declared.Add(context.Names.Declare("types", "Note", ModelRef.Run));
                declared.Add(context.Names.Declare("types", "Self", ModelRef.Run));
            }),
            Set());

        Assert.Equal([true, false, false], declared);
        Assert.Equal([EmitRules.NameClash, EmitRules.ReservedName], emitted.Diagnostics.Select(diagnostic => diagnostic.Id));
    }

    [Fact]
    public void A_scope_that_ignores_case_takes_names_in_other_case_as_one()
    {
        var declared = new List<bool>();

        var emitted = Run(
            new DelegateEmitter(context =>
            {
                context.Names.Open("files", ["Aux"], ignoreCase: true);
                context.Names.Open("types", [], ignoreCase: false);
                declared.Add(context.Names.Declare("files", "AUX", ModelRef.Run));
                declared.Add(context.Names.Declare("files", "Note", ModelRef.Run));
                declared.Add(context.Names.Declare("files", "NOTE", ModelRef.Run));
                declared.Add(context.Names.Declare("types", "Note", ModelRef.Run));
                declared.Add(context.Names.Declare("types", "NOTE", ModelRef.Run));
            }),
            Set());

        Assert.Equal([false, true, false, true, true], declared);
        Assert.Equal(
            ["[swift] the generated name AUX is reserved in files", "[swift] the generated name NOTE is, in files, the name Note too, generated for the run itself"],
            emitted.Diagnostics.Select(diagnostic => diagnostic.Message));
    }

    // Opening a scope again the same way does nothing; another way, or declaring in a scope never opened, is the
    // emitter's bug, which fails it. Each is run alone, so that the one before cannot hide it.
    [Fact]
    public void A_scope_opens_again_only_as_it_was_opened()
    {
        static Emitted After(Action<EmitContext> then) => RunFailing(
            new DelegateEmitter(context =>
            {
                context.Names.Open("types", ["Self", "Any"], ignoreCase: false);
                context.Names.Open("types", ["Any", "Self"], ignoreCase: false);
                then(context);
            }),
            Set());

        Assert.Empty(After(_ => { }).Diagnostics);
        Failed(After(context => context.Names.Open("types", ["Self"], ignoreCase: false)), typeof(InvalidOperationException));
        Failed(After(context => context.Names.Open("types", ["Self", "Any"], ignoreCase: true)), typeof(InvalidOperationException));
        Failed(After(context => context.Names.Declare("never opened", "Note", ModelRef.Run)), typeof(InvalidOperationException));
    }
}

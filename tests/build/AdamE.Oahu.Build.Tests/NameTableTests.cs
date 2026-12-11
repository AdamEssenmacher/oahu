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
        var emitted = Run(new FakeEmitter(), Set(("App.IOahuViewModel", "oahu 1 contract Oahu\nstream 0 state Title: string")));

        Assert.Equal(
            [new NativeDiagnostic(EmitRules.ReservedName, NativeSeverity.Error, "[swift] contract App.IOahuViewModel: the generated name Oahu is reserved in module App", HandPath)],
            emitted.Diagnostics);
    }

    // Two contracts that each use a type of one name that are not one type: the set does not refuse them until OAHU043
    // moves to the kernel, and the emitter's names do.
    [Fact]
    public void A_name_declared_twice_in_a_scope_is_reported_on_the_later_origin()
    {
        var other = "oahu 1 contract Alarm\nstream 0 state Next: Time\ntype Time = record {Minute: int}";

        var emitted = Run(new FakeEmitter(), Set(("App.IAlarmViewModel", other), ("App.IClockViewModel", Clock)));

        Assert.Equal(
            [new NativeDiagnostic(EmitRules.NameClash, NativeSeverity.Error,
                "[swift] contract App.IClockViewModel, type Time: the generated name Time is, in module App, the name Time too, generated for " +
                "contract App.IAlarmViewModel, type Time",
                HandPath)],
            emitted.Diagnostics);
    }

    // Two members with one lower-camel spelling are one name.
    [Fact]
    public void Two_members_with_one_lower_camel_spelling_clash()
    {
        var emitted = Run(
            new DelegateEmitter(context =>
            {
                var board = context.Contracts.Contracts[0];
                context.Names.Open("members of Board", ["init"], ignoreCase: false);
                Assert.True(context.Names.Declare("members of Board", NameTable.LowerCamel("URLString"), new ModelRef(board, Members: ImmutableArray.Create("URLString"))));
                Assert.False(context.Names.Declare("members of Board", NameTable.LowerCamel("UrlString"), new ModelRef(board, Members: ImmutableArray.Create("UrlString"))));
                Assert.False(context.Names.Declare("members of Board", NameTable.LowerCamel("Init"), new ModelRef(board, Members: ImmutableArray.Create("Init"))));
            }),
            Set(("App.IBoardViewModel", Board)));

        Assert.Equal(
            [
                (EmitRules.NameClash, "[swift] contract App.IBoardViewModel, UrlString: the generated name urlString is, in members of Board, the name urlString too, generated for contract App.IBoardViewModel, URLString"),
                (EmitRules.ReservedName, "[swift] contract App.IBoardViewModel, Init: the generated name init is reserved in members of Board"),
            ],
            emitted.Diagnostics.Select(diagnostic => (diagnostic.Id, diagnostic.Message)));
    }

    [Fact]
    public void A_scope_that_ignores_case_takes_names_in_other_case_as_one()
    {
        var emitted = Run(
            new DelegateEmitter(context =>
            {
                context.Names.Open("files", ["Aux"], ignoreCase: true);
                context.Names.Open("types", [], ignoreCase: false);
                Assert.False(context.Names.Declare("files", "AUX", ModelRef.Run));
                Assert.True(context.Names.Declare("files", "Note", ModelRef.Run));
                Assert.False(context.Names.Declare("files", "NOTE", ModelRef.Run));
                Assert.True(context.Names.Declare("types", "Note", ModelRef.Run));
                Assert.True(context.Names.Declare("types", "NOTE", ModelRef.Run));
            }),
            Set());

        Assert.Equal(
            ["[swift] the generated name AUX is reserved in files", "[swift] the generated name NOTE is, in files, the name Note too, generated for the run itself"],
            emitted.Diagnostics.Select(diagnostic => diagnostic.Message));
    }

    [Fact]
    public void A_scope_opens_again_only_as_it_was_opened()
    {
        Run(new DelegateEmitter(context =>
        {
            context.Names.Open("types", ["Self", "Any"], ignoreCase: false);
            context.Names.Open("types", ["Any", "Self"], ignoreCase: false);
            Assert.Throws<InvalidOperationException>(() => context.Names.Open("types", ["Self"], ignoreCase: false));
            Assert.Throws<InvalidOperationException>(() => context.Names.Open("types", ["Self", "Any"], ignoreCase: true));
            Assert.Throws<InvalidOperationException>(() => context.Names.Declare("never opened", "Note", ModelRef.Run));
        }), Set());
    }
}

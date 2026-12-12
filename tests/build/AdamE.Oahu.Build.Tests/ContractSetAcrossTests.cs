using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Analyzers.Tests;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The contract set's check of its contracts with each other, OAHU043, over signatures written by hand in assemblies of
/// their own: each party to a clash is an error naming the contract or type it clashes with, and is left out of the
/// set; a contract refused by a rule of its own is compared with none.
/// </summary>
public sealed class ContractSetAcrossTests
{
    private const string Compared = "compared ignoring letter case and underscores";

    private const string Other = "oahu 1 contract Other\nstream 0 state Shown: Person\ntype Person = record {Name: string}";

    // Two contracts of one native name, in two assemblies, are each an error naming the other, and neither is the set's.
    // The types they use read alike, so they are one type and do not clash.
    [Fact]
    public void Two_contracts_of_one_native_name_are_each_refused_naming_the_other()
    {
        var set = Read(("Lib", "Lib.IScreen", SignatureTexts.Sample), ("App", "App.IScreen", SignatureTexts.Sample));

        Assert.Empty(set.Contracts);
        Assert.Equal(
            [
                Clash("App", $"Contract App.IScreen, of assembly App, has the native name Screen, as does contract Lib.IScreen, of assembly Lib, {Compared}. {OneModule}"),
                Clash("Lib", $"Contract Lib.IScreen, of assembly Lib, has the native name Screen, as does contract App.IScreen, of assembly App, {Compared}. {OneModule}"),
            ],
            set.Diagnostics);
    }

    // Three contracts of one native name each name the first of the others in the set's order, and count the rest.
    [Fact]
    public void Three_contracts_of_one_native_name_each_name_one_other_and_count_the_rest()
    {
        var set = Read(("Lib", "Lib.IScreen", SignatureTexts.Sample), ("Mid", "Mid.IScreen", SignatureTexts.Sample), ("App", "App.IScreen", SignatureTexts.Sample));

        Assert.Empty(set.Contracts);
        Assert.Equal(
            [
                Clash("App", $"Contract App.IScreen, of assembly App, has the native name Screen, as do contract Lib.IScreen, of assembly Lib, and 1 other contract, {Compared}. {OneModule}"),
                Clash("Lib", $"Contract Lib.IScreen, of assembly Lib, has the native name Screen, as do contract App.IScreen, of assembly App, and 1 other contract, {Compared}. {OneModule}"),
                Clash("Mid", $"Contract Mid.IScreen, of assembly Mid, has the native name Screen, as do contract App.IScreen, of assembly App, and 1 other contract, {Compared}. {OneModule}"),
            ],
            set.Diagnostics);
    }

    // A contract that uses a type of another's native name is refused naming it; the other, whose own types clash with
    // nothing, is the set's, as the analyzer reports the use alone.
    [Fact]
    public void A_contract_that_uses_a_type_of_another_s_native_name_is_refused_naming_it()
    {
        var uses = "oahu 1 contract Other\nstream 0 state Shown: Screen\ntype Screen = record {Name: string}";

        var set = Read(("App", "App.IScreen", SignatureTexts.Sample), ("Lib", "Lib.IOther", uses));

        Assert.Equal(["App.IScreen"], set.Contracts.Select(contract => contract.Stamp.FullName));
        Assert.Equal(
            [
                Clash("Lib", $"Contract Lib.IOther, of assembly Lib, uses the type Screen, whose name is the native name of contract " +
                    $"App.IScreen, of assembly App, {Compared}. Every contract's native model and the types the contracts use are in " +
                    "one generated module: rename the type or the interface."),
            ],
            set.Diagnostics);
    }

    // Two contracts that use a Person each, of one line but holding Moods that differ, are each refused for both types,
    // whichever order their assemblies are given in.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_contracts_whose_types_of_one_name_differ_are_each_refused_in_either_order(bool appFirst)
    {
        var app = ("App", "App.IA", "oahu 1 contract A\nstream 0 state Shown: Person\ntype Person = record {Mood: Mood}\ntype Mood = enum {Calm}");
        var lib = ("Lib", "Lib.IB", "oahu 1 contract B\nstream 0 state Shown: Person\ntype Person = record {Mood: Mood}\ntype Mood = enum {Busy}");

        var set = appFirst ? Read(app, lib) : Read(lib, app);

        Assert.Empty(set.Contracts);
        Assert.Equal(
            [
                Clash("App", TypeClash("App.IA, of assembly App", "Person", "Lib.IB, of assembly Lib", "Person")),
                Clash("App", TypeClash("App.IA, of assembly App", "Mood", "Lib.IB, of assembly Lib", "Mood")),
                Clash("Lib", TypeClash("Lib.IB, of assembly Lib", "Person", "App.IA, of assembly App", "Person")),
                Clash("Lib", TypeClash("Lib.IB, of assembly Lib", "Mood", "App.IA, of assembly App", "Mood")),
            ],
            set.Diagnostics);
    }

    // Contracts of other native names that use one type, its line and all it reaches alike, share it and clash with none.
    [Fact]
    public void Contracts_that_share_a_type_that_reads_alike_are_the_set_s()
    {
        var set = Read(("App", "App.IScreen", SignatureTexts.Sample), ("Lib", "Lib.IOther", SignatureTexts.Sample.Replace("contract Screen", "contract Other", StringComparison.Ordinal)));

        Assert.Empty(set.Diagnostics);
        Assert.Equal(["Lib.IOther", "App.IScreen"], set.Contracts.Select(contract => contract.Stamp.FullName));
    }

    // A contract refused by a rule of its own is compared with none: the one that shares its native name is the set's,
    // and the refused one's error is its rule's alone.
    [Fact]
    public void A_contract_refused_by_its_own_rule_clashes_with_none()
    {
        var broken = SignatureTexts.Sample.Replace("enum {Calm, Busy}", "enum {}", StringComparison.Ordinal);

        var set = Read(("App", "App.IScreen", broken), ("Lib", "Lib.IScreen", SignatureTexts.Sample));

        Assert.Equal(["Lib.IScreen"], set.Contracts.Select(contract => contract.Stamp.FullName));
        Assert.Equal([ContractRules.Enums], set.Diagnostics.Select(diagnostic => diagnostic.Id));
    }

    // A, B and C each use a Person of their own: each names the first of the others' Persons and the contract that uses
    // it, and counts the rest as types the contracts use, not as the named contract's.
    [Fact]
    public void Three_contracts_each_using_a_type_of_one_name_name_one_and_count_the_rest()
    {
        var set = Read(
            ("Alpha", "Alpha.IAlpha", "oahu 1 contract Alpha\nstream 0 state Shown: Person\ntype Person = record {Name: string}"),
            ("Beta", "Beta.IBeta", "oahu 1 contract Beta\nstream 0 state Shown: Person\ntype Person = record {Name: int}"),
            ("Gamma", "Gamma.IGamma", "oahu 1 contract Gamma\nstream 0 state Shown: Person\ntype Person = record {Name: bool}"));

        const string Rest = ", and contracts use 1 other type of that name";
        Assert.Empty(set.Contracts);
        Assert.Equal(
            [
                Clash("Alpha", TypeClash("Alpha.IAlpha, of assembly Alpha", "Person", "Gamma.IGamma, of assembly Gamma", "Person", Rest)),
                Clash("Beta", TypeClash("Beta.IBeta, of assembly Beta", "Person", "Gamma.IGamma, of assembly Gamma", "Person", Rest)),
                Clash("Gamma", TypeClash("Gamma.IGamma, of assembly Gamma", "Person", "Beta.IBeta, of assembly Beta", "Person", Rest)),
            ],
            set.Diagnostics);
    }

    // A clashes with B, and B with C, but A not with C: all three are refused, each error naming the party it clashes
    // with, contract by contract in the set's order, A, B and C by their native names, whatever order they are given in.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void A_chain_of_clashes_refuses_each_contract_on_it(int rotation)
    {
        (string, string, string)[] contracts =
        [
            ("Alpha", "Alpha.IAlpha", "oahu 1 contract Alpha\nstream 0 state Shown: Person\ntype Person = record {Name: string}"),
            ("Beta", "Beta.IBeta", "oahu 1 contract Beta\nstream 0 state Shown: Person\nstream 1 state Feel: Mood\ntype Person = record {Name: int}\ntype Mood = enum {Calm}"),
            ("Gamma", "Gamma.IGamma", "oahu 1 contract Gamma\nstream 0 state Feel: Mood\ntype Mood = enum {Busy}"),
        ];

        var set = Read([.. contracts.Skip(rotation), .. contracts.Take(rotation)]);

        Assert.Empty(set.Contracts);
        Assert.Equal(
            [
                Clash("Alpha", TypeClash("Alpha.IAlpha, of assembly Alpha", "Person", "Beta.IBeta, of assembly Beta", "Person")),
                Clash("Beta", TypeClash("Beta.IBeta, of assembly Beta", "Person", "Alpha.IAlpha, of assembly Alpha", "Person")),
                Clash("Beta", TypeClash("Beta.IBeta, of assembly Beta", "Mood", "Gamma.IGamma, of assembly Gamma", "Mood")),
                Clash("Gamma", TypeClash("Gamma.IGamma, of assembly Gamma", "Mood", "Beta.IBeta, of assembly Beta", "Mood")),
            ],
            set.Diagnostics);
    }

    // Fifty contracts of 200 records each, in a chain, every record's line in every contract but the last record's, so
    // that no two records are one type and each clashes with 49: the worst the comparison has, k² n. It allocates under
    // a bound half again what it takes, so that a comparison that grows with the square of the records fails it.
    [Fact]
    public void Fifty_contracts_of_two_hundred_clashing_records_are_compared_in_bounded_memory()
    {
        const int Contracts = 50;
        const int Records = 200;
        var stamps = Enumerable.Range(0, Contracts).Select(contract =>
        {
            var name = $"C{contract.ToString(CultureInfo.InvariantCulture)}";
            var text = new StringBuilder($"oahu 1 contract {name}\nstream 0 state Shown: R0");
            for (var record = 0; record < Records - 1; record++)
                text.Append(CultureInfo.InvariantCulture, $"\ntype R{record} = record {{Next: R{record + 1}?}}");
            var signature = text.Append(CultureInfo.InvariantCulture, $"\ntype R{Records - 1} = record {{{name}: int}}").ToString();
            return new StampedContract($"App.I{name}", "App", signature, Parsed(signature));
        }).ToImmutableArray();
        ContractSet Once() => ContractSet.Read(
            ["App.dll"], path => new AssemblyStamps(path, Guid.Empty, stamps, ImmutableArray<NativeDiagnostic>.Empty), TestContext.Current.CancellationToken);
        Once();

        var before = GC.GetAllocatedBytesForCurrentThread();
        var set = Once();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Empty(set.Contracts);
        Assert.Equal(Contracts * Records, set.Diagnostics.Length);
        Assert.True(allocated < Bound, $"The set allocated {allocated} bytes.");
    }

    // About 64 MB are allocated, most of it for the 10,000 errors' words; the comparison of the models takes 21 MB.
    // The check across contracts takes the set's token: cancelled, it throws as it starts, before it compares a model.
    [Fact]
    public void A_cancelled_token_stops_the_check_across_contracts()
    {
        var contracts = new[] { ("App", "App.IScreen"), ("Lib", "Lib.IScreen") }
            .Select(contract => new SetContract(
                new StampedContract(contract.Item2, contract.Item1, SignatureTexts.Sample, Parsed(SignatureTexts.Sample)),
                ImmutableArray.Create(Path.GetFullPath($"{contract.Item1}.dll"))))
            .ToArray();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var diagnostics = ImmutableArray.CreateBuilder<NativeDiagnostic>();

        Assert.Throws<OperationCanceledException>(() => ContractSet.AcrossContracts(contracts, diagnostics, cancelled.Token));
        Assert.Empty(diagnostics);
        Assert.NotEmpty(ContractSet.AcrossContracts(contracts, diagnostics, TestContext.Current.CancellationToken));
    }

    private const long Bound = 96_000_000;

    private const string OneModule = "Every contract's native model is in one generated module: rename all but one of the interfaces.";

    private static string TypeClash(string contract, string type, string other, string otherType) =>
        TypeClash(contract, type, other, otherType, "");

    private static string TypeClash(string contract, string type, string other, string otherType, string rest) =>
        $"Contract {contract}, uses the type {type}, and contract {other}, uses another type {otherType}{rest}, {Compared}: " +
        "they read otherwise, or hold types that do. Every contract's types are in one generated module: rename one.";

    private static NativeDiagnostic Clash(string assembly, string message) =>
        new(ContractRules.NativeNames, NativeSeverity.Error, message, Path.GetFullPath($"{assembly}.dll"));

    // The contracts, each read from an assembly of its own name, with no module version ID, whose signature is written
    // by hand; the paths given in the order of the contracts.
    private static ContractSet Read(params (string Assembly, string FullName, string Signature)[] contracts) =>
        ContractSet.Read(
            contracts.Select(contract => $"{contract.Assembly}.dll"),
            path => new AssemblyStamps(
                path,
                null,
                contracts.Where(contract => Path.GetFullPath($"{contract.Assembly}.dll") == path)
                    .Select(contract => new StampedContract(contract.FullName, contract.Assembly, contract.Signature, Parsed(contract.Signature)))
                    .ToImmutableArray(),
                ImmutableArray<NativeDiagnostic>.Empty),
            TestContext.Current.CancellationToken);

    private static ContractModel Parsed(string signature)
    {
        var (model, problem) = ContractSignature.Parse(signature);
        Assert.Null(problem);
        return model!;
    }
}

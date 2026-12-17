using System.Collections.Immutable;
using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Analyzers.Tests;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The contract set, over assemblies the compiler emits from contracts with Oahu's generator, as the stamp reader's tests
/// build them, and over signatures written by hand where a rule is to be broken: each assembly is read once, one build
/// of an assembly is one input, one contract is one contract however many assemblies register it, a contract that
/// breaks a rule is left out with the rule's own ID, and nothing depends on the order the paths are given in.
/// </summary>
public sealed class ContractSetTests : IDisposable
{
    private readonly StampReaderTests _builds = new();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-contract-set-");

    public void Dispose()
    {
        _builds.Dispose();
        _directory.Delete(recursive: true);
    }

    [Fact]
    public void A_contract_one_assembly_registers_is_the_set_s()
    {
        var path = _builds.Build("App.Contracts", [StampReaderTests.Screen]).Path(reference: false);

        var set = ContractSet.Read([path], TestContext.Current.CancellationToken);

        Assert.Empty(set.Diagnostics);
        Assert.False(set.HasErrors);
        Assert.Equal([path], set.Assemblies);
        Assert.Equal([new SetContract(Assert.Single(StampReader.Read(path).Contracts), ImmutableArray.Create(path))], set.Contracts);
        Assert.Empty(set.Refused);
        Assert.False(set.Unnamed);
    }

    // Every vector's contract, compiled together and read as built and as its reference assembly, two builds that
    // register the same contracts: each is one contract, in the order of its native name, and none breaks a rule.
    [Fact]
    public void The_vectors_pass_through_the_set_clean()
    {
        var vectors = SignatureTexts.Vectors.Select(row => row.Data).ToArray();
        var built = _builds.Build("Vectors", vectors.Select(vector => File.ReadAllText(Path.Combine(SignatureTexts.VectorsDirectory, vector, "Contract.cs"))));
        string[] paths = [.. new[] { built.Path(reference: false), built.Path(reference: true) }.Order(StringComparer.Ordinal)];

        var set = ContractSet.Read(paths, TestContext.Current.CancellationToken);

        Assert.Empty(set.Diagnostics);
        Assert.Equal(paths, set.Assemblies);
        Assert.Equal(
            vectors.Select(vector => File.ReadAllText(Path.Combine(SignatureTexts.VectorsDirectory, vector, "signature.txt")).TrimEnd('\n')).Order(StringComparer.Ordinal),
            set.Contracts.Select(contract => contract.Stamp.Signature).Order(StringComparer.Ordinal));
        Assert.Equal(set.Contracts.Select(contract => contract.Stamp.Model.NativeName).Order(StringComparer.Ordinal), set.Contracts.Select(contract => contract.Stamp.Model.NativeName));
        Assert.All(set.Contracts, contract => Assert.Equal(paths, contract.RegisteredIn));
    }

    // However often a path is given, and however it is spelled, the assembly is read once: 10,000 paths to one file
    // are one read.
    [Fact]
    public void A_path_given_many_times_is_read_once()
    {
        var path = _builds.Build("App.Contracts", [StampReaderTests.Screen]).Path(reference: false);
        var directory = Path.GetDirectoryName(path)!;
        string[] spellings = [path, Path.Combine(directory, ".", Path.GetFileName(path)), Path.Combine(directory, "..", Path.GetFileName(directory), Path.GetFileName(path)), Path.GetRelativePath(Environment.CurrentDirectory, path)];
        var reads = 0;
        AssemblyStamps Counted(string given)
        {
            reads++;
            return StampReader.Read(given);
        }

        var set = ContractSet.Read(Enumerable.Range(0, 10_000).Select(index => spellings[index % spellings.Length]), Counted, TestContext.Current.CancellationToken);

        Assert.Equal(1, reads);
        Assert.Equal(ContractSet.Read([path], TestContext.Current.CancellationToken), set);
    }

    // A copy of an assembly's file is the same build, with the same module version ID: one assembly, the first path in
    // ordinal order, whose diagnostics are given once.
    [Fact]
    public void Two_copies_of_one_build_are_one_assembly()
    {
        var contracts = _builds.Build("App.Contracts", [StampReaderTests.Screen]).Path(reference: false);
        var plain = _builds.Build("App.Plain", ["namespace App; public sealed class Plain;"], generate: false).Path(reference: false);
        var contractsCopy = CopyOf(contracts, "a");
        var plainCopy = CopyOf(plain, "b");
        var firstContracts = Min(contracts, contractsCopy);
        var firstPlain = Min(plain, plainCopy);

        var set = ContractSet.Read([contracts, plain, contractsCopy, plainCopy], TestContext.Current.CancellationToken);

        Assert.Equal(new[] { firstContracts, firstPlain }.Order(StringComparer.Ordinal), set.Assemblies);
        Assert.Equal([firstContracts], Assert.Single(set.Contracts).RegisteredIn);
        Assert.Equal(StampReader.Read(firstPlain).Diagnostics, set.Diagnostics);
        Assert.Equal(NativeRules.NoContracts, Assert.Single(set.Diagnostics).Id);
    }

    // A copy of an assembly's file changed after its build, here in one character of its contract's signature, keeps
    // the module version ID and reads otherwise: it is an assembly of its own, and the contract the two register with
    // two signatures is OAHU208, naming both paths, whatever order they are given in.
    [Fact]
    public void A_copy_changed_after_its_build_is_not_the_same_build()
    {
        var original = _builds.Build("App.Contracts", [StampReaderTests.Screen, StampReaderTests.GenericLooking]).Path(reference: false);
        var changed = CopyOf(original, "changed");
        var image = File.ReadAllBytes(changed);
        var text = "stream 0 state Title: string"u8.ToArray();
        var at = image.AsSpan().IndexOf(text);
        Assert.True(at >= 0, "The signature is in the image as UTF-8.");
        Assert.Equal(-1, image.AsSpan(at + 1).IndexOf(text));
        image[at + "stream 0 state Ti".Length] = (byte)'r';
        File.WriteAllBytes(changed, image);
        Assert.Equal(StampReader.Read(original).Mvid, StampReader.Read(changed).Mvid);
        string[] paths = [.. new[] { original, changed }.Order(StringComparer.Ordinal)];

        var set = ContractSet.Read([original, changed], TestContext.Current.CancellationToken);

        Assert.Equal(set, ContractSet.Read([changed, original], TestContext.Current.CancellationToken));
        Assert.Equal(paths, set.Assemblies);
        Assert.Equal(["App.List1.IGrid2ViewModel"], set.Contracts.Select(contract => contract.Stamp.FullName));
        Assert.Equal(paths, set.Contracts[0].RegisteredIn);
        var diagnostic = Assert.Single(set.Diagnostics);
        Assert.Equal((NativeRules.SignaturesDiffer, paths[0]), (diagnostic.Id, diagnostic.Assembly));
        Assert.Contains($"by {paths[0]}, {paths[1]}, which", diagnostic.Message, StringComparison.Ordinal);
    }

    // A contract registered by its own assembly and by another, from a copy of its exporter, with the same signature:
    // one contract, registered in both.
    [Fact]
    public void One_contract_two_assemblies_register_with_one_signature_is_one_contract()
    {
        var contracts = _builds.Build("App.Contracts", [StampReaderTests.Screen]);
        var registrations = _builds.Build("App.Registrations", [ExporterElsewhere(contracts)], generate: false, contracts.Reference);
        string[] paths = [.. new[] { contracts.Path(reference: false), registrations.Path(reference: false) }.Order(StringComparer.Ordinal)];

        var set = ContractSet.Read(paths, TestContext.Current.CancellationToken);

        Assert.Empty(set.Diagnostics);
        var contract = Assert.Single(set.Contracts);
        Assert.Equal(("App.IScreenViewModel", "App.Contracts"), (contract.Stamp.FullName, contract.Stamp.Assembly));
        Assert.Equal(paths, contract.RegisteredIn);
        Assert.Equal(paths[0], contract.Assembly);
    }

    // Two builds of one assembly from two versions of a contract: the contract is not in the set, and the error names
    // each assembly; the contract they agree on is.
    [Fact]
    public void One_contract_registered_with_two_signatures_is_an_error_naming_each_assembly()
    {
        var older = _builds.Build("App.Contracts", [StampReaderTests.Screen, StampReaderTests.GenericLooking]).Path(reference: false);
        var newer = _builds.Build("App.Contracts", [Changed(StampReaderTests.Screen), StampReaderTests.GenericLooking]).Path(reference: false);
        string[] paths = [.. new[] { older, newer }.Order(StringComparer.Ordinal)];

        var set = ContractSet.Read([newer, older], TestContext.Current.CancellationToken);

        Assert.Equal(["App.List1.IGrid2ViewModel"], set.Contracts.Select(contract => contract.Stamp.FullName));
        Assert.Equal(paths, set.Contracts[0].RegisteredIn);
        Assert.Equal(
            [new NativeDiagnostic(
                NativeRules.SignaturesDiffer,
                NativeSeverity.Error,
                $"Contract App.IScreenViewModel, of assembly App.Contracts, is registered with 2 different signatures, by {paths[0]}, " +
                $"{paths[1]}, which were built from different versions of the contract, or changed after they were built. Build each " +
                "of them from the same version, or give only one of them.",
                paths[0])],
            set.Diagnostics);
        Assert.True(set.HasErrors);
    }

    // The stamp reader's diagnostics are the set's, as the reader gives them, assembly by assembly in ordinal order of
    // their paths: here an assembly that registers nothing, one that is not there, and one that is unreadable.
    [Fact]
    public void The_reader_s_diagnostics_are_carried_through_unchanged()
    {
        var contracts = _builds.Build("App.Contracts", [StampReaderTests.Screen]).Path(reference: false);
        var plain = _builds.Build("App.Plain", ["namespace App; public sealed class Plain;"], generate: false).Path(reference: false);
        var missing = Path.Combine(_directory.FullName, "missing.dll");
        var text = Path.Combine(_directory.FullName, "text.dll");
        File.WriteAllText(text, "not an assembly");
        string[] paths = [contracts, plain, missing, text];

        var set = ContractSet.Read(paths, TestContext.Current.CancellationToken);

        Assert.Equal(paths.Order(StringComparer.Ordinal), set.Assemblies);
        Assert.Equal(paths.Order(StringComparer.Ordinal).SelectMany(path => StampReader.Read(path).Diagnostics), set.Diagnostics);
        Assert.Equal(3, set.Diagnostics.Length);
        Assert.Equal(["App.IScreenViewModel"], set.Contracts.Select(contract => contract.Stamp.FullName));
    }

    // Paths of every kind the set tells apart, in any order and with repeats: the set is the same. Its contracts are in
    // ordinal order of their native names, then of their assemblies' names, then of their full names, two contracts of
    // one native name included; its diagnostics are the reader's in the order of the assemblies, then the contracts
    // registered with different signatures, then the rules the contracts break.
    [Fact]
    public void The_set_does_not_depend_on_the_order_of_the_paths()
    {
        var several = _builds.Build("App.Several", [Several]);
        var second = _builds.Build("B.Contracts", [StampReaderTests.Screen]).Path(reference: false);
        var first = _builds.Build("A.Contracts", [StampReaderTests.Screen]).Path(reference: false);
        var older = _builds.Build("App.Contracts", [StampReaderTests.Screen]).Path(reference: false);
        var newer = _builds.Build("App.Contracts", [Changed(StampReaderTests.Screen)]).Path(reference: false);
        var plain = _builds.Build("App.Plain", ["namespace App; public sealed class Plain;"], generate: false).Path(reference: false);
        var refused = _builds.Copy("(Signature = \"oahu 3 contract ScreenViewModel\\nstream 0 state Title: Pet\\ntype Pet = union {}\")");
        string[] paths =
        [
            several.Path(reference: false), several.Path(reference: true), CopyOf(several.Path(reference: false), "copy"), second, first,
            older, newer, plain, refused, Path.Combine(_directory.FullName, "missing.dll"),
        ];

        var expected = ContractSet.Read(paths, TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                ("AlphaViewModel", "App.Several", "App.Deep.IAlphaViewModel"),
                ("BetaViewModel", "App.Several", "App.Outer+IBetaViewModel"),
            ],
            expected.Contracts.Select(contract => (contract.Stamp.Model.NativeName, contract.Stamp.Assembly, contract.Stamp.FullName)));
        Assert.Equal(expected.Assemblies.Order(StringComparer.Ordinal), expected.Assemblies);
        Assert.Equal(paths.Length - 1, expected.Assemblies.Length);
        var read = expected.Assemblies.SelectMany(path => StampReader.Read(path).Diagnostics).ToArray();
        Assert.Equal(read, expected.Diagnostics.Take(read.Length));
        // A.Contracts and B.Contracts each define the screen's contract, of one native name: both are refused, A's first.
        Assert.Equal(
            [NativeRules.SignaturesDiffer, ContractRules.Unions, ContractRules.NativeNames, ContractRules.NativeNames],
            expected.Diagnostics.Skip(read.Length).Select(diagnostic => diagnostic.Id));
        Assert.Equal([first, second], expected.Diagnostics.TakeLast(2).Select(diagnostic => diagnostic.Assembly));
        // Each contract refused, by its signatures, its rule or its clash, is named, and the missing assembly may have
        // registered any.
        Assert.Equal(
            [("App.IScreenViewModel", "A.Contracts"), ("App.IScreenViewModel", "App.Contracts"), ("App.IScreenViewModel", "App.Copy"), ("App.IScreenViewModel", "B.Contracts")],
            expected.Refused);
        Assert.True(expected.Unnamed);

        var random = new Random(20261211);
        for (var round = 0; round < 20; round++)
        {
            var given = paths.Concat(paths.Where(_ => random.Next(2) == 0)).OrderBy(_ => random.Next()).ToArray();

            Assert.Equal(expected, ContractSet.Read(given, TestContext.Current.CancellationToken));
        }

        Assert.Equal(expected, ContractSet.Read(paths.Reverse(), TestContext.Current.CancellationToken));
        Assert.Equal(expected, ContractSet.Read(paths.Order(StringComparer.Ordinal), TestContext.Current.CancellationToken));
    }

    // A signature that is read and that a kernel refuses, in an assembly the compiler emits: one breaks a rule of the
    // shape, one a rule of the graph, and one a rule of names. Each is the rule's own error, naming the contract, its assembly and what
    // breaks the rule, and the assembly's other contracts are the set's.
    [Theory]
    [InlineData(
        "stream 0 state Title: Pet\\ntype Pet = union {}",
        ContractRules.Unions,
        "union Pet has no case")]
    [InlineData(
        "stream 0 state Title: Loop\\ntype Loop = record {Again: Loop}",
        ContractRules.Cycles,
        "record Loop holds itself through record fields alone: Loop.Again holds Loop")]
    [InlineData(
        "stream 0 state Title: Pet\\ntype Pet = union {P_ET {}}",
        ContractRules.CaseNames,
        "case P_ET of union Pet has its union's name, compared ignoring letter case and underscores")]
    public void A_signature_a_kernel_refuses_is_the_rule_s_error_and_leaves_the_others(string lines, string rule, string finding)
    {
        var refused = _builds.Copy($"(Signature = \"oahu 3 contract ScreenViewModel\\n{lines}\")");
        var other = _builds.Build("App.Other", [StampReaderTests.GenericLooking]).Path(reference: false);

        var set = ContractSet.Read([refused, other], TestContext.Current.CancellationToken);

        Assert.Equal(["App.List1.IGrid2ViewModel"], set.Contracts.Select(contract => contract.Stamp.FullName));
        Assert.Equal([new NativeDiagnostic(rule, NativeSeverity.Error, Refused("App.IScreenViewModel", "App.Copy", finding), refused)], set.Diagnostics);
    }

    // Each rule the kernels hold, broken in a signature written by hand, which the reader reads: each row changes the
    // sample signature in one place, and gives each finding the set reports.
    public static TheoryData<string, string, string, string> Broken => new()
    {
        { "list Rows: Row", "list Rows: Row?", ContractRules.StreamShape, "the row of keyed list Rows is nullable" },
        { "stream 0 state Person: Person", "stream 0 state R_OWS: Person", ContractRules.MemberNames, "stream or method Rows has the name of R_OWS, compared ignoring letter case and underscores" },
        { "{Calm, Busy}", "{Calm, C_ALM}", ContractRules.Enums, "member C_ALM of enum Mood has the name of Calm, compared ignoring letter case and underscores" },
        { "enum {Calm, Busy}", "enum {}", ContractRules.Enums, "enum Mood has no member" },
        { "Cat {Name: string}", "Cat {Name: string, name: int}", ContractRules.FieldNames, "field name of case Cat of union Pet has the name of Name, compared ignoring letter case and underscores" },
        { "{Text: string}", "{Text: string, T_EXT: int}", ContractRules.FieldNames, "field T_EXT of record Query has the name of Text, compared ignoring letter case and underscores" },
        { "union {Cat {Name: string}, Dog {}}", "union {}", ContractRules.Unions, "union Pet has no case" },
        { "{Text: string}", "{Text: unit}", ContractRules.NoValueOutsideEvents, "field Text of record Query has OahuUnit in its value, where only the whole value of an events stream may be OahuUnit" },
        { "member 0 method Save()", "member 0 method Save(value: unit)", ContractRules.NoValueOutsideEvents, "method Save has OahuUnit in its value, where only the whole value of an events stream may be OahuUnit" },
        { "stream 0 state Person: Person\nstream 1 editable Title: string", "stream 0 state Person: unit\nstream 1 editable Title: Person", ContractRules.NoValueOutsideEvents, "stream Person has OahuUnit in its value, where only the whole value of an events stream may be OahuUnit" },
        { "= keyed record {", "= record {", ContractRules.Rows, "the row of keyed list Rows is not a keyed record or union" },
        { "{Key: string, Tags", "{Tags", ContractRules.Rows, "row Row has no field Key" },
        { "{Key: string, Tags", "{Key: string?, Tags", ContractRules.Rows, "field Key of row Row is not a string that is never null" },
        { "keyed record {Key: string, Tags: list<string?>?}", "keyed union {A {Key: int}, B {Key: int}}", ContractRules.Rows, "field Key of row Row, which each of its cases has, is not a string that is never null in each" },
        { "Tags: list<string?>?", "I_D: string", ContractRules.Rows, "row Row has a field I_D: a row has no field Id, compared ignoring letter case and underscores" },
        { "keyed record {Key: string, Tags: list<string?>?}", "keyed union {A {Key: string}, B {Key: string, id: int}}", ContractRules.Rows, "case B of row Row has a field id: a row has no field Id, compared ignoring letter case and underscores" },
        { "keyed record {Key: string, Tags: list<string?>?}", "keyed union {A {Key: string, Id: int}, B {Key: string, Id: int}}", ContractRules.Rows, "the cases of row Row each have a field Id: a row has no field Id, compared ignoring letter case and underscores" },
        { "union {Cat {Name: string}, Dog {}}", "union {Cat {Name: string, Next: Pet}}", ContractRules.Buildable, "union Pet has no case that can be built: each holds a value that cannot be built, through Cat.Next" },
        { "union {Cat {Name: string}, Dog {}}", "union {Cat {Name: string, Next: Pet}, Dog {Pet: Pet}}", ContractRules.Buildable, "union Pet has no case that can be built: each holds a value that cannot be built, through Cat.Next, Dog.Pet" },
        { "{Text: string}", "{Text: string, Next: Query}", ContractRules.Cycles, "record Query holds itself through record fields alone: Query.Next holds Query" },
        { "{Text: string}", "{Text: string, Next: Note}\ntype Note = record {Next: Mark}\ntype Mark = record {Back: Query}", ContractRules.Cycles, "record Mark holds itself through record fields alone: Mark.Back holds Query, Query.Next holds Note, Note.Next holds Mark" },
        { "{Text: string}", "{Text: string, Next: Note}\ntype Note = record {Next: Mark, Back: Query}\ntype Mark = record {Back: Note}", ContractRules.Cycles, "record Mark holds itself through record fields alone: Mark.Back holds Note, Note.Next holds Mark. It and 1 more record not on this way hold each other through record fields alone: once this way is fixed, a way back left among them is reported" },
        { "{Text: string}", "{Text: string, Marks: list<Mark>}\ntype Mark = record {}", ContractRules.ListItems, "field Marks of record Query has a list whose item is record Mark, which is no bytes" },
        { "type Query = record {Text: string}", "type Query = record {Text: string, More: Q_UERY}\ntype Q_UERY = enum {A}", ContractRules.TypeNames, "type Q_UERY has the name of type Query, compared ignoring letter case and underscores" },
        { "type Query = record {Text: string}", "type Query = record {Text: string, More: S_creen}\ntype S_creen = enum {A}", ContractRules.TypeNames, "type S_creen has the contract's native name Screen, compared ignoring letter case and underscores" },
        { "Cat {Name: string}", "P_ET {Name: string}", ContractRules.CaseNames, "case P_ET of union Pet has its union's name, compared ignoring letter case and underscores" },
        { "Dog {}", "C_AT {}", ContractRules.CaseNames, "case C_AT of union Pet has the name of case Cat, compared ignoring letter case and underscores" },
        { "keyed record {Key: string, Tags: list<string?>?}", "keyed union {K_EY {Key: string}, Card {Key: string}}", ContractRules.CaseNames, "case K_EY of union Row has the name of the union's field Key, which each of its cases has, compared ignoring letter case and underscores" },
        {
            "{Text: string}",
            "{Value: Group}\ntype Group = record {A: Block, B: Block, C: Block}\ntype Block = record {A: Part, B: Part, C: Part, D: Part}\n" +
            "type Part = record {A: Quad, B: Quad, C: Quad, D: Quad}\ntype Quad = record {A: Leaf, B: Leaf, C: Leaf, D: Leaf}\ntype Leaf = record {}",
            ContractRules.ZeroByteConstruction, "reading record Query from no bytes constructs more than 256 records"
        },
        {
            "{Text: string}",
            "{Next: D1}\n" + string.Join("\n", Enumerable.Range(1, 63).Select(i => $"type D{i} = record {{Next: D{i + 1}}}")) + "\ntype D64 = record {N: int}",
            ContractRules.MinimumWireDepth, "the value of method Find, Query, is nested at least 65 deep on the wire, past the 64 the wire allows"
        },
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public void A_rule_a_signature_breaks_is_the_rule_s_error_naming_what_breaks_it(string from, string to, string rule, string finding)
    {
        Assert.Contains(from, SignatureTexts.Sample, StringComparison.Ordinal);
        var signature = SignatureTexts.Sample.Replace(from, to, StringComparison.Ordinal);
        Assert.Null(ContractSignature.Parse(signature).Problem);

        var set = Hand(("App.IScreen", signature), ("App.IOther", SignatureTexts.Sample.Replace("contract Screen", "contract Other", StringComparison.Ordinal)));

        Assert.Equal(["App.IOther"], set.Contracts.Select(contract => contract.Stamp.FullName));
        Assert.Equal([new NativeDiagnostic(rule, NativeSeverity.Error, Refused("App.IScreen", "App", finding), HandPath)], set.Diagnostics);
    }

    // A contract whose shape and names each break a rule is refused with both: the shape's first, then the names', as
    // they read different facts and the analyzer reports both. Its graph, which reads only an accepted shape, is not
    // checked.
    [Fact]
    public void A_contract_that_breaks_a_rule_of_its_shape_and_one_of_its_names_has_both_errors()
    {
        var signature = SignatureTexts.Sample
            .Replace("enum {Calm, Busy}", "enum {}", StringComparison.Ordinal)
            .Replace("Dog {}", "C_AT {}", StringComparison.Ordinal);
        Assert.Null(ContractSignature.Parse(signature).Problem);

        var set = Hand(("App.IScreen", signature));

        Assert.Empty(set.Contracts);
        Assert.Equal(
            [
                new NativeDiagnostic(ContractRules.Enums, NativeSeverity.Error, Refused("App.IScreen", "App", "enum Mood has no member"), HandPath),
                new NativeDiagnostic(ContractRules.CaseNames, NativeSeverity.Error,
                    Refused("App.IScreen", "App", "case C_AT of union Pet has the name of case Cat, compared ignoring letter case and underscores"), HandPath),
            ],
            set.Diagnostics);
    }

    // A ring of 8,000 records is read in time linear in its size, and its message names the first steps of the way
    // back, the number of fields between, and the last, as the analyzer's does.
    [Fact]
    public void A_long_ring_of_records_is_said_in_bounded_words()
    {
        const int Records = 8_000;
        var ring = string.Join("\n", Enumerable.Range(0, Records).Select(i => $"type R{i} = record {{Next: R{(i + 1) % Records}}}"));
        var signature = SignatureTexts.Sample.Replace("type Query = record {Text: string}", "type Query = record {Text: string, Ring: R0}\n" + ring, StringComparison.Ordinal);
        Assert.Null(ContractSignature.Parse(signature).Problem);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var set = Hand(("App.IScreen", signature));

        watch.Stop();
        Assert.Empty(set.Contracts);
        var steps = string.Join(", ", Enumerable.Range(0, 8).Select(i => $"R{i}.Next holds R{i + 1}"));
        Assert.Equal(
            [new NativeDiagnostic(
                ContractRules.Cycles,
                NativeSeverity.Error,
                Refused("App.IScreen", "App", $"record R0 holds itself through record fields alone: {steps}, then 7991 fields more, then R7999.Next holds R0"),
                HandPath)],
            set.Diagnostics);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"The set took {watch.Elapsed}.");
    }

    // The sample breaks no rule, so a row's finding is the change's alone.
    [Fact]
    public void The_sample_signature_breaks_no_rule()
    {
        var set = Hand(("App.IScreen", SignatureTexts.Sample));

        Assert.Empty(set.Diagnostics);
        Assert.Single(set.Contracts);
    }

    private const string Several = """
        using AdamE.Oahu;

        namespace App.Deep
        {
            [OahuContract]
            public interface IAlphaViewModel { IOahuState<string> Name { get; } }
        }

        namespace App
        {
            public static class Outer
            {
                [OahuContract]
                public interface IBetaViewModel { IOahuState<int> Count { get; } }
            }
        }
        """;

    private static readonly string HandPath = Path.GetFullPath("App.dll");

    // The contracts read from one assembly, App, whose signatures are written by hand.
    private static ContractSet Hand(params (string FullName, string Signature)[] contracts) =>
        ContractSet.Read(
            ["App.dll"],
            path => new AssemblyStamps(
                path,
                Guid.Empty,
                contracts.Select(contract => new StampedContract(contract.FullName, "App", contract.Signature, ContractSignature.Parse(contract.Signature).Model!)).OrderBy(contract => contract.FullName, StringComparer.Ordinal).ToImmutableArray(),
                ImmutableArray<NativeDiagnostic>.Empty),
            TestContext.Current.CancellationToken);

    private static string Refused(string contract, string assembly, string finding) =>
        $"Contract {contract}, of assembly {assembly}, has a signature that breaks a rule of contracts: {finding}. Its assembly " +
        "was built with another version of AdamE.Oahu, or its signature was changed after the build. Rebuild the assembly " +
        $"with AdamE.Oahu {StampReader.PackageVersion}, the version of this build tool.";

    // The contract with one more method, as its next version.
    private static string Changed(string screen)
    {
        const string Save = "void Save(Note note);";
        Assert.Contains(Save, screen, StringComparison.Ordinal);
        return screen.Replace(Save, Save + "\n    void Clear();", StringComparison.Ordinal);
    }

    // The generated exporter of the screen's contract, moved to another namespace to be compiled into another assembly.
    private static string ExporterElsewhere(StampReaderTests.Built contracts) =>
        contracts.Exporter("App.ScreenViewModelExporter")
            .Replace("global::App.ScreenViewModelExporter", "global::Elsewhere.ScreenViewModelExporter", StringComparison.Ordinal)
            .Replace("namespace App\n", "namespace Elsewhere\n", StringComparison.Ordinal);

    private string CopyOf(string path, string folder)
    {
        var copy = Path.Combine(Directory.CreateDirectory(Path.Combine(_directory.FullName, folder)).FullName, Path.GetFileName(path));
        File.Copy(path, copy);
        return copy;
    }

    private static string Min(string one, string other) => string.CompareOrdinal(one, other) <= 0 ? one : other;
}

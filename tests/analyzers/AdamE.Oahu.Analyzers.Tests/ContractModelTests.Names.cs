using AdamE.Oahu.Analyzers.Model;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The rules of names checked on a model read from a signature: one contract's types and cases, and the contracts of
/// an app with each other.
/// </summary>
public sealed partial class ContractModelTests
{
    // The one row of LeftToTheBuilder whose rule of names a model cannot see: a case with the name of a field of its
    // union. A model keeps a union's fields as its cases', so which are the union's own is not known.
    private const string CaseNamedAsAUnionsField = "a case of a row with the name of its key";

    [Fact]
    public void The_sample_breaks_no_rule_of_names() =>
        Assert.Empty(NameFindings(Sample));

    // A row of OAHU022 or OAHU042 breaks that rule once, but for the one a model cannot see, and a row of any other rule
    // breaks none of them.
    [Theory]
    [MemberData(nameof(LeftToTheBuilder))]
    public void A_text_left_to_the_builder_breaks_the_rule_of_names_it_is_left_for_once(
        string rule, string what, string from, string to, string sourceFrom, string sourceTo)
    {
        _ = (sourceFrom, sourceTo); // The row's change to the sample as C#, which the builder refuses.
        var index = Sample.IndexOf(from, StringComparison.Ordinal);

        var findings = NameFindings(Sample.Remove(index, from.Length).Insert(index, to));

        if (rule is ContractRules.TypeNames or ContractRules.CaseNames && what != CaseNamedAsAUnionsField)
            Assert.Equal([rule], findings.Select(finding => finding.Finding.Rule));
        else
            Assert.Empty(findings);
    }

    [Theory]
    [MemberData(nameof(Signatures))]
    public void A_text_near_one_that_breaks_a_rule_breaks_no_rule_of_names(string what, string from, string to)
    {
        Assert.NotEmpty(what);
        var index = Sample.IndexOf(from, StringComparison.Ordinal);

        Assert.Empty(NameFindings(Sample.Remove(index, from.Length).Insert(index, to)));
    }

    // A case's findings are at its union, by the cases' indexes; the types' are at no place, by the types' indexes.
    [Fact]
    public void Each_name_finding_is_found_at_its_place_in_the_model()
    {
        var text = Sample
            .Replace("Pet = union {Cat {Name: string}, Dog {}}", "Pet = union {Cat {Name: string}, P_ET {}, C_AT {}}", StringComparison.Ordinal)
            .Replace("{Text: string}", "{Text: string, More: S_creen, Again: MOOD}\ntype S_creen = enum {A}\ntype MOOD = enum {B}", StringComparison.Ordinal);
        var (model, problem) = ContractSignature.Parse(text);
        Assert.Null(problem);

        var findings = ContractChecks.CheckNames(model!);

        var pet = model!.Types.Select((type, index) => (type.Name, index)).Single(type => type.Name == "Pet").index;
        Assert.Equal(
            [
                (new ContractChecks.ShapePlace(Type: pet), ContractChecks.NameProblem.UnionsName, "P_ET", ""),
                (new ContractChecks.ShapePlace(Type: pet), ContractChecks.NameProblem.SameName, "C_AT", "Cat"),
                (ContractChecks.ShapePlace.None, ContractChecks.NameProblem.SameName, "MOOD", "Mood"),
                (ContractChecks.ShapePlace.None, ContractChecks.NameProblem.ContractsNativeName, "S_creen", ""),
            ],
            findings.Select(found => (found.Place, found.Finding.Problem,
                found.Place.Type == ContractChecks.Nothing ? model.Types[found.Finding.At].Name : model.Types[pet].Cases[found.Finding.At].Name,
                found.Finding.First == ContractChecks.Nothing ? "" :
                    found.Place.Type == ContractChecks.Nothing ? model.Types[found.Finding.First].Name : model.Types[pet].Cases[found.Finding.First].Name)));
    }

    private static ContractModel Parsed(string text)
    {
        var (model, problem) = ContractSignature.Parse(text);
        Assert.Null(problem);
        return model!;
    }

    private static IEnumerable<ContractChecks.ModelNameFinding> NameFindings(string text) => ContractChecks.CheckNames(Parsed(text));
}

using System.Globalization;
using System.Text;
using AdamE.Oahu.Analyzers.Model;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>What comparing contracts with each other costs, where their types reach long chains of others.</summary>
public sealed partial class ContractModelTests
{
    // A contract of 2,000 records, each holding the next through a nullable field, is about 86 KB of signature. Compared
    // alone, nothing can clash; compared with a second contract of the same records, every record has its name and line
    // in both, and each is compared with its twin through all it reaches. Each allocates a few megabytes, where taking
    // each record with every line it reaches allocated over 300 MB for one contract and over 600 MB for two.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Contracts_of_long_chains_of_records_are_compared_in_little_memory(int count)
    {
        const int Records = 2_000;
        var models = Enumerable.Range(0, count).Select(contract => Parsed(Chain($"C{contract.ToString(CultureInfo.InvariantCulture)}", Records))).ToArray();
        var given = models.Select((model, index) => ("App", $"App.IC{index.ToString(CultureInfo.InvariantCulture)}", model)).ToArray();
        ContractChecks.CheckAcrossContracts(given, TestContext.Current.CancellationToken);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var across = ContractChecks.CheckAcrossContracts(given, TestContext.Current.CancellationToken);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(Records, across.Types.Length);
        Assert.Empty(across.Findings);
        Assert.True(allocated < 32_000_000, $"Comparing {count} contract(s) of {Records} records allocated {allocated} bytes.");
    }

    private static string Chain(string contract, int records)
    {
        var text = new StringBuilder($"oahu 1 contract {contract}\nstream 0 state Shown: R0");
        for (var record = 0; record < records - 1; record++)
            text.Append(CultureInfo.InvariantCulture, $"\ntype R{record} = record {{Next: R{record + 1}?}}");
        return text.Append(CultureInfo.InvariantCulture, $"\ntype R{records - 1} = record {{N: int}}").ToString();
    }
}

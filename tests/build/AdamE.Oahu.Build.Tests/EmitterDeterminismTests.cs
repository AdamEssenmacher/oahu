using System.Globalization;
using System.Text;
using AdamE.Oahu.Analyzers.Tests;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The property an emitter keeps, checked by behaviour: what it plans depends only on its context. Each emitter runs
/// twice over one set of contracts, the second time under another culture, time zone and working folder, and more than
/// a second later; both runs plan the same files, byte for byte, and report the same diagnostics. A new emitter joins
/// <see cref="Emitters"/> with the options a run gives it.
/// </summary>
/// <remarks>
/// The tests change the process's working folder and time zone, so they run alone, not beside other tests.
/// </remarks>
[Collection(nameof(EmitterDeterminismTests))]
[CollectionDefinition(nameof(EmitterDeterminismTests), DisableParallelization = true)]
public sealed class EmitterDeterminismTests
{
    // Each emitter, by a name, with the options a run gives it.
    public static TheoryData<string> Emitters => new() { "fake swift", "fake kotlin" };

    private static (INativeEmitter Emitter, IReadOnlyDictionary<string, string> Options) Emitter(string name) => name switch
    {
        "fake swift" => (new FakeEmitter("swift"), EmitContextTests.Module),
        "fake kotlin" => (new FakeEmitter("kotlin"), EmitContextTests.Module),
        _ => throw new ArgumentException(name, nameof(name)),
    };

    [Theory]
    [MemberData(nameof(Emitters))]
    public async Task An_emitter_plans_the_same_bytes_under_another_culture_time_zone_folder_and_time(string name)
    {
        var set = Vectors();
        var first = Run(name, set);

        await Task.Delay(TimeSpan.FromSeconds(1.1), TestContext.Current.CancellationToken);
        var (culture, uiCulture, folder, zone) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture, Directory.GetCurrentDirectory(), Environment.GetEnvironmentVariable("TZ"));
        var elsewhere = Directory.CreateTempSubdirectory("oahu-determinism-");
        Emitted second;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ar-SA");
            Directory.SetCurrentDirectory(elsewhere.FullName);
            Environment.SetEnvironmentVariable("TZ", "Asia/Kathmandu");
            TimeZoneInfo.ClearCachedData();
            second = Run(name, set);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = uiCulture;
            Directory.SetCurrentDirectory(folder);
            Environment.SetEnvironmentVariable("TZ", zone);
            TimeZoneInfo.ClearCachedData();
            elsewhere.Delete(recursive: true);
        }

        Assert.NotEmpty(first.Files);
        Assert.Equal(first, second);
        Assert.Equal(Bytes(first), Bytes(second));
    }

    private static Emitted Run(string name, ContractSet set)
    {
        var (emitter, options) = Emitter(name);
        return EmitContext.Run(emitter, set, options, TestContext.Current.CancellationToken);
    }

    // Every vector's contract, as one assembly registers it, with the seam's own contracts.
    private static ContractSet Vectors() =>
        EmitContextTests.Set([
            .. SignatureTexts.Vectors.Select(row => row.Data).Select(vector =>
                ($"Vectors.{vector}", File.ReadAllText(Path.Combine(SignatureTexts.VectorsDirectory, vector, "signature.txt")).TrimEnd('\n'))),
            ("App.IBoardViewModel", EmitContextTests.Board),
            ("App.IClockViewModel", EmitContextTests.Clock),
        ]);

    private static byte[] Bytes(Emitted emitted) =>
        new UTF8Encoding(false).GetBytes(string.Concat(emitted.Files.Select(file => file.Path.Relative + "\0" + file.Text + "\0")));
}

using System.Globalization;
using System.Text;
using AdamE.Oahu.Analyzers.Tests;
using AdamE.Oahu.Build.Emitters.Kotlin;
using AdamE.Oahu.Build.Emitters.Swift;
using AdamE.Oahu.Build.Emitters.TypeScript;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The property an emitter keeps, checked by behaviour: what it plans depends only on its context. Each emitter runs
/// over one set of contracts, then again more than a second later under each of two other cultures, in another time
/// zone and working folder; every run plans the same files, byte for byte, and reports the same diagnostics. A new
/// emitter joins <see cref="Emitters"/> with the options a run gives it.
/// </summary>
/// <remarks>
/// The tests change the process's working folder and time zone, so they run alone, not beside other tests.
/// </remarks>
[Collection(nameof(EmitterDeterminismTests))]
[CollectionDefinition(nameof(EmitterDeterminismTests), DisableParallelization = true)]
public sealed class EmitterDeterminismTests
{
    // Each emitter, by a name, with the options a run gives it.
    public static TheoryData<string> Emitters => new() { "fake swift", "fake kotlin", "kotlin", "swift", "typescript" };

    private static (INativeEmitter Emitter, IReadOnlyDictionary<string, string> Options) Emitter(string name) => name switch
    {
        "fake swift" => (new FakeEmitter("swift"), EmitContextTests.Module),
        "fake kotlin" => (new FakeEmitter("kotlin"), EmitContextTests.Module),
        "kotlin" => (new KotlinEmitter(), Tests.Emitters.Kotlin.KotlinEmitterTests.App),
        "swift" => (new SwiftEmitter(), EmitContextTests.Module),
        "typescript" => (new TypeScriptEmitter(), new Dictionary<string, string>()),
        _ => throw new ArgumentException(name, nameof(name)),
    };

    [Theory]
    [MemberData(nameof(Emitters))]
    public async Task An_emitter_plans_the_same_bytes_under_another_culture_time_zone_folder_and_time(string name)
    {
        var set = Vectors();
        var first = Run(name, set);
        Assert.NotEmpty(first.Files);

        await Task.Delay(TimeSpan.FromSeconds(1.1), TestContext.Current.CancellationToken);

        // sv-SE writes a minus as U+2212 and a decimal comma, so a number formatted with the current culture differs;
        // tr-TR upper-cases i as İ, so a name cased with the current culture differs. Each is checked to do so here,
        // so that other culture data cannot leave the test checking nothing.
        var swedish = CultureInfo.GetCultureInfo("sv-SE");
        var turkish = CultureInfo.GetCultureInfo("tr-TR");
        Assert.NotEqual((-5).ToString(CultureInfo.InvariantCulture), (-5).ToString(swedish));
        Assert.NotEqual(1234.5.ToString(CultureInfo.InvariantCulture), 1234.5.ToString(swedish));
        Assert.NotEqual("i".ToUpperInvariant(), "i".ToUpper(turkish));

        foreach (var culture in new[] { swedish, turkish })
        {
            var again = Elsewhere(name, set, culture);
            Assert.Equal(first, again);
            Assert.Equal(Bytes(first), Bytes(again));
        }
    }

    // The emitter run under the culture, with Arabic for the UI's, in another working folder and in another time zone.
    // .NET reads TZ for the local time zone only on Unix, and Windows has no other way to change it for one process:
    // there the time zone stays, and only the rest changes. On Unix the test checks the local time zone did change.
    private static Emitted Elsewhere(string name, ContractSet set, CultureInfo culture)
    {
        var (before, uiCulture, folder, zone) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture, Directory.GetCurrentDirectory(), Environment.GetEnvironmentVariable("TZ"));
        var local = TimeZoneInfo.Local;
        var elsewhere = Directory.CreateTempSubdirectory("oahu-determinism-");
        try
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ar-SA");
            Directory.SetCurrentDirectory(elsewhere.FullName);
            Environment.SetEnvironmentVariable("TZ", local.BaseUtcOffset == new TimeSpan(5, 45, 0) ? "Pacific/Chatham" : "Asia/Kathmandu");
            TimeZoneInfo.ClearCachedData();
            if (!OperatingSystem.IsWindows())
                Assert.NotEqual(local.BaseUtcOffset, TimeZoneInfo.Local.BaseUtcOffset);
            return Run(name, set);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
            CultureInfo.CurrentUICulture = uiCulture;
            Directory.SetCurrentDirectory(folder);
            Environment.SetEnvironmentVariable("TZ", zone);
            TimeZoneInfo.ClearCachedData();
            elsewhere.Delete(recursive: true);
        }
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

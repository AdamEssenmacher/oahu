using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The tool as it ships, with its own registry, <see cref="NativeEmitters.All"/>, and the Swift emitter in it: a run that
/// gives <c>--swift-out</c> and <c>--swift-module</c> writes, checks and refuses as the pipeline says, with the emitter's
/// real files. The pipeline's own tests run with fake emitters; these hold the registered one to the same steps.
/// </summary>
public sealed class NativeToolSwiftTests : IDisposable
{
    private readonly StampReaderTests _stamps = new();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-swift-tool-");

    public void Dispose()
    {
        _stamps.Dispose();
        _directory.Delete(recursive: true);
    }

    private string Assembly => field ??= _stamps.Build("App.Contracts", [StampReaderTests.Screen]).ImplementationPath;

    private string Out => Path.Combine(_directory.FullName, "Out");

    private (int Exit, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = NativeTool.Run(args, _directory.FullName, output, error, NativeEmitters.All, TestContext.Current.CancellationToken);
        return (exit, output.ToString(), error.ToString());
    }

    private (int Exit, string Output, string Error) Write(params string[] more) =>
        Run(["--assembly", Assembly, "--swift-out", "Out", "--swift-module", "AppScreens", .. more]);

    [Fact]
    public void The_registry_has_the_Swift_emitter_and_no_other()
    {
        Assert.Equal([NativeLanguage.Swift.Name], NativeEmitters.All.Keys);
        Assert.IsType<Build.Emitters.Swift.SwiftEmitter>(NativeEmitters.All[NativeLanguage.Swift.Name]());
    }

    // The contract's value types, its model and its screen provider, in one flat folder with the owned folder's marker
    // and its line-ending file; the provider carries the hash the contract's exporter has.
    [Fact]
    public void A_run_writes_each_type_the_model_and_the_screen_provider()
    {
        var (exit, output, error) = Write();

        Assert.Equal((0, $"swift: 4 written, 0 deleted, 0 unchanged in {Out}\n", ""), (exit, output, error));
        Assert.Equal(
            [".gitattributes", ".oahu-generated", "Mood.swift", "Note.swift", "ScreenViewModel.swift", "ScreenViewModelScreenProvider.swift"],
            Directory.EnumerateFiles(Out).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        var hash = StampReader.Read(Assembly).Contracts.Single().Model.Hash;
        var provider = File.ReadAllText(Path.Combine(Out, "ScreenViewModelScreenProvider.swift"));
        Assert.Contains($"// hash 0x{hash:x16}\n", provider, StringComparison.Ordinal);
        Assert.Contains("@objc(OAHUScreenViewModelScreenProvider)\n", provider, StringComparison.Ordinal);
        Assert.Contains("ScreenViewModelScreen(model: _model)\n", provider, StringComparison.Ordinal);
    }

    // A second run of the same contracts writes nothing and leaves every file as it was; a check of the folder then is
    // exit 0.
    [Fact]
    public void A_second_run_changes_nothing_and_a_check_of_it_passes()
    {
        Write();
        var written = NativePipelineTests.Snapshot(Out);

        var again = Write();
        var check = Write("--check");

        Assert.Equal((0, $"swift: 0 written, 0 deleted, 4 unchanged in {Out}\n", ""), again);
        Assert.Equal(written, NativePipelineTests.Snapshot(Out));
        Assert.Equal(0, check.Exit);
        Assert.Equal("", check.Error);
    }

    // A module the generated code cannot be in is refused by the core's option check, with the Swift emitter's ID, before
    // any folder is touched.
    [Theory]
    [InlineData("SwiftUI", "generated code, or the app's screens in the same module, name the module SwiftUI, so the generated files cannot be in a module of that name")]
    [InlineData("App-Screens", "a Swift module name is an ASCII letter or an underscore and then ASCII letters, digits and underscores, and not a Swift keyword")]
    public void A_module_the_generated_code_cannot_be_in_is_OAHU300_and_writes_nothing(string module, string reason)
    {
        var (exit, output, error) = Run("--assembly", Assembly, "--swift-out", "Out", "--swift-module", module);

        Assert.Equal(2, exit);
        Assert.Equal("", output);
        Assert.Equal($"oahu-native : error OAHU300: [swift] the option module cannot be \"{module}\": {reason}.\n", error);
        Assert.False(Directory.Exists(Out));
    }

    // Kotlin has no emitter in this build: a run that asks for it is OAHU212, and the Swift folder of the same run is not
    // touched either.
    [Fact]
    public void A_run_that_also_asks_for_Kotlin_is_OAHU212_and_writes_no_Swift()
    {
        var (exit, output, error) = Write("--kotlin-out", "Kotlin", "--kotlin-package", "app.screens");

        Assert.Equal(2, exit);
        Assert.Equal("", output);
        Assert.StartsWith("oahu-native : error OAHU212: [kotlin] this build of the tool has no kotlin emitter", error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Out));
    }
}

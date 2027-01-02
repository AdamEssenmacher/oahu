using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The package's build targets in an app's build: generation before the compiler on every build, a build that rewrites
/// nothing when nothing changed, no stale file after a contract's rename, an error that stops the build, no generation in
/// a design-time build, and the check that writes nothing.
/// </summary>
public sealed class GenerationBuildTests : IDisposable
{
    private readonly AppBuild _app = new();

    public void Dispose() => _app.Dispose();

    // Every file of the generated folder, with its last write time.
    private Dictionary<string, DateTime> Written() =>
        Directory.EnumerateFiles(_app.Swift, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.GetLastWriteTimeUtc);

    [Fact]
    public void A_Qt_module_uses_the_referenced_contract_and_keeps_an_unchanged_header()
    {
        using var app = new AppBuild(appItems: """<OahuNativeLanguage Include="qt" Folder="Qt/Generated" Name="App.Counter" />""");
        app.Build().Succeeded();
        var header = Path.Combine(app.Root, "App", "Qt", "Generated", "CounterViewModel.h");
        Assert.Contains("moduleUri = \"App.Counter\"", File.ReadAllText(header), StringComparison.Ordinal);
        var written = File.GetLastWriteTimeUtc(header);
        app.Build().Succeeded();
        Assert.Equal(written, File.GetLastWriteTimeUtc(header));
    }

    [Fact]
    public void A_Vala_namespace_uses_the_referenced_contract_and_preserves_unchanged_output()
    {
        using var app = new AppBuild(appItems: """<OahuNativeLanguage Include="vala" Folder="Gtk/Generated" Name="App.Counter" />""");
        app.Build().Succeeded();
        var model = Path.Combine(app.Root, "App", "Gtk", "Generated", "CounterViewModel.vala");
        Assert.Contains("namespace App.Counter", File.ReadAllText(model), StringComparison.Ordinal);
        var written = File.GetLastWriteTimeUtc(model);
        app.Build().Succeeded();
        Assert.Equal(written, File.GetLastWriteTimeUtc(model));
    }

    [Fact]
    public void A_cold_build_generates_each_contracts_files_and_a_target_ordered_after_OahuGenerateNative_finds_them()
    {
        _app.Build().Succeeded();

        Assert.Equal(["CounterViewModel.swift", "CounterViewModelScreenProvider.swift"], _app.SwiftFiles);
        Assert.True(File.Exists(Path.Combine(_app.Swift, ".oahu-generated")));
        Assert.Equal(["True"], File.ReadAllLines(_app.AfterGeneration));
        Assert.True(File.Exists(_app.Compiled));
    }

    [Fact]
    public void A_build_that_changes_nothing_rewrites_no_file()
    {
        _app.Build().Succeeded();
        var before = Written();
        var arguments = Path.Combine(Path.GetDirectoryName(_app.AfterGeneration)!, "oahu-native.rsp");
        var argumentsWritten = File.GetLastWriteTimeUtc(arguments);

        _app.Build().Succeeded();

        Assert.Equal(before, Written());
        Assert.Equal(argumentsWritten, File.GetLastWriteTimeUtc(arguments));
    }

    [Fact]
    public void A_renamed_contract_leaves_no_file_of_its_old_name()
    {
        _app.Build().Succeeded();

        _app.WriteContract(AppBuild.Counter.Replace("ICounterViewModel", "ITallyViewModel", StringComparison.Ordinal));
        _app.Build().Succeeded();

        Assert.Equal(["TallyViewModel.swift", "TallyViewModelScreenProvider.swift"], _app.SwiftFiles);
        Assert.DoesNotContain("Counter", File.ReadAllText(Path.Combine(_app.Swift, ".oahu-generated")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_generation_error_fails_the_build_before_the_compiler_and_before_any_target_after_generation()
    {
        var run = _app.Build("-p:SwiftModule=SwiftUI");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("oahu-native : error OAHU300: [swift] the option module cannot be \"SwiftUI\"", run.Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_app.Swift));
        Assert.False(File.Exists(_app.AfterGeneration));
        Assert.False(File.Exists(_app.Compiled));
    }

    // As Visual Studio and Rider build a project to read its references and compiler options, on every edit.
    [Fact]
    public void A_design_time_build_generates_nothing()
    {
        _app.Build("-t:Restore").Succeeded();

        _app.MSBuild(
            "-t:Compile", "-p:DesignTimeBuild=true", "-p:BuildingProject=false",
            "-p:SkipCompilerExecution=true", "-p:ProvideCommandLineArgs=true").Succeeded();

        Assert.False(Directory.Exists(_app.Swift));
        Assert.False(File.Exists(_app.AfterGeneration));
    }

    [Fact]
    public void The_check_passes_after_a_build_and_fails_on_a_missing_file_without_writing_it()
    {
        _app.Build().Succeeded();
        _app.MSBuild("-t:OahuCheckNative").Succeeded();
        var provider = Path.Combine(_app.Swift, "CounterViewModelScreenProvider.swift");
        File.Delete(provider);

        var run = _app.MSBuild("-t:OahuCheckNative");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains($"swift: missing {provider}", run.Output, StringComparison.Ordinal);
        Assert.Contains("error OAHU217: The generated native code of App is not current.", run.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(provider));
    }

    [Fact]
    public void A_project_that_names_its_contracts_assembly_reads_that_one_and_no_reference()
    {
        using var app = new AppBuild(appItems: $"""
            <OahuNativeLanguage Include="swift" Folder="Swift/Generated" Name="Screens" />
            <OahuContractAssembly Include="../Contracts/bin/Debug/net{Environment.Version.Major}.0/Contracts.dll" />
            """);

        app.Build().Succeeded();

        Assert.Equal(["CounterViewModel.swift", "CounterViewModelScreenProvider.swift"], app.SwiftFiles);
        var arguments = File.ReadAllLines(Path.Combine(Path.GetDirectoryName(app.AfterGeneration)!, "oahu-native.rsp"));
        Assert.Equal(
            [$"--assembly \"{Path.Combine(app.Root, "Contracts", "bin", "Debug", $"net{Environment.Version.Major}.0", "Contracts.dll")}\""],
            arguments.Where(line => line.StartsWith("--assembly", StringComparison.Ordinal) || line.StartsWith("--reference", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_language_without_a_name_is_an_error_that_names_it()
    {
        using var app = new AppBuild(appItems: """<OahuNativeLanguage Include="swift" Folder="Swift/Generated" />""");

        var run = app.MSBuild("-restore", "-t:_OahuNativeArguments");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("error OAHU216: The OahuNativeLanguage swift needs a Folder and a Name.", run.Output, StringComparison.Ordinal);
    }

    // A web app names typescript with the folder of its TypeScript sources and no Name: the build writes the model, the
    // list of the screens and the folder's marker there, and a check of the folder passes. The runtime's module is
    // @oahu/runtime unless the item says another.
    [Fact]
    public void A_typescript_language_with_a_folder_alone_generates_into_it()
    {
        using var app = new AppBuild(appItems: """<OahuNativeLanguage Include="typescript" Folder="web/src/generated" />""");

        app.Build().Succeeded();

        var folder = Path.Combine(app.Root, "App", "web", "src", "generated");
        Assert.Equal(
            [".gitattributes", ".oahu-generated", "CounterViewModel.ts", "oahu/screens.ts"],
            Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(folder, path).Replace('\\', '/')).Order(StringComparer.Ordinal));
        Assert.Contains("from \"@oahu/runtime\";", File.ReadAllText(Path.Combine(folder, "CounterViewModel.ts")), StringComparison.Ordinal);
        var arguments = File.ReadAllLines(Path.Combine(Path.GetDirectoryName(app.AfterGeneration)!, "oahu-native.rsp"));
        Assert.Equal(["--typescript-out \"web/src/generated\""], arguments.Where(line => line.StartsWith("--typescript", StringComparison.Ordinal)));
        app.MSBuild("-t:OahuCheckNative").Succeeded();
    }

    // The item's Runtime is the module the files import the runtime from. A scoped module starts with an at sign, which
    // the build gives the generator so that it names no response file.
    [Fact]
    public void A_typescript_language_s_runtime_is_the_module_its_files_import()
    {
        using var app = new AppBuild(appItems: """<OahuNativeLanguage Include="typescript" Folder="web/src/generated" Runtime="@example/oahu-runtime" />""");

        app.Build().Succeeded();

        var folder = Path.Combine(app.Root, "App", "web", "src", "generated");
        Assert.Contains("from \"@example/oahu-runtime\";", File.ReadAllText(Path.Combine(folder, "CounterViewModel.ts")), StringComparison.Ordinal);
        Assert.Contains("from \"@example/oahu-runtime\";", File.ReadAllText(Path.Combine(folder, "oahu", "screens.ts")), StringComparison.Ordinal);
        var arguments = File.ReadAllLines(Path.Combine(Path.GetDirectoryName(app.AfterGeneration)!, "oahu-native.rsp"));
        Assert.Equal(
            ["--typescript-out \"web/src/generated\"", "--typescript-runtime=\"@example/oahu-runtime\""],
            arguments.Where(line => line.StartsWith("--typescript", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("""<OahuNativeLanguage Include="typescript" />""", "error OAHU216: The OahuNativeLanguage typescript needs a Folder.")]
    [InlineData(
        """<OahuNativeLanguage Include="typescript" Folder="web/src/generated" Name="Screens" />""",
        "error OAHU216: The OahuNativeLanguage typescript takes no Name, and has \"Screens\"")]
    public void A_typescript_language_without_a_folder_or_with_a_name_is_an_error_that_says_so(string item, string error)
    {
        using var app = new AppBuild(appItems: item);

        var run = app.MSBuild("-restore", "-t:_OahuNativeArguments");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(error, run.Output, StringComparison.Ordinal);
    }

    // As the iOS SDK runs each runtime identifier's build of an app built for several: with _IsMultiRidBuild.
    [Fact]
    public void A_build_that_an_outer_build_runs_for_one_runtime_identifier_generates_nothing_and_compiles()
    {
        _app.Build("-p:_IsMultiRidBuild=true").Succeeded();

        Assert.Empty(_app.SwiftFiles);
        Assert.Equal(["False"], File.ReadAllLines(_app.AfterGeneration));
        Assert.True(File.Exists(_app.Compiled));
    }

    // The outer build of an app built for several runtime identifiers runs the SDK's _RunRidSpecificBuild, which runs a
    // build for each with _IsMultiRidBuild: here a stand-in for it, which writes whether the generated files were there
    // before it ran, and then builds the app twice so, as two identifiers' builds. The generator runs once of the three.
    [Fact]
    public void An_outer_build_for_several_runtime_identifiers_generates_once_before_their_builds()
    {
        File.WriteAllText(Path.Combine(_app.Root, "App", "Directory.Build.targets"), """
            <Project>
              <Target Name="_RunRidSpecificBuild" Condition="'$(RuntimeIdentifiers)' != '' and '$(RuntimeIdentifier)' == ''">
                <WriteLinesToFile File="$(IntermediateOutputPath)rid-builds" Lines="$([System.IO.File]::Exists('Swift/Generated/.oahu-generated'))" Overwrite="true" />
                <MSBuild Projects="$(MSBuildProjectFullPath)" Targets="Build" Properties="_IsMultiRidBuild=true;RuntimeIdentifiers=;StandIn=one;BuildProjectReferences=false" />
                <MSBuild Projects="$(MSBuildProjectFullPath)" Targets="Build" Properties="_IsMultiRidBuild=true;RuntimeIdentifiers=;StandIn=two;BuildProjectReferences=false" />
              </Target>
            </Project>
            """);
        _app.Build("-t:Restore").Succeeded();

        // One identifier the SDK of this app knows, and no app host, which would need its pack: the targets read only
        // whether RuntimeIdentifiers is set and RuntimeIdentifier is not, in an app, which the iOS SDK marks with its
        // _CanOutputAppBundle. At normal verbosity, which shows the generator's summary line, one for each run.
        var run = _app.MSBuild(
            "-t:_RunRidSpecificBuild", "-p:RuntimeIdentifiers=osx-arm64", "-p:_CanOutputAppBundle=true", "-p:UseAppHost=false", "-v:n").Succeeded();

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(run.Output, @"swift: \d+ written, \d+ deleted, \d+ unchanged in "));
        Assert.Equal(["CounterViewModel.swift", "CounterViewModelScreenProvider.swift"], _app.SwiftFiles);
        Assert.Equal(["True"], File.ReadAllLines(Path.Combine(Path.GetDirectoryName(_app.AfterGeneration)!, "rid-builds")));
        Assert.True(File.Exists(_app.Compiled));
    }
}

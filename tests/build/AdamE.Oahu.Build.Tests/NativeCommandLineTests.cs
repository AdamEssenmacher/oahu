using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The command line: its options, the paths it makes absolute against the current folder, its response files, and an
/// error, each one line, for every mistake.
/// </summary>
public sealed class NativeCommandLineTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-command-line-");

    public void Dispose() => _directory.Delete(recursive: true);

    private string Here => _directory.FullName;

    // An absolute path on this system, as a drive's root on Windows makes one.
    private string Other => Path.Combine(Path.GetPathRoot(Here)!, "abs", "Other.dll");

    private PipelineRequest Read(params string[] arguments)
    {
        var (request, errors) = NativeCommandLine.Read(arguments, Here);
        Assert.Empty(errors);
        return Assert.IsType<PipelineRequest>(request);
    }

    private string[] Errors(params string[] arguments)
    {
        var (request, errors) = NativeCommandLine.Read(arguments, Here);
        Assert.Null(request);
        Assert.All(errors, error =>
        {
            Assert.Equal(NativeRules.OptionInvalid, error.Id);
            Assert.Equal(NativeSeverity.Error, error.Severity);
            Assert.Null(error.Assembly);
            Assert.DoesNotContain('\n', error.ToString());
        });
        return [.. errors.Select(error => error.Message)];
    }

    [Fact]
    public void A_full_command_line_is_one_request_with_its_paths_made_absolute_against_the_current_folder()
    {
        var request = Read(
            "--assembly", "bin/App.Contracts.dll", $"--assembly={Other}",
            "--swift-out", "Generated/Swift", "--swift-module", "AppModel",
            "--kotlin-out=../Kotlin", "--kotlin-package=app.model", "--check");

        Assert.Equal([Path.Combine(Here, "bin", "App.Contracts.dll"), Other], request.Assemblies);
        Assert.True(request.Check);
        Assert.Equal(["kotlin", "swift"], request.Languages.Select(language => language.Language));
        Assert.Equal(Path.GetFullPath(Path.Combine(Here, "..", "Kotlin")), request.Languages[0].Folder);
        Assert.Equal(new Dictionary<string, string> { ["package"] = "app.model" }, request.Languages[0].Options);
        Assert.Equal(Path.Combine(Here, "Generated", "Swift"), request.Languages[1].Folder);
        Assert.Equal(new Dictionary<string, string> { ["module"] = "AppModel" }, request.Languages[1].Options);
    }

    // A build gives every assembly its project references as a reference, which may register no contract.
    [Fact]
    public void References_are_read_apart_from_assemblies_with_their_paths_made_absolute_and_one_is_enough()
    {
        var request = Read("--reference", "bin/Lib.dll", $"--reference={Other}", "--swift-out", "Out", "--swift-module", "App");

        Assert.Empty(request.Assemblies);
        Assert.Equal([Path.Combine(Here, "bin", "Lib.dll"), Other], request.References);
    }

    [Fact]
    public void One_language_is_enough_and_check_is_off_unless_given()
    {
        var request = Read("--assembly", "App.dll", "--swift-out", "Out", "--swift-module", "App");

        Assert.False(request.Check);
        Assert.Equal("swift", Assert.Single(request.Languages).Language);
    }

    [Fact]
    public void Previews_are_read_as_paths_made_absolute_and_the_kotlin_previews_folder_goes_with_the_kotlin_output()
    {
        var request = Read(
            "--assembly", "App.dll", "--previews", "obj/previews.json", $"--previews={Other}",
            "--kotlin-out", "Kotlin", "--kotlin-package", "app.model", "--kotlin-previews-out", "Debug/Kotlin",
            "--swift-out", "Swift", "--swift-module", "App");

        Assert.Equal([Path.Combine(Here, "obj", "previews.json"), Other], request.Previews);
        Assert.Equal(Path.Combine(Here, "Debug", "Kotlin"), request.Languages[0].PreviewsFolder);
        Assert.Null(request.Languages[1].PreviewsFolder);
    }

    // A previews folder with no previews is the run that deletes the catalogs of previews that are gone.
    [Fact]
    public void A_kotlin_previews_folder_is_taken_without_previews()
    {
        var request = Read("--assembly", "App.dll", "--kotlin-out", "Kotlin", "--kotlin-package", "app", "--kotlin-previews-out", "Debug");

        Assert.Empty(request.Previews);
        Assert.Equal(Path.Combine(Here, "Debug"), Assert.Single(request.Languages).PreviewsFolder);
    }

    // TypeScript's files have no name of their own, so its folder alone asks for it, and the run gives the emitter no
    // option; the module of the runtime is an option when the run names it, with an equals sign when it is a scoped
    // module, whose at sign would name a response file as an argument of its own.
    [Fact]
    public void TypeScript_is_asked_for_by_its_folder_alone()
    {
        var alone = Assert.Single(Read("--assembly", "App.dll", "--typescript-out", "web/src/generated").Languages);
        var named = Assert.Single(Read("--assembly", "App.dll", "--typescript-out=Out", "--typescript-runtime=@example/runtime").Languages);

        Assert.Equal(("typescript", Path.Combine(Here, "web", "src", "generated")), (alone.Language, alone.Folder));
        Assert.Empty(alone.Options);
        Assert.Null(alone.PreviewsFolder);
        Assert.Equal(("typescript", Path.Combine(Here, "Out")), (named.Language, named.Folder));
        Assert.Equal([new KeyValuePair<string, string>("runtime", "@example/runtime")], named.Options);
    }

    [Fact]
    public void Previews_with_swift_alone_need_no_other_folder()
    {
        var request = Read("--assembly", "App.dll", "--previews", "p.json", "--swift-out", "Swift", "--swift-module", "App");

        Assert.Null(Assert.Single(request.Languages).PreviewsFolder);
    }

    [Theory]
    [InlineData(
        new[] { "--assembly", "A.dll", "--previews", "p.json", "--kotlin-out", "K", "--kotlin-package", "a" },
        "The option --previews is given with --kotlin-out and without --kotlin-previews-out: the Kotlin preview catalogs are written to a folder of their own, meant to be src/debug/kotlin/generated.")]
    [InlineData(
        new[] { "--assembly", "A.dll", "--kotlin-previews-out", "D", "--swift-out", "O", "--swift-module", "M" },
        "The option --kotlin-previews-out is given without --kotlin-out: it is the folder of the Kotlin output's preview catalogs.")]
    [InlineData(new[] { "--assembly", "A.dll", "--swift-out", "O", "--swift-module", "M", "--previews" }, "The option --previews needs a value.")]
    [InlineData(
        new[] { "--assembly", "A.dll", "--kotlin-out", "K", "--kotlin-package", "a", "--kotlin-previews-out", "D", "--kotlin-previews-out", "E" },
        "The option --kotlin-previews-out is given twice.")]
    public void A_preview_option_out_of_place_is_an_error(string[] arguments, string error) =>
        Assert.Equal([error], Errors(arguments));

    [Theory]
    [InlineData(new[] { "--assembly", "A.dll", "--swift-out", "O", "--swift-module", "M", "--verbose" }, "The option --verbose is not one the tool takes, which takes --assembly, --check, --kotlin-out, --kotlin-package, --kotlin-previews-out, --previews, --qt-module, --qt-out, --reference, --swift-module, --swift-out, --typescript-out, --typescript-runtime, --vala-namespace, --vala-out.")]
    [InlineData(new[] { "--assembly", "A.dll", "--swift-out", "O", "--swift-module" }, "The option --swift-module needs a value.")]
    [InlineData(new[] { "--assembly", "B.dll", "--assembly", "--swift-out", "O", "--swift-module", "M" }, "The option --assembly needs a value.")]
    [InlineData(new[] { "--assembly=", "--assembly", "A.dll", "--swift-out", "O", "--swift-module", "M" }, "The option --assembly needs a value.")]
    [InlineData(new[] { "--assembly", "A.dll", "--swift-out", "O" }, "The option --swift-out is given without --swift-module: the swift output needs both.")]
    [InlineData(new[] { "--assembly", "A.dll", "--kotlin-package", "a.b" }, "The option --kotlin-package is given without --kotlin-out: the kotlin output needs both.")]
    [InlineData(new[] { "--assembly", "A.dll", "--typescript-runtime=@oahu/runtime" }, "The option --typescript-runtime is given without --typescript-out: it names what the typescript output in that folder imports.")]
    [InlineData(new[] { "--assembly", "A.dll", "--typescript-out", "O", "--typescript-runtime" }, "The option --typescript-runtime needs a value.")]
    [InlineData(new[] { "--assembly", "A.dll", "--swift-out", "O", "--swift-module", "M", "--swift-out", "P" }, "The option --swift-out is given twice.")]
    [InlineData(new[] { "--assembly", "A.dll", "--swift-out", "O", "--swift-module", "M", "--check", "--check" }, "The option --check is given twice.")]
    [InlineData(new[] { "--assembly", "A.dll", "--swift-out", "O", "--swift-module", "M", "--check=yes" }, "The option --check takes no value.")]
    [InlineData(new[] { "--assembly", "A.dll", "B.dll", "--swift-out", "O", "--swift-module", "M" }, "The argument \"B.dll\" is no option, nor an option's value. Usage: " + NativeCommandLine.Usage)]
    [InlineData(new[] { "--assembly", "A.dll" }, "No language is asked for: give --kotlin-out with --kotlin-package or --qt-out with --qt-module or --swift-out with --swift-module or --typescript-out or --vala-out with --vala-namespace. Usage: " + NativeCommandLine.Usage)]
    [InlineData(new[] { "--swift-out", "O", "--swift-module", "M" }, "No --assembly or --reference is given: a run reads at least one assembly. Usage: " + NativeCommandLine.Usage)]
    public void Each_mistake_is_one_error_that_names_it(string[] arguments, string error)
    {
        Assert.Equal([error], Errors(arguments));
    }

    // An unknown option takes what follows it as its value; the language it may have meant to name is then half given.
    [Fact]
    public void A_misspelt_option_is_one_error_and_its_value_no_second()
    {
        Assert.Equal(
            [
                "The option --Swift-Module is not one the tool takes, which takes --assembly, --check, --kotlin-out, --kotlin-package, --kotlin-previews-out, --previews, --qt-module, --qt-out, --reference, --swift-module, --swift-out, --typescript-out, --typescript-runtime, --vala-namespace, --vala-out.",
                "The option --swift-out is given without --swift-module: the swift output needs both.",
            ],
            Errors("--assembly", "A.dll", "--swift-out", "O", "--Swift-Module", "M"));
    }

    [Fact]
    public void Every_mistake_is_reported_in_the_order_of_the_arguments_and_then_of_the_rules()
    {
        Assert.Equal(
            [
                "The option --what is not one the tool takes, which takes --assembly, --check, --kotlin-out, --kotlin-package, --kotlin-previews-out, --previews, --qt-module, --qt-out, --reference, --swift-module, --swift-out, --typescript-out, --typescript-runtime, --vala-namespace, --vala-out.",
                "The option --swift-module needs a value.",
                "No --assembly or --reference is given: a run reads at least one assembly. Usage: " + NativeCommandLine.Usage,
            ],
            Errors("--what", "--swift-out", "O", "--swift-module"));
    }

    [Fact]
    public void No_arguments_at_all_say_what_is_missing()
    {
        Assert.Equal(
            [
                "No --assembly or --reference is given: a run reads at least one assembly. Usage: " + NativeCommandLine.Usage,
                "No language is asked for: give --kotlin-out with --kotlin-package or --qt-out with --qt-module or --swift-out with --swift-module or --typescript-out or --vala-out with --vala-namespace. Usage: " + NativeCommandLine.Usage,
            ],
            Errors());
    }

    [Fact]
    public void A_value_with_a_line_break_is_written_on_one_line()
    {
        var (_, errors) = NativeCommandLine.Read(["--assembly", "A.dll", "--swift-out", "O", "--swift-module", "M", "stray\nvalue"], Here);

        Assert.Equal("oahu-native : error OAHU205: The argument \"stray\\nvalue\" is no option, nor an option's value. Usage: " + NativeCommandLine.Usage, Assert.Single(errors).ToString());
    }

    [Fact]
    public void A_response_file_s_arguments_stand_in_its_place_with_comments_quotes_and_nested_files()
    {
        File.WriteAllText(Path.Combine(Here, "inner.rsp"), "--swift-module App\n");
        File.WriteAllText(Path.Combine(Here, "outer.rsp"),
            "﻿# the contracts\r\n--assembly \"bin/My App.dll\"\r\n  # indented comment\r\n--swift-out=\"Generated Swift\" @inner.rsp\r\n\r\n");

        var request = Read("@outer.rsp", "--check");

        Assert.Equal([Path.Combine(Here, "bin", "My App.dll")], request.Assemblies);
        Assert.Equal(Path.Combine(Here, "Generated Swift"), Assert.Single(request.Languages).Folder);
        Assert.Equal("App", request.Languages[0].Options["module"]);
        Assert.True(request.Check);
    }

    [Fact]
    public void An_empty_quoted_argument_is_an_argument()
    {
        File.WriteAllText(Path.Combine(Here, "empty.rsp"), "--assembly A.dll --swift-out O --swift-module \"\"");

        Assert.Equal(["The option --swift-module needs a value."], Errors("@empty.rsp"));
    }

    [Fact]
    public void A_response_file_that_cannot_be_read_is_an_error()
    {
        var missing = Path.Combine(Here, "missing.rsp");

        var error = Assert.Single(Errors("@missing.rsp", "--assembly", "A.dll", "--swift-out", "O", "--swift-module", "M"));

        Assert.StartsWith($"The response file {missing} cannot be read: ", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_response_file_that_names_itself_through_another_is_an_error()
    {
        File.WriteAllText(Path.Combine(Here, "a.rsp"), "--assembly A.dll @b.rsp");
        File.WriteAllText(Path.Combine(Here, "b.rsp"), "--swift-out O --swift-module M @a.rsp");

        Assert.Equal(
            [$"The response file {Path.Combine(Here, "a.rsp")} names itself, through {Path.Combine(Here, "a.rsp")}, then {Path.Combine(Here, "b.rsp")}."],
            Errors("@a.rsp"));
    }

    // A file is known by its resolved path, compared ordinally: where letter case is told apart, Args.rsp is another
    // file than args.rsp, and may be named from it (review raf:2d3d787272).
    [Fact]
    public void Where_letter_case_is_told_apart_a_file_may_name_another_of_its_name_in_other_case()
    {
        Assert.SkipWhen(IgnoresCase(), "This file system ignores letter case.");
        File.WriteAllText(Path.Combine(Here, "args.rsp"), "--assembly A.dll @Args.rsp");
        File.WriteAllText(Path.Combine(Here, "Args.rsp"), "--swift-out O --swift-module M");

        Assert.Equal("swift", Assert.Single(Read("@args.rsp").Languages).Language);
    }

    // Where letter case is ignored, a file that names itself in other letter case is read once more under that spelling,
    // and is then seen as itself, as it names that spelling again.
    [Fact]
    public void Where_letter_case_is_ignored_a_file_naming_itself_in_other_case_is_caught_one_file_later()
    {
        Assert.SkipWhen(!IgnoresCase(), "This file system tells letter case apart.");
        File.WriteAllText(Path.Combine(Here, "loop.rsp"), "--assembly A.dll @LOOP.rsp");

        Assert.Equal(
            [$"The response file {Path.Combine(Here, "LOOP.rsp")} names itself, through {Path.Combine(Here, "loop.rsp")}, then {Path.Combine(Here, "LOOP.rsp")}."],
            Errors("@loop.rsp", "--swift-out", "O", "--swift-module", "M"));
    }

    // Files named one inside another, each a different file, are read to the depth limit and no deeper.
    [Fact]
    public void Response_files_are_read_thirty_two_deep_and_no_deeper()
    {
        const string Last = "--assembly A.dll --swift-out O --swift-module M";
        for (var at = 0; at < NativeCommandLine.MostDepth; at++)
            File.WriteAllText(Path.Combine(Here, $"{at}.rsp"), $"@{at + 1}.rsp");
        File.WriteAllText(Path.Combine(Here, $"{NativeCommandLine.MostDepth}.rsp"), Last);

        Assert.Equal(
            [$"The response file {Path.Combine(Here, "32.rsp")} is named inside 32 others, from {Path.Combine(Here, "0.rsp")}, the most the tool reads."],
            Errors("@0.rsp"));

        File.WriteAllText(Path.Combine(Here, $"{NativeCommandLine.MostDepth - 1}.rsp"), Last);
        Assert.Single(Read("@0.rsp").Languages);
    }

    // A file that names itself through a link to it is seen as itself, as both resolve to one path.
    [Fact]
    public void A_response_file_that_names_itself_through_a_link_is_an_error()
    {
        File.WriteAllText(Path.Combine(Here, "real.rsp"), "--assembly A.dll @link.rsp");
        try
        {
            File.CreateSymbolicLink(Path.Combine(Here, "link.rsp"), Path.Combine(Here, "real.rsp"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This system does not let the test make a symbolic link.");
        }

        Assert.Equal(
            [$"The response file {Path.Combine(Here, "link.rsp")} names itself, through {Path.Combine(Here, "real.rsp")}."],
            Errors("@real.rsp", "--swift-out", "O", "--swift-module", "M"));
    }

    // Whether this file system ignores letter case, by a file made and looked for in other letter case.
    private bool IgnoresCase()
    {
        var probe = Path.Combine(Here, "case-probe");
        File.WriteAllText(probe, "");
        try
        {
            return File.Exists(Path.Combine(Here, "CASE-PROBE"));
        }
        finally
        {
            File.Delete(probe);
        }
    }

    [Fact]
    public void One_response_file_named_twice_side_by_side_is_read_twice()
    {
        File.WriteAllText(Path.Combine(Here, "assembly.rsp"), "--assembly A.dll");

        var request = Read("@assembly.rsp", "@assembly.rsp", "--swift-out", "O", "--swift-module", "M");

        Assert.Equal(2, request.Assemblies.Length);
    }

    [Fact]
    public void A_quote_left_open_is_an_error_naming_its_line()
    {
        File.WriteAllText(Path.Combine(Here, "open.rsp"), "--assembly A.dll\n--swift-out \"Generated\n--swift-module M");

        Assert.Equal([$"The response file {Path.Combine(Here, "open.rsp")} leaves a double quote open on line 2."], Errors("@open.rsp"));
    }

    [Fact]
    public void A_bare_at_sign_is_an_error()
    {
        Assert.Equal(["The response file \"\" is not a path."], Errors("@", "--assembly", "A.dll", "--swift-out", "O", "--swift-module", "M"));
    }
}

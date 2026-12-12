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
            "--assembly", "bin/App.Contracts.dll", "--assembly=/abs/Other.dll",
            "--swift-out", "Generated/Swift", "--swift-module", "AppModel",
            "--kotlin-out=../Kotlin", "--kotlin-package=app.model", "--check");

        Assert.Equal([Path.Combine(Here, "bin", "App.Contracts.dll"), Path.GetFullPath("/abs/Other.dll")], request.Assemblies);
        Assert.True(request.Check);
        Assert.Equal(["kotlin", "swift"], request.Languages.Select(language => language.Language));
        Assert.Equal(Path.GetFullPath(Path.Combine(Here, "..", "Kotlin")), request.Languages[0].Folder);
        Assert.Equal(new Dictionary<string, string> { ["package"] = "app.model" }, request.Languages[0].Options);
        Assert.Equal(Path.Combine(Here, "Generated", "Swift"), request.Languages[1].Folder);
        Assert.Equal(new Dictionary<string, string> { ["module"] = "AppModel" }, request.Languages[1].Options);
    }

    [Fact]
    public void One_language_is_enough_and_check_is_off_unless_given()
    {
        var request = Read("--assembly", "App.dll", "--swift-out", "Out", "--swift-module", "App");

        Assert.False(request.Check);
        Assert.Equal("swift", Assert.Single(request.Languages).Language);
    }

    [Theory]
    [InlineData(new[] { "--assembly", "A.dll", "--swift-out", "O", "--swift-module", "M", "--verbose" }, "The option --verbose is not one the tool takes, which takes --assembly, --check, --kotlin-out, --kotlin-package, --swift-module, --swift-out.")]
    [InlineData(new[] { "--assembly", "A.dll", "--swift-out", "O", "--swift-module" }, "The option --swift-module needs a value.")]
    [InlineData(new[] { "--assembly", "B.dll", "--assembly", "--swift-out", "O", "--swift-module", "M" }, "The option --assembly needs a value.")]
    [InlineData(new[] { "--assembly=", "--assembly", "A.dll", "--swift-out", "O", "--swift-module", "M" }, "The option --assembly needs a value.")]
    [InlineData(new[] { "--assembly", "A.dll", "--swift-out", "O" }, "The option --swift-out is given without --swift-module: the swift output needs both.")]
    [InlineData(new[] { "--assembly", "A.dll", "--kotlin-package", "a.b" }, "The option --kotlin-package is given without --kotlin-out: the kotlin output needs both.")]
    [InlineData(new[] { "--assembly", "A.dll", "--swift-out", "O", "--swift-module", "M", "--swift-out", "P" }, "The option --swift-out is given twice.")]
    [InlineData(new[] { "--assembly", "A.dll", "--swift-out", "O", "--swift-module", "M", "--check", "--check" }, "The option --check is given twice.")]
    [InlineData(new[] { "--assembly", "A.dll", "--swift-out", "O", "--swift-module", "M", "--check=yes" }, "The option --check takes no value.")]
    [InlineData(new[] { "--assembly", "A.dll", "B.dll", "--swift-out", "O", "--swift-module", "M" }, "The argument \"B.dll\" is no option, nor an option's value. Usage: " + NativeCommandLine.Usage)]
    [InlineData(new[] { "--assembly", "A.dll" }, "No language is asked for: give --kotlin-out with --kotlin-package or --swift-out with --swift-module. Usage: " + NativeCommandLine.Usage)]
    [InlineData(new[] { "--swift-out", "O", "--swift-module", "M" }, "No --assembly is given: a run reads at least one assembly. Usage: " + NativeCommandLine.Usage)]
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
                "The option --Swift-Module is not one the tool takes, which takes --assembly, --check, --kotlin-out, --kotlin-package, --swift-module, --swift-out.",
                "The option --swift-out is given without --swift-module: the swift output needs both.",
            ],
            Errors("--assembly", "A.dll", "--swift-out", "O", "--Swift-Module", "M"));
    }

    [Fact]
    public void Every_mistake_is_reported_in_the_order_of_the_arguments_and_then_of_the_rules()
    {
        Assert.Equal(
            [
                "The option --what is not one the tool takes, which takes --assembly, --check, --kotlin-out, --kotlin-package, --swift-module, --swift-out.",
                "The option --swift-module needs a value.",
                "No --assembly is given: a run reads at least one assembly. Usage: " + NativeCommandLine.Usage,
            ],
            Errors("--what", "--swift-out", "O", "--swift-module"));
    }

    [Fact]
    public void No_arguments_at_all_say_what_is_missing()
    {
        Assert.Equal(
            [
                "No --assembly is given: a run reads at least one assembly. Usage: " + NativeCommandLine.Usage,
                "No language is asked for: give --kotlin-out with --kotlin-package or --swift-out with --swift-module. Usage: " + NativeCommandLine.Usage,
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

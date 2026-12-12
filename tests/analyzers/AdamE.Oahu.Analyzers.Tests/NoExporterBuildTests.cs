using System.Diagnostics;
using System.Text.RegularExpressions;
using AdamE.Oahu.Analyzers.Generation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// What a command-line build prints for an app whose contract has a problem, or that another source generator changes.
/// Each test is a real <c>dotnet build</c> of a project written to a temporary folder, with this repository's analyzer
/// and generator as the project's analyzers, and for some the package's props: the compiler decides what a build
/// prints, and the generator driver the other tests use does not show it.
/// </summary>
/// <remarks>
/// The compiler stops at an error in a declaration before it prints what analyzers found. An app that holds its
/// exporter in a field has one when the contract has a problem, because the exporter does not exist. The generator's
/// error is printed all the same, and it is what gives the reason in that build's log.
/// </remarks>
public sealed partial class NoExporterBuildTests(NoExporterBuildTests.Builds builds) : IClassFixture<NoExporterBuildTests.Builds>
{
    // The contract is the contracts page's own: the one its example of the error is for. Every build here is of it.
    private static readonly string Page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Docs", "contracts.md"));
    private static readonly string Contract = Fenced("csharp", "public interface IScreen");

    // The app holds its exporter in a field: the ordinary way, and a declaration that names the missing type.
    private const string HeldInAField = """
        namespace App;

        public sealed class Shell
        {
            private readonly ScreenExporter _exporter;

            public Shell(IScreen screen) => _exporter = new ScreenExporter(screen);

            public object Exporter => _exporter;
        }
        """;

    // The app names its exporter inside a method only, so no declaration has an error.
    private const string NamedInAMethodOnly = """
        namespace App;

        public static class Shell
        {
            public static object Export(IScreen screen) => new ScreenExporter(screen);
        }
        """;

    private const string Quoted = "Problem: OAHU012 on method App.IScreen.Count() at ";

    // A contract with no problem whose value's type another source generator writes, which Oahu's generator does not
    // see, and an app that names the exporter in a declaration, as the type of a property.
    private const string UsesAnotherGeneratorsType = """
        using AdamE.Oahu;

        namespace App;

        [OahuContract]
        public interface IScreen
        {
            IOahuState<Detail> Value { get; }
        }
        """;

    private const string Detail = "namespace App;\npublic sealed record Detail(int N);";

    // The page's contract with its problem fixed, and a class of the app's that takes its exporter's name.
    private static readonly string Fixed = Contract.Replace("int Count();", "void Count();", StringComparison.Ordinal);

    private const string TakesTheName = "\npublic sealed class ScreenExporter { }\n";

    private const string DeclaresTheExporter = """
        namespace App;

        public sealed class Shell
        {
            public ScreenExporter? Exporter { get; }
        }
        """;

    [Fact]
    public async Task With_the_exporter_in_a_field_the_build_prints_the_generators_error_and_not_the_analyzers()
    {
        var build = await builds.Of("field");

        Assert.NotEqual(0, build.ExitCode);
        Assert.Equal(["CS0246", NoExporter.Id], build.Errors.Select(error => error.Id).Distinct().Order());
        AssertGivesTheReason(build);
    }

    [Fact]
    public async Task With_analyzers_off_the_build_prints_the_generators_error_all_the_same()
    {
        var build = await builds.Of("analyzers off");

        Assert.NotEqual(0, build.ExitCode);
        Assert.Equal(["CS0246", NoExporter.Id], build.Errors.Select(error => error.Id).Distinct().Order());
        AssertGivesTheReason(build);
    }

    [Fact]
    public async Task With_the_rule_turned_off_the_build_prints_the_generators_error_which_still_quotes_the_rule()
    {
        var build = await builds.Of("rule off");

        Assert.NotEqual(0, build.ExitCode);
        Assert.Equal(["CS0246", NoExporter.Id], build.Errors.Select(error => error.Id).Distinct().Order());
        AssertGivesTheReason(build);
    }

    // The price of the generator's error: where the analyzer's error is printed too, the problem is printed twice,
    // once where it is and once on the contract.
    [Fact]
    public async Task With_the_exporter_named_in_a_method_only_the_build_prints_the_analyzers_error_as_well()
    {
        var build = await builds.Of("method only");

        Assert.NotEqual(0, build.ExitCode);
        Assert.Equal(["CS0246", "OAHU012", NoExporter.Id], build.Errors.Select(error => error.Id).Distinct().Order());
        AssertGivesTheReason(build);
        var analyzers = Assert.Single(build.Errors, error => error.Id == "OAHU012");
        Assert.Equal((8, 9), (analyzers.Line, analyzers.Column));
    }

    // The error is in the contract's syntax tree, so a pragma reaches it as it reaches any error. Nothing then says why.
    [Fact]
    public async Task A_pragma_around_the_contract_turns_the_generators_error_off()
    {
        var build = await builds.Of("pragma");

        Assert.NotEqual(0, build.ExitCode);
        Assert.Equal(["CS0246"], build.Errors.Select(error => error.Id).Distinct());
    }

    [Fact]
    public async Task With_the_problem_fixed_the_same_app_builds()
    {
        var build = await builds.Of("fixed");

        Assert.True(build.ExitCode == 0, build.Output);
        Assert.Empty(build.Errors);
    }

    // The page shows the error as a build prints it, with each path cut to the file's name. So the page cannot say
    // one thing and the generator another.
    [Fact]
    public async Task The_contracts_page_shows_the_error_as_the_build_prints_it_for_the_pages_contract()
    {
        Assert.Contains("int Count();", Contract);
        var build = await builds.Of("field");
        var error = Assert.Single(build.Errors, error => error.Id == NoExporter.Id);
        var folder = Path.GetDirectoryName(error.File) + Path.DirectorySeparatorChar;

        Assert.Equal(
            Fenced("text", $"error {NoExporter.Id}:"),
            $"{error.File}({error.Line},{error.Column}): error {error.Id}: {error.Message}".Replace(folder, "", StringComparison.Ordinal));
    }

    // The one fenced block of the page in that language that has the text, without its fence.
    private static string Fenced(string language, string having)
    {
        var blocks = FencedBlock().Matches(Page)
            .Where(block => block.Groups["language"].Value == language && block.Groups["body"].Value.Contains(having, StringComparison.Ordinal))
            .Select(block => block.Groups["body"].Value.ReplaceLineEndings("\n").TrimEnd('\n'))
            .ToArray();
        return Assert.Single(blocks);
    }

    [GeneratedRegex(@"^```(?<language>\w+)\r?\n(?<body>.*?)^```\r?$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex FencedBlock();

    // The compiler finds the other generator's type, so none of its errors gives the cause, and it stops before it
    // prints the analyzer's: the generator's error is what the log has, and it names the type.
    [Fact]
    public async Task With_a_type_another_generator_writes_the_build_prints_the_generators_error_which_names_it()
    {
        var build = await builds.Of("other generator");

        Assert.NotEqual(0, build.ExitCode);
        Assert.Equal(["CS0246", NoExporter.Id], build.Errors.Select(error => error.Id).Distinct().Order());
        Assert.All(build.Errors.Where(other => other.Id == "CS0246"), missing => Assert.Contains("'ScreenExporter'", missing.Message));
        var error = Assert.Single(build.Errors, error => error.Id == NoExporter.Id);
        Assert.Equal(
            "No exporter is generated for contract App.IScreen, so the type ScreenExporter does not exist, and that is the " +
            "cause of each compiler error that names it, such as CS0246." + OtherGeneratorTests.Unfound,
            error.Message);
    }

    // The generator's error is on the contract's name, and its text has the problem's rule, what it is on, its file and
    // line, and the builder's message: a reader of the log needs no editor and no second build.
    private static void AssertGivesTheReason(Build build)
    {
        var error = Assert.Single(build.Errors, error => error.Id == NoExporter.Id);
        Assert.Equal("Contract.cs", Path.GetFileName(error.File));
        Assert.Equal((6, 18), (error.Line, error.Column));
        Assert.StartsWith(
            "No exporter is generated for contract App.IScreen, so the type ScreenExporter does not exist, and that is the " +
            "cause of each compiler error that names it, such as CS0246. The contract has 1 problem. " + Quoted,
            error.Message);
        var place = error.Message[error.Message.IndexOf(Quoted, StringComparison.Ordinal)..][Quoted.Length..];
        Assert.Matches(@"^.*Contract\.cs\(8,9\): Method Count returns int\. ", place);
        Assert.All(build.Errors.Where(other => other.Id == "CS0246"), missing => Assert.Contains("'ScreenExporter'", missing.Message));
    }

    // A class of the app's that takes the exporter's name: no exporter is written, so the app's code names that class,
    // and no declaration has an error. The build prints the analyzer's error, the generator's, which quotes it, and the
    // compiler's at the call that no constructor of that class takes.
    [Fact]
    public async Task With_the_exporters_name_taken_the_build_prints_OAHU053_and_the_generators_error_that_quotes_it()
    {
        var build = await builds.Of("name taken");

        Assert.NotEqual(0, build.ExitCode);
        Assert.Equal(["CS1729", "OAHU053", NoExporter.Id], build.Errors.Select(error => error.Id).Distinct().Order());
        var error = Assert.Single(build.Errors, error => error.Id == NoExporter.Id);
        Assert.Equal((6, 18), (error.Line, error.Column));
        Assert.StartsWith(
            "No exporter is generated for contract App.IScreen, and its name, ScreenExporter, is the project's class App.ScreenExporter: " +
            "code that names the exporter names that instead, and that is the cause of each compiler error there. The contract has 1 " +
            "problem. Problem: OAHU053 on interface App.IScreen at ",
            error.Message);
        var analyzers = Assert.Single(build.Errors, error => error.Id == "OAHU053");
        Assert.Equal(("Contract.cs", 6, 18), (Path.GetFileName(analyzers.File), analyzers.Line, analyzers.Column));
        Assert.EndsWith(analyzers.Message, error.Message, StringComparison.Ordinal);
    }

    // A class another generator writes in its ordinary output is one Oahu's generator does not see: the exporter is
    // written beside it, and the compiler's CS0101 is in a generated file. That is an error in a declaration, so the
    // build stops before it prints the analyzer's OAHU053, which an editor shows.
    [Fact]
    public async Task With_the_exporters_name_taken_by_another_generator_the_build_prints_the_compilers_error_alone()
    {
        var build = await builds.Of("name taken by another generator");

        Assert.NotEqual(0, build.ExitCode);
        Assert.Equal(["CS0101"], build.Errors.Select(error => error.Id).Distinct());
    }

    // Another generator whose ordinary output Oahu's generator does not see, but which changes nothing of the contract:
    // with the package's props, the generator's record of its inputs and the analyzer's view of the build agree, so
    // the exporter is written and the build prints nothing of Oahu's.
    [Fact]
    public async Task With_another_generators_unrelated_type_the_build_succeeds_and_prints_nothing_of_oahus()
    {
        var build = await builds.Of("unrelated generator");

        Assert.True(build.ExitCode == 0, build.Output);
        Assert.True(build.Errors.Count == 0, build.Output);
        Assert.DoesNotContain("OAHU", build.Output, StringComparison.Ordinal);
    }

    // Another generator gives a class of the contract's a base, so a field's type binds to the base's record of the same
    // name. The exporter, written for the record Oahu's generator read, still compiles through an implicit conversion:
    // the build prints OAHU047 once, on the stream, with the type of that name on each side.
    [Fact]
    public async Task With_another_generators_base_that_rebinds_a_field_the_build_prints_OAHU047_with_both_types()
    {
        var build = await builds.Of("rebinding generator");

        Assert.True(build.ExitCode != 0, build.Output);
        Assert.True(build.Errors.Count == 1, build.Output);
        var error = build.Errors[0];
        Assert.Equal(("OAHU047", "Contract.cs", 8, 29), (error.Id, Path.GetFileName(error.File), error.Line, error.Column));
        Assert.Equal(Rebinding, error.Message);
        Assert.True(Builds.Printed(build.Output, "OAHU047") == 1, build.Output);
    }

    // The same build in a project that references the analyzer without the package's props: nothing marks the
    // project's files, so the generator records each file it reads, and the error is the project's, with no location.
    [Fact]
    public async Task Without_the_props_the_rebinding_is_the_projects_error()
    {
        var build = await builds.Of("rebinding generator without the props");

        Assert.True(build.ExitCode != 0, build.Output);
        Assert.True(build.Errors.Count == 1, build.Output);
        var error = build.Errors[0];
        Assert.Equal(("OAHU047", "CSC", 0, 0), (error.Id, error.File, error.Line, error.Column));
        Assert.Equal(Rebinding, error.Message);
        Assert.True(Builds.Printed(build.Output, "OAHU047") == 1, build.Output);
    }

    // The errors a build printed before its summary, which repeats them, each line counted: a diagnostic reported twice
    // is two lines there.
    [Fact]
    public void The_count_of_an_error_is_of_the_lines_the_build_printed_before_its_summary()
    {
        const string twice = "Contract.cs(8,29): error OAHU047: Exporter. [App.csproj]\nContract.cs(8,29): error OAHU047: Exporter. [App.csproj]\n" +
            "\nBuild FAILED.\n\nContract.cs(8,29): error OAHU047: Exporter. [App.csproj]\n";
        Assert.Equal(2, Builds.Printed(twice, "OAHU047"));
        Assert.Equal(1, Builds.Printed("CSC : error OAHU047: Exporter. [App.csproj]\n\nBuild FAILED.\n\nCSC : error OAHU047: Exporter. [App.csproj]\n", "OAHU047"));
    }

    // The app names the type the unrelated generator writes, so the build fails if the generator writes nothing.
    private const string UsesTheUnrelatedType = "\npublic static class Probe\n{\n    public static Type Generated => typeof(Unrelated);\n}\n";

    private const string Rebinding =
        "Exporter ScreenExporter and the built contract have different wire signatures. The first difference is " +
        "'type Detail = record {X: int}' in the exporter and 'type Detail = record {X: int, Y: int}' in the built contract. " +
        "Detail is App.Detail in the exporter and App.Parent.Detail in the built contract. Regenerate after a source edit. " +
        "If another generator changes the contract, move its declaration to project source or post-initialization output.";

    // A contract whose stream holds a record nested in a partial class, and a record of the same name that a base class
    // of that class would give it instead, which converts to the first.
    private const string NestedInAPartialClass = """
        using AdamE.Oahu;

        namespace App;

        [OahuContract]
        public interface IScreen
        {
            IOahuState<Outer.Shape> Value { get; }
        }

        public sealed record Detail(int X);

        public partial class Outer
        {
            public sealed record Shape(Detail Item);
        }

        public class Parent
        {
            public sealed record Detail(int X, int Y)
            {
                public static implicit operator global::App.Detail(Detail detail) => new(detail.X);
            }
        }
        """;

    /// <summary>One error line of a build's output.</summary>
    public sealed record Error(string File, int Line, int Column, string Id, string Message);

    /// <summary>A build's exit code, what it printed, and the errors among it, each once.</summary>
    public sealed record Build(int ExitCode, string Output, IReadOnlyList<Error> Errors);

    /// <summary>The builds, each started when the first test asks, all at once, and each run once.</summary>
    public sealed partial class Builds : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-no-exporter-R&D'-");
        private readonly Lazy<Dictionary<string, Task<Build>>> _builds;

        public Builds() => _builds = new(() =>
        {
            var rebinding = OtherGenerator("Base", "namespace App;\npublic partial class Outer : Parent { }");
            return new()
            {
                ["field"] = Run("field", Contract, HeldInAField),
                ["analyzers off"] = Run("analyzers-off", Contract, HeldInAField, "-p:RunAnalyzers=false"),
                ["rule off"] = Run("rule-off", Contract, HeldInAField, "-p:NoWarn=OAHU012"),
                ["method only"] = Run("method-only", Contract, NamedInAMethodOnly),
                ["pragma"] = Run(
                    "pragma",
                    Contract.Replace("[OahuContract]", $"#pragma warning disable {NoExporter.Id}\n[OahuContract]", StringComparison.Ordinal),
                    HeldInAField),
                ["fixed"] = Run("fixed", Fixed, HeldInAField),
                ["other generator"] = Run("other-generator", UsesAnotherGeneratorsType, DeclaresTheExporter, OtherGenerator("Detail", Detail), []),
                ["name taken"] = Run("name-taken", Fixed, HeldInAField + TakesTheName),
                ["name taken by another generator"] = Run(
                    "name-taken-by-another-generator", Fixed, HeldInAField, OtherGenerator("Taker", "namespace App;\n" + TakesTheName), []),
                ["unrelated generator"] = Run(
                    "unrelated-generator", Fixed, HeldInAField + UsesTheUnrelatedType,
                    OtherGenerator("Unrelated", "namespace App;\npublic sealed record Unrelated(int N);"), [],
                    props: true),
                ["rebinding generator"] = Run("rebinding-generator", NestedInAPartialClass, NamedInAMethodOnly, rebinding, [], props: true),
                ["rebinding generator without the props"] = Run("rebinding-generator-without-props", NestedInAPartialClass, NamedInAMethodOnly, rebinding, []),
            };
        });

        public Task<Build> Of(string name) => _builds.Value[name];

        public void Dispose()
        {
            try
            {
                _directory.Delete(recursive: true);
            }
            catch (IOException)
            {
                // A build that was still ending holds a file. The folder is the system's temporary one.
            }
        }

        private Task<Build> Run(string name, string contract, string app, params string[] properties) =>
            Run(name, contract, app, null, properties);

        // Another package's generator, which writes the source given in its ordinary output, built for the compiler to
        // load.
        private string OtherGenerator(string name, string written)
        {
            var source = $$"""
                using Microsoft.CodeAnalysis;

                [Generator]
                public sealed class {{name}}Writer : IIncrementalGenerator
                {
                    public void Initialize(IncrementalGeneratorInitializationContext context) =>
                        context.RegisterSourceOutput(context.CompilationProvider, static (output, _) =>
                            output.AddSource("{{name}}.g.cs", {{SymbolDisplay.FormatLiteral(written, quote: true)}}));
                }
                """;
            var generator = CSharpCompilation.Create(
                name + "Writer",
                [CSharpSyntaxTree.ParseText(source)],
                [
                    .. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "refs"), "*.dll").Select(path => MetadataReference.CreateFromFile(path)),
                    MetadataReference.CreateFromFile(typeof(IIncrementalGenerator).Assembly.Location),
                ],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var path = Path.Combine(_directory.FullName, name + "Writer.dll");
            var emitted = generator.Emit(path);
            Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
            return path;
        }

        // With props, the project imports the package's props, as a package reference does: they mark the project's own
        // files and turn on the check of the contracts the generator found.
        private async Task<Build> Run(string name, string contract, string app, string? generator, string[] properties, bool props = false)
        {
            var project = _directory.CreateSubdirectory(name);
            await File.WriteAllTextAsync(Path.Combine(project.FullName, "App.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  {(props ? $"<Import Project=\"{Escaped(Path.Combine(AppContext.BaseDirectory, "Props", "AdamE.Oahu.props"))}\" />" : "")}
                  <PropertyGroup>
                    <TargetFramework>net{Environment.Version.Major}.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <ImplicitUsings>enable</ImplicitUsings>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="{Escaped(typeof(OahuContractAttribute).Assembly.Location)}" />
                    <Analyzer Include="{Escaped(typeof(ExporterGenerator).Assembly.Location)}" />
                    {(generator is null ? "" : $"<Analyzer Include=\"{Escaped(generator)}\" />")}
                  </ItemGroup>
                </Project>
                """);
            await File.WriteAllTextAsync(Path.Combine(project.FullName, "Contract.cs"), contract);
            await File.WriteAllTextAsync(Path.Combine(project.FullName, "Shell.cs"), app);

            // No compiler server and no build nodes are left running, and none that is running is used: each build
            // loads the analyzer this test run built.
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = project.FullName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            string[] arguments =
            [
                "build", "App.csproj", "-nologo", "-v:q", "-clp:NoSummary", "--disable-build-servers",
                "-p:UseSharedCompilation=false", "-nodeReuse:false", .. properties,
            ];
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);

            // The build is the temporary project's own: nothing of the build that started these tests is passed on.
            foreach (var variable in start.Environment.Keys.Where(key =>
                key.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase) || key.StartsWith("DOTNET_CLI_", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                start.Environment.Remove(variable);
            }

            start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
            start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            start.Environment["DOTNET_NOLOGO"] = "1";

            using var build = Process.Start(start)!;
            var output = build.StandardOutput.ReadToEndAsync();
            var errors = build.StandardError.ReadToEndAsync();
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            try
            {
                await build.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                build.Kill(entireProcessTree: true);
                throw new TimeoutException($"The build of {name} did not end in five minutes.");
            }

            var printed = await output + await errors;
            return new Build(
                build.ExitCode,
                printed,
                [
                    .. ErrorLine().Matches(printed).Select(match => new Error(
                        match.Groups["file"].Value.Trim(),
                        match.Groups["line"].Success ? int.Parse(match.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture) : 0,
                        match.Groups["column"].Success ? int.Parse(match.Groups["column"].Value, System.Globalization.CultureInfo.InvariantCulture) : 0,
                        match.Groups["id"].Value,
                        match.Groups["message"].Value.Trim())).Distinct(),
                ]);
        }

        // A path as a project file's attribute holds it: escaped for MSBuild, which reads %, $, @, ', ;, * and ? in it as
        // its own syntax, then for XML.
        private static string Escaped(string path) =>
            System.Security.SecurityElement.Escape(path.Replace("%", "%25", StringComparison.Ordinal)
                .Replace("$", "%24", StringComparison.Ordinal).Replace("@", "%40", StringComparison.Ordinal)
                .Replace("'", "%27", StringComparison.Ordinal).Replace(";", "%3B", StringComparison.Ordinal)
                .Replace("*", "%2A", StringComparison.Ordinal).Replace("?", "%3F", StringComparison.Ordinal));

        // How many lines of the build's output before its summary, which repeats them, are errors with the ID.
        internal static int Printed(string output, string id)
        {
            var summary = output.IndexOf("Build FAILED.", StringComparison.Ordinal);
            return ErrorLine().Matches(summary < 0 ? output : output[..summary]).Count(match => match.Groups["id"].Value == id);
        }

        // "path(line,column): error ID: message [project]", as the compiler and MSBuild print an error, or "origin : error
        // ID: message [project]" for an error with no location, such as "CSC", "MSBUILD" or the project's path.
        [GeneratedRegex(@"^(?:(?<file>.+?)\((?<line>\d+),(?<column>\d+)\)|(?<file>.+?) ): error (?<id>\w+): (?<message>.*?)( \[[^\]]*\])?\r?$", RegexOptions.Multiline)]
        private static partial Regex ErrorLine();
    }
}

using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace AdamE.Oahu.Cli.Tests;

/// <summary>One run of the tool: its exit code and the JSON document it printed.</summary>
internal sealed record Run(int ExitCode, JsonElement Json)
{
    /// <summary>The IDs of the diagnostics, in order.</summary>
    public string[] Codes => [.. Json.GetProperty("diagnostics").EnumerateArray().Select(d => d.GetProperty("code").GetString()!)];

    /// <summary>The first diagnostic's message.</summary>
    public string Message => Json.GetProperty("diagnostics")[0].GetProperty("message").GetString()!;

    /// <summary>The result of <c>init</c>.</summary>
    public JsonElement Init => Json.GetProperty("data").GetProperty("init");
}

/// <summary>
/// A throwaway folder with an app in it, and the tool run there. The folder's name has a space. The stand-in apps
/// target plain .NET and state their platform themselves, so MSBuild evaluates them on a machine without the iOS or
/// Android workload, and each run turns workload resolution off so that a machine with one evaluates them the same.
/// </summary>
internal sealed class Workspace : IDisposable
{
    /// <summary>The tool's own version, as it reports it.</summary>
    public static readonly string Version = Program.Version;

    /// <summary>Environment variables for the tool's process, beside the one that turns workload resolution off.</summary>
    public Dictionary<string, string> Environment { get; } = [];

    /// <summary>The folder. A test names the app to the tool by a path in it, so the tool's paths start with it too.</summary>
    public string Root { get; } = Directory.CreateTempSubdirectory("oahu cli ").FullName;

    public void Dispose() => Directory.Delete(Root, recursive: true);

    /// <summary>The absolute path of a file in the folder.</summary>
    public string At(string relative) => Path.GetFullPath(Path.Combine(Root, relative));

    /// <summary>Writes a file in the folder and returns its path.</summary>
    public string Write(string relative, string content)
    {
        var path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>Reads a file in the folder.</summary>
    public string Read(string relative) => File.ReadAllText(At(relative));

    /// <summary>Writes an app's project file, with properties beside the ones every stand-in has.</summary>
    public string App(string relative, string platform, string minimum, string properties = "", string items = "") => Write(relative, $"""
        <Project Sdk="Microsoft.NET.Sdk">
            <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <TargetPlatformIdentifier>{platform}</TargetPlatformIdentifier>
                <OutputType>Exe</OutputType>
                <SupportedOSPlatformVersion>{minimum}</SupportedOSPlatformVersion>
                {properties}
            </PropertyGroup>
            {items}
        </Project>

        """);

    /// <summary>Writes an iOS app named Shop.iOS that supports iOS 17.</summary>
    public string Ios(string properties = "", string items = "") => App("Shop.iOS/Shop.iOS.csproj", "iOS", "17.0", properties, items);

    /// <summary>Writes an Android app named Shop.Android that supports API 28, with an application ID.</summary>
    public string Android(string properties = "<ApplicationId>com.example.shop</ApplicationId>", string items = "") =>
        App("Shop.Android/Shop.Android.csproj", "Android", "28", properties, items);

    /// <summary>Writes a class library, as a contracts, shared or preview project.</summary>
    public string Library(string name) => Write($"{name}/{name}.csproj", """
        <Project Sdk="Microsoft.NET.Sdk">
            <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
            </PropertyGroup>
        </Project>

        """);

    /// <summary>Every file in the folder with its bytes, by path from the folder.</summary>
    public Dictionary<string, string> Snapshot() => Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
        .ToDictionary(file => Path.GetRelativePath(Root, file).Replace('\\', '/'), file => Convert.ToBase64String(File.ReadAllBytes(file)));

    /// <summary>The files a run of <c>init</c> lists, as <c>create</c> or <c>update</c> and the path from the folder, in order.</summary>
    public string[] Changes(Run run) =>
    [
        .. run.Init.GetProperty("changes").EnumerateArray().Select(change =>
            change.GetProperty("change").GetString() + " " + Path.GetRelativePath(Root, change.GetProperty("path").GetString()!).Replace('\\', '/')),
    ];

    /// <summary>The items of one type that MSBuild evaluates for a project under one target framework, in Debug.</summary>
    public string[] Items(string project, string framework, string type)
    {
        var output = Start("msbuild", project, "-nologo", "-tl:off", "-p:TargetFramework=" + framework, "-getItem:" + type).Output;
        using var json = JsonDocument.Parse(output);
        return [.. json.RootElement.GetProperty("Items").GetProperty(type).EnumerateArray().Select(item => item.GetProperty("Identity").GetString()!)];
    }

    /// <summary>The arguments of <c>init</c> for the iOS app named Shop.iOS.</summary>
    public string[] InitIos(params string[] more) => ["init", "--platform", "ios", "--project", At("Shop.iOS"), .. more];

    /// <summary>The arguments of <c>init</c> for the Android app named Shop.Android.</summary>
    public string[] InitAndroid(params string[] more) => ["init", "--platform", "android", "--project", At("Shop.Android"), .. more];

    /// <summary>Runs the tool in the folder as a person does, without <c>--json</c>, and returns what it printed.</summary>
    public (string Output, string Error) Text(int exitCode, params string[] arguments)
    {
        var (code, output, error) = Start([Path.Combine(AppContext.BaseDirectory, "AdamE.Oahu.Cli.dll"), .. arguments], "");
        Assert.True(exitCode == code, $"Exit code {code}, expected {exitCode}.\n{output}\n{error}");
        return (output, error);
    }

    /// <summary>Runs the tool in the folder with <c>--json</c>, and checks its exit code.</summary>
    public Run Tool(int exitCode, params string[] arguments) => ToolIn("", exitCode, arguments);

    /// <summary>Runs the tool in a folder of the folder with <c>--json</c>, and checks its exit code.</summary>
    public Run ToolIn(string folder, int exitCode, params string[] arguments)
    {
        var (code, output, error) = Start([Path.Combine(AppContext.BaseDirectory, "AdamE.Oahu.Cli.dll"), .. arguments, "--json"], folder);
        Assert.True(exitCode == code, $"Exit code {code}, expected {exitCode}.\n{output}\n{error}");
        using var json = JsonDocument.Parse(output);
        return new(code, json.RootElement.Clone());
    }

    private (int ExitCode, string Output, string Error) Start(params string[] arguments) => Start(arguments, "");

    // Runs dotnet in a folder of the folder, with workload resolution off.
    private (int ExitCode, string Output, string Error) Start(string[] arguments, string folder)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = At(folder),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["MSBuildEnableWorkloadResolver"] = "false";
        foreach (var (name, value) in Environment)
            start.Environment[name] = value;
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.Result);
    }
}

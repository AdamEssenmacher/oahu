using System.Text.Json;

namespace AdamE.Oahu.Cli;

internal sealed record Reference(string Path, bool Preview, bool ReferenceOutputAssembly);
internal sealed record Module(string Path, string Name, string Generated, string? Previews);

internal sealed record Host(string Project, string Framework, string Platform, string Configuration,
    string? RuntimeIdentifier, string Sdk, string? MinimumOS, string? TargetVersion, string? OahuVersion,
    string? Generator, string? RuntimeFolder, string? RuntimeVersion, string[] RestoreInputs,
    bool Enabled, bool PreviewsEnabled, Reference[] References, Module[] Modules,
    string[] PackageReferences, string? AndroidSdk, string? JavaSdk, string? RecommendedXcode, string Assets, string Work)
{
    public string DirectoryName => Path.GetDirectoryName(Project)!;
    public string CaptureFolder => Path.Combine(Work, "previews");
    public string NativeOutput => Path.Combine(Work, Platform == "ios" ? "swift/xcodebuild.log" : "gradle/module.aar");
}

internal sealed record Evidence(string Restore, string[] Packages, string[] Captures, bool NativeOutputExists)
{
    public static Evidence Read(Host host)
    {
        var packages = new List<string>();
        var state = "missing";
        if (File.Exists(host.Assets))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(host.Assets));
                var root = document.RootElement;
                var targets = root.GetProperty("targets").EnumerateObject()
                    .Where(t => t.Name.Split('/')[0].Equals(host.Framework, StringComparison.OrdinalIgnoreCase));
                var target = targets.FirstOrDefault(t => !t.Name.Contains('/'));
                if (target.Value.ValueKind == JsonValueKind.Undefined)
                    target = targets.FirstOrDefault();
                if (target.Value.ValueKind == JsonValueKind.Object)
                {
                    foreach (var item in target.Value.EnumerateObject())
                        if (item.Name.StartsWith("AdamE.Oahu", StringComparison.OrdinalIgnoreCase) &&
                            item.Value.GetProperty("type").GetString() == "package")
                            packages.Add(item.Name);
                }
                state = target.Value.ValueKind != JsonValueKind.Object ||
                    host.RestoreInputs.Any(path => File.GetLastWriteTimeUtc(path) > File.GetLastWriteTimeUtc(host.Assets))
                    ? "stale" : "present";
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or
                                              KeyNotFoundException or InvalidOperationException)
            {
                state = "unreadable";
            }
        }
        var captures = Directory.Exists(host.CaptureFolder)
            ? Directory.GetFiles(host.CaptureFolder, "*.json").Order(StringComparer.Ordinal).ToArray() : [];
        return new(state, packages.ToArray(), captures, File.Exists(host.NativeOutput));
    }
}

internal static class Inspection
{
    public static void Run(Options options, Report report)
    {
        var results = new List<object>();
        report.Data["targets"] = results;
        foreach (var host in Select(options, report))
        {
            var evidence = Evidence.Read(host);
            results.Add(new { host, evidence });
            report.Lines.Add($"{host.Project} ({host.Framework}, {host.Configuration}, {host.RuntimeIdentifier ?? "default RID"})");
            report.Lines.Add($"  Restore: {evidence.Restore}  {host.Assets}");
            report.Lines.Add($"  OAHU: {host.OahuVersion ?? "(no version property)"}  SDK: {host.Sdk}");
            if (host.RuntimeFolder is not null)
                report.Lines.Add($"  Native runtime: {host.RuntimeFolder}");
            foreach (var package in evidence.Packages)
                report.Lines.Add($"  Resolved: {package}");
            foreach (var reference in host.References)
                report.Lines.Add($"  {(reference.Preview ? "Preview" : "Reference")}: {reference.Path}");
            foreach (var module in host.Modules)
            {
                report.Lines.Add($"  Module: {module.Name}  {module.Path}");
                report.Lines.Add($"  Generated: {module.Generated} (enabled: {host.Enabled})");
                if (module.Previews is not null)
                    report.Lines.Add($"  Preview sources: {module.Previews}");
            }
            report.Lines.Add($"  Preview captures: {evidence.Captures.Length}  {host.CaptureFolder}");
            report.Lines.Add($"  Native build output: {(evidence.NativeOutputExists ? "present" : "missing")}  {host.NativeOutput}");
            if (evidence.Restore != "present")
                report.Warn("OAHUCLI005", $"Restore evidence is {evidence.Restore}.", host.Project, host.Framework,
                    $"dotnet restore {Quote(host.Project)}");
        }
    }

    public static string Quote(string path) => OperatingSystem.IsWindows()
        ? "'" + path.Replace("'", "''") + "'" : "'" + path.Replace("'", "'\\''") + "'";

    public static List<Host> Select(Options options, Report report)
    {
        var projects = Projects.Find(report.Project!);
        var hosts = new List<Host>();
        foreach (var file in projects.Files)
        {
            try
            {
                var outer = Evaluate(file, options.Configuration, null);
                var tfms = outer.GetProperty("Properties").GetProperty("TargetFrameworks").GetString()!;
                if (tfms.Length == 0)
                    Add(file, outer);
                else
                    foreach (var tfm in tfms.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        if (options.Framework is null || tfm.Equals(options.Framework, StringComparison.OrdinalIgnoreCase))
                            Add(file, Evaluate(file, options.Configuration, tfm));
            }
            catch (Exception e) when (e is InvalidDataException or JsonException or IOException)
            {
                if (projects.FromSolution && options.Platforms.Length > 0)
                    report.Warn("OAHUCLI002", e.Message, file);
                else
                    report.Error("OAHUCLI002", e.Message, file);
            }
        }
        if (options.Platforms.Length > 1 && !report.Failed)
            foreach (var platform in options.Platforms)
                if (!hosts.Any(h => h.Platform == platform))
                    throw new Usage($"No matching OAHU host for '{platform}'.");
        if (hosts.Count == 0 && !report.Failed)
            throw new Usage("No matching OAHU host. Select its .csproj with --project and check --platform and --framework.");
        return hosts;

        void Add(string file, JsonElement evaluation)
        {
            var host = ReadHost(file, options.Configuration, evaluation, projects.FromSolution);
            if (host is not null && (options.Platforms.Length == 0 || options.Platforms.Contains(host.Platform)) &&
                (options.Framework is null || host.Framework.Equals(options.Framework, StringComparison.OrdinalIgnoreCase)))
                hosts.Add(host);
        }
    }

    private static JsonElement Evaluate(string project, string configuration, string? framework)
    {
        const string properties = "TargetFramework,TargetFrameworks,TargetPlatformIdentifier,NETCoreSdkVersion," +
            "RuntimeIdentifier,IntermediateOutputPath,ProjectAssetsFile,OahuVersion,OahuNativeToolPath,OahuSwift," +
            "OahuAndroidMavenRepository,OahuAndroidVersion,OahuSwiftRuntimeFolder,DirectoryBuildPropsPath,DirectoryPackagesPropsPath," +
            "OahuSwiftModule,OahuSwiftGeneratedFolder,OahuKotlin,OahuKotlinGeneratedFolder,OahuKotlinPreviewsFolder," +
            "OahuPreviews,SupportedOSPlatformVersion,TargetPlatformVersion,AndroidSdkDirectory,JavaSdkDirectory,RecommendedXcodeVersion";
        List<string> args = ["msbuild", project, "-nologo", "-tl:off", "-p:Configuration=" + configuration,
            "-getProperty:" + properties, "-getItem:ProjectReference,PackageReference,OahuSwiftPackage,OahuGradleModule"];
        if (framework is not null)
            args.Add("-p:TargetFramework=" + framework);
        var result = Tools.Run(Path.GetDirectoryName(project)!, 120, "dotnet", args.ToArray());
        if (result.ExitCode != 0)
            throw new InvalidDataException($"MSBuild evaluation failed. {result.Text}");
        var start = result.Output.IndexOf('{');
        var end = result.Output.LastIndexOf('}');
        if (start < 0 || end < start)
            throw new InvalidDataException($"MSBuild returned no project information. {result.Text}");
        using var json = JsonDocument.Parse(result.Output[start..(end + 1)]);
        return json.RootElement.Clone();
    }

    private static Host? ReadHost(string project, string configuration, JsonElement evaluation, bool fromSolution)
    {
        var folder = Path.GetDirectoryName(project)!;
        var props = evaluation.GetProperty("Properties");
        string? Prop(string name) => props.GetProperty(name).GetString() is { Length: > 0 } value ? value : null;
        bool Enabled(string name) => !string.Equals(Prop(name), "false", StringComparison.OrdinalIgnoreCase);
        string Full(string path) => Path.GetFullPath(path.Replace('\\', '/'), folder);
        JsonElement.ArrayEnumerator Items(string name) => evaluation.GetProperty("Items").GetProperty(name).EnumerateArray();
        static string Value(JsonElement item, string key) => item.TryGetProperty(key, out var v) ? v.GetString()! : "";

        var platform = Prop("TargetPlatformIdentifier")?.ToLowerInvariant();
        if (platform is not ("ios" or "android"))
            return null;
        bool ios = platform == "ios";
        var packages = Items("PackageReference").Select(i => Value(i, "Identity")).ToArray();
        var modules = Items(ios ? "OahuSwiftPackage" : "OahuGradleModule").Select(item =>
        {
            var path = Path.TrimEndingDirectorySeparator(Value(item, "FullPath"));
            if (ios)
            {
                var name = Prop("OahuSwiftModule") ?? Path.GetFileName(path);
                return new Module(path, name, Full(Prop("OahuSwiftGeneratedFolder") ?? Path.Combine(path, "Sources", name, "Generated")), null);
            }
            return new Module(path, Value(item, "Package"),
                Full(Prop("OahuKotlinGeneratedFolder") ?? Path.Combine(path, "src/main/kotlin/generated")),
                Full(Prop("OahuKotlinPreviewsFolder") ?? Path.Combine(path, "src/debug/kotlin/generated")));
        }).ToArray();
        if (fromSolution && modules.Length == 0 && !packages.Contains("AdamE.Oahu.Build", StringComparer.OrdinalIgnoreCase))
            return null;
        var references = Items("ProjectReference").Select(i => new Reference(Value(i, "FullPath"),
            Value(i, "OahuPreview").Equals("true", StringComparison.OrdinalIgnoreCase),
            !Value(i, "ReferenceOutputAssembly").Equals("false", StringComparison.OrdinalIgnoreCase))).ToArray();
        var runtime = Prop(ios ? "OahuSwiftRuntimeFolder" : "OahuAndroidMavenRepository");
        var inputs = new[] { project, Prop("DirectoryBuildPropsPath"), Prop("DirectoryPackagesPropsPath") }
            .OfType<string>().Select(Full).ToArray();
        return new(project, Prop("TargetFramework")!, platform, configuration, Prop("RuntimeIdentifier"),
            Prop("NETCoreSdkVersion") ?? "", Prop("SupportedOSPlatformVersion"), Prop("TargetPlatformVersion"),
            Prop("OahuVersion"), Prop("OahuNativeToolPath"), runtime is null ? null : Full(runtime),
            ios ? null : Prop("OahuAndroidVersion"), inputs, Enabled(ios ? "OahuSwift" : "OahuKotlin"),
            Enabled("OahuPreviews"), references, modules, packages, Prop("AndroidSdkDirectory"), Prop("JavaSdkDirectory"), Prop("RecommendedXcodeVersion"),
            Full(Prop("ProjectAssetsFile") ?? "obj/project.assets.json"), Full(Path.Combine(Prop("IntermediateOutputPath") ?? "obj", "oahu")));
    }
}

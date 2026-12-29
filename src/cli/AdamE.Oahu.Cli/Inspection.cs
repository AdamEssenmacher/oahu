using System.Text.Json;

namespace AdamE.Oahu.Cli;

internal sealed record Reference(string Path, bool Preview, bool ReferenceOutputAssembly);
internal sealed record Module(string Path, string Name, string Generated, string? Previews);

internal sealed record Host(string Project, string Framework, string Platform, string Configuration,
    string? RuntimeIdentifier, string Sdk, string? MinimumOS, string? TargetVersion, string? OahuVersion,
    string? Generator, string? RuntimeFolder, string? RuntimeVersion, string[] RestoreInputs,
    bool Enabled, bool PreviewsEnabled, Reference[] References, Module[] Modules,
    string[] PackageReferences, string? AndroidSdk, string? JavaSdk, string? RecommendedXcode, string Assets, string Work, Dictionary<string, string> RequestedPackages,
    string[] IgnoredBindings)
{
    public string DirectoryName => Path.GetDirectoryName(Project)!;
    public string CaptureFolder => Path.Combine(Work, "previews");
    public string NativeOutput => Path.Combine(Work, Platform == "ios" ? "swift/xcodebuild.log" : "gradle/module.aar");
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
            if (evidence.Native is { } native)
            {
                report.Lines.Add($"  Gradle dependencies: {native.State}  {native.Path}");
                foreach (var item in native.Dependencies)
                    report.Lines.Add($"    {item.Key} {item.Value}");
                if (native.State is not ("present" or "missing"))
                    report.Warn("OAHUCLI030", $"Gradle evidence is {native.State}.", native.Path, host.Framework);
            }
            if (evidence.Restore != "present")
                report.Warn("OAHUCLI005", $"Restore evidence is {evidence.Restore}. {evidence.Reason}", host.Project, host.Framework,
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
                var outer = Evaluate(file, options.Configuration, null, options.Command == "init");
                var tfms = outer.GetProperty("Properties").GetProperty("TargetFrameworks").GetString()!;
                if (tfms.Length == 0)
                    Add(file, outer);
                else
                    foreach (var tfm in tfms.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        if (options.Framework is null || tfm.Equals(options.Framework, StringComparison.OrdinalIgnoreCase))
                            Add(file, Evaluate(file, options.Configuration, tfm, options.Command == "init"));
            }
            catch (Exception e) when (e is InvalidDataException or JsonException or IOException)
            {
                if (projects.FromSolution && options.Platforms.Length > 0 && options.Command != "init")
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
            throw new Usage("No matching host. Select its .csproj with --project and check --platform and --framework.");
        return hosts;

        void Add(string file, JsonElement evaluation)
        {
            var host = ReadHost(file, options.Configuration, evaluation, projects.FromSolution && options.Command != "init");
            var properties = evaluation.GetProperty("Properties");
            // The Android SDK changes OutputType to Library even for executable apps.
            if (options.Command == "init" && properties.GetProperty("OutputType").GetString() is not ("Exe" or "WinExe") &&
                !string.Equals(properties.GetProperty("AndroidApplication").GetString(), "true", StringComparison.OrdinalIgnoreCase))
                return;
            if (host is not null && (options.Platforms.Length == 0 || options.Platforms.Contains(host.Platform)) &&
                (options.Framework is null || host.Framework.Equals(options.Framework, StringComparison.OrdinalIgnoreCase)))
                hosts.Add(host);
        }
    }

    internal static JsonElement Evaluate(string project, string configuration, string? framework, bool planning = false)
    {
        const string properties = "TargetFramework,TargetFrameworks,TargetPlatformIdentifier,NETCoreSdkVersion," +
            "OutputType,AndroidApplication,ManagePackageVersionsCentrally,RuntimeIdentifier,IntermediateOutputPath,ProjectAssetsFile,OahuVersion,OahuNativeToolPath,OahuSwift," +
            "OahuAndroidMavenRepository,OahuAndroidVersion,OahuSwiftRuntimeFolder,DirectoryBuildPropsPath,DirectoryPackagesPropsPath," +
            "OahuSwiftModule,OahuSwiftGeneratedFolder,OahuKotlin,OahuKotlinGeneratedFolder,OahuKotlinPreviewsFolder," +
            "OahuPreviews,SupportedOSPlatformVersion,TargetPlatformVersion,AndroidSdkDirectory,JavaSdkDirectory,RecommendedXcodeVersion";
        List<string> args = ["msbuild", project, "-nologo", "-tl:off", "-p:Configuration=" + configuration,
            "-getProperty:" + properties, "-getItem:ProjectReference,PackageReference,PackageVersion,OahuSwiftPackage,OahuGradleModule,OahuIgnoreAndroidDependencyVersion"];
        if (planning)
            args.Add("-p:OahuInitPlanning=true");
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
        var central = Items("PackageVersion").ToLookup(i => Value(i, "Identity"), i => Value(i, "Version"), StringComparer.OrdinalIgnoreCase);
        var requested = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Items("PackageReference"))
        {
            if (Value(item, "IsImplicitlyDefined").Equals("true", StringComparison.OrdinalIgnoreCase))
                continue;
            var id = Value(item, "Identity");
            requested[id] = new[] { Value(item, "VersionOverride"), Value(item, "Version"), central[id].FirstOrDefault() }
                .FirstOrDefault(s => !string.IsNullOrEmpty(s)) ?? "";
        }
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
            Full(Prop("ProjectAssetsFile") ?? "obj/project.assets.json"), Full(Path.Combine(Prop("IntermediateOutputPath") ?? "obj", "oahu")), requested,
            Items("OahuIgnoreAndroidDependencyVersion").Select(i => Value(i, "Identity")).ToArray());
    }
}

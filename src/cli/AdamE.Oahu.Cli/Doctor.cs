namespace AdamE.Oahu.Cli;

internal sealed record Check(string Area, string Name, string Status, string Detail);

internal sealed class Health(string platform, Host? host, Report report)
{
    public List<Check> Checks { get; } = [];
    public string DirectoryName => host?.DirectoryName ?? Environment.CurrentDirectory;
    public string Platform => platform;
    public Host? Host => host;

    public void Verify(string area, string name, bool passed, string detail, string code,
        string? fix = null, bool optional = false)
    {
        var status = passed ? "ok" : optional ? "warning" : "error";
        Checks.Add(new(area, name, status, detail));
        if (passed)
            report.Lines.Add($"  {area} / {name}: {detail}");
        else
        {
            string docs = $"https://github.com/AdamEssenmacher/oahu/blob/main/docs/getting-started-{platform}.md";
            if (optional)
                report.Warn(code, $"{area} / {name}: {detail}", host?.Project, host?.Framework, fix, docs);
            else
                report.Error(code, $"{area} / {name}: {detail}", host?.Project, host?.Framework, fix, docs);
        }
    }

    public string Status(string area)
    {
        if (Checks.Any(c => c.Status == "error" && (c.Area == area || c.Area == "build")))
            return "blocked";
        if (Checks.Any(c => c.Area == area && c.Status == "warning"))
            return "warning";
        if (!Checks.Any(c => c.Area == area))
            return "unknown";
        return Checks.Any(c => c.Area == "build" && c.Status == "warning") ? "warning" : "ok";
    }
}

internal static class Doctor
{
    public static void Run(Options options, Report report)
    {
        var results = new List<object>();
        report.Data["targets"] = results;
        var selected = options.Platforms.SingleOrDefault();
        if (options.Project is null && selected is not null && options.Framework is null &&
            !Directory.EnumerateFiles(".").Any(p => Path.GetExtension(p).ToLowerInvariant() is ".csproj" or ".sln" or ".slnx"))
        {
            report.Project = null;
            Diagnose(selected, null);
            return;
        }
        foreach (var host in Inspection.Select(options, report))
            Diagnose(host.Platform, host);

        void Diagnose(string platform, Host? host)
        {
            var health = new Health(platform, host, report);
            report.Lines.Add($"{platform}  {host?.Project ?? "environment only"}");
            var sdk = host?.Sdk ?? Tools.Run(health.DirectoryName, 20, "dotnet", "--version").Text;
            bool supported = Version.TryParse(sdk.Split('-')[0], out var version) && version >= new Version(11, 0, 101);
            health.Verify("build", ".NET SDK", supported, supported ? sdk : $"Expected 11.0.101 or newer, found {sdk}.", "OAHUCLI003");

            var list = Tools.Run(health.DirectoryName, 30, "dotnet", "workload", "list");
            var ids = list.Output.Split('\n').Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault());
            bool installed = ids.Any(id => id == platform || id == "maui-" + platform || id == "maui");
            health.Verify("build", "workload", installed, installed ? platform :
                list.ExitCode == 0 ? $"No {platform} workload found." : list.Text,
                "OAHUCLI003", $"dotnet workload install {platform}");

            if (host is not null)
                ProjectChecks(health, host);
            if (platform == "android")
                Android.Check(health);
            if (platform == "ios")
                Apple.Check(health);
            results.Add(new
            {
                platform,
                project = host?.Project,
                framework = host?.Framework,
                build = health.Status("build"),
                run = health.Status("run"),
                preview = health.Status("preview"),
                health.Checks
            });
            report.Lines.Add($"  Build: {health.Status("build")}  Run: {health.Status("run")}  Preview: {health.Status("preview")}");
        }
    }

    private static void ProjectChecks(Health health, Host host)
    {
        var restore = Guidance.Restore(host);
        var target = VersionReport.Read(host);
        var evidence = target.Evidence;
        health.Verify("build", "restore", evidence.Restore == "present", $"{evidence.Restore} {evidence.Reason}".TrimEnd(), "OAHUCLI005", restore, optional: true);
        foreach (var reference in host.References)
        {
            bool found = File.Exists(reference.Path);
            health.Verify("build", "project reference", found, found ? reference.Path : $"Missing project {reference.Path}.",
                "OAHUCLI004");
            if (reference.Preview && reference.ReferenceOutputAssembly)
                health.Verify("build", "preview reference", false,
                    $"Set ReferenceOutputAssembly=\"false\" on {reference.Path}.", "OAHUCLI004");
        }

        foreach (var package in new[] { "AdamE.Oahu.Build", host.Platform == "ios" ? "AdamE.Oahu.iOS" : "AdamE.Oahu.Android" })
        {
            bool resolved = evidence.Packages.Any(p => p.StartsWith(package + "/", StringComparison.OrdinalIgnoreCase));
            bool referenced = host.PackageReferences.Contains(package, StringComparer.OrdinalIgnoreCase);
            health.Verify("build", "package", resolved || (referenced && evidence.Restore != "present"),
                resolved ? package : referenced ? $"Restore {package}." : $"Reference {package} in the host.", "OAHUCLI006",
                referenced ? restore : null);
        }
        if (evidence.Restore == "present")
        {
            health.Verify("build", "generator", File.Exists(host.Generator), host.Generator ?? "The build package was not imported.",
                "OAHUCLI006", restore);
            if (host.Enabled && host.Modules.Length > 0)
            {
                var folder = host.RuntimeFolder;
                bool present = target.Runtime.Available;
                health.Verify("build", "native runtime", present,
                    present ? folder! : $"Check the native runtime package and path {folder ?? "(unset)"}.", "OAHUCLI006", restore);
            }
            bool consistent = VersionChecks.Consistent(host, evidence);
            health.Verify("build", "package versions", consistent,
                $"Expected {host.OahuVersion ?? "consistent versions"}, resolved {string.Join(", ", evidence.Packages)}",
                "OAHUCLI007", Guidance.ForHost("versions", host) + " --check", optional: true);
            if (host.Enabled && evidence.Native is { } native)
            {
                if (native.State is not ("missing" or "present"))
                    health.Verify("build", "Gradle evidence", false, native.State, "OAHUCLI030", Guidance.Build(host), optional: true);
                foreach (var issue in VersionChecks.AndroidIssues(host, evidence, target.Runtime))
                    health.Verify("build", "Gradle dependencies", false, issue.Message, issue.Code, issue.Fix, optional: true);
            }
        }
        var item = host.Platform == "ios" ? "OahuSwiftPackage" : "OahuGradleModule";
        var adoption = Guidance.Adoption(host);
        string detail = host.Modules.Length == 1 ? host.Modules[0].Path : $"Expected one {item}, found {host.Modules.Length}.";
        if (adoption is not null && adoption.Contains("--version", StringComparison.Ordinal))
            detail += " Set OAHU_VERSION to the exact runtime version before reviewing setup.";
        health.Verify("build", item, host.Modules.Length == 1, detail, "OAHUCLI004", adoption);
        health.Verify("build", "native generation", host.Enabled, host.Enabled ? "enabled" : "disabled in this project",
            "OAHUCLI004", optional: true);
        bool fixtures = host.PreviewsEnabled && host.References.Any(r => r.Preview);
        health.Verify("preview", "fixtures", fixtures, fixtures ? "configured" : "No active preview reference.",
            "OAHUCLI008", optional: true);
        if (fixtures)
            health.Verify("preview", "captures", evidence.Captures.Length > 0, evidence.Captures.Length > 0
                ? host.CaptureFolder : "No capture found for this configuration. Generate native sources first.",
                "OAHUCLI008", Guidance.ForHost("generate", host),
                optional: true);
    }
}

"""Pack and exercise an installed tool without touching the user's tool manifest."""
import argparse
import base64
import json
from xml.sax.saxutils import quoteattr
import os
from pathlib import Path
import subprocess
import tempfile
from zipfile import ZipFile
import xml.etree.ElementTree as ET

import versions
import initialization

ROOT = Path(__file__).resolve().parents[2]


def run(cwd, *args, exit_code=0):
    result = subprocess.run(args, cwd=cwd, text=True, capture_output=True, timeout=900)
    if result.returncode != exit_code:
        raise RuntimeError(f"{args} in {cwd} returned {result.returncode}\n{result.stdout}\n{result.stderr}")
    return result.stdout


def cli(cwd, *args, exit_code=0):
    data = json.loads(run(cwd, TOOL, *args, "--json", exit_code=exit_code))
    assert data["schemaVersion"] == 1
    assert (data["outcome"] == "failed") == (exit_code != 0)
    return data


def gallery(root):
    # A saved batch can be inspected without a project, SDK workload or native toolchain.
    folder = root / "saved batch"
    folder.mkdir()
    image = folder / "test.png"
    png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="
    image.write_bytes(base64.b64decode(png))
    item = dict(id="Counter.Initial", title="<script>test</script>", contract="IModel", source="A & B",
                host="Sample.App", framework="net11.0-ios", platform="ios", appearance="light",
                screenshot=image.name, width=1, height=1, scale=1)
    manifest = folder / "previews.json"
    manifest.write_text(json.dumps(dict(schemaVersion=1, complete=True, renders=[item])))
    result = cli(root, "preview", "gallery", "--from", folder)
    assert result["project"] is None
    page = Path(result["data"]["gallery"])
    saved = page.read_text()
    assert "data:image/png;base64," + png in saved and str(root) not in saved
    assert "&lt;script&gt;test&lt;/script&gt;" in saved and "<script>test</script>" not in saved
    assert "A &amp; B" in saved
    other = root / "elsewhere.html"
    cmd = ("preview", "gallery", "--from", manifest, "--out", other)
    cli(root, *cmd)
    assert other.read_text() == saved
    other.write_text("existing page")
    cli(root, *cmd, exit_code=2)
    assert other.read_text() == "existing page"
    for invalid in (("--all",), ("Some",), ("--out", "page.png"), ("--from", folder, "--platform", "ios"),
                    ("--from", folder, "--shutdown"), ("--from", folder, "--no-restore")):
        cli(root, "preview", "gallery", *invalid, exit_code=2)
    for updates in (dict(complete=False), dict(schemaVersion=2), dict(renders=[]), dict(renders=[item, item]),
                    dict(renders=[dict(item, screenshot="../test.png")]), dict(renders=[dict(item, width=42)]),
                    dict(renders=[dict(item, screenshot="missing.png")]), dict(renders=[None])):
        batch = dict(schemaVersion=1, complete=True, renders=[item])
        manifest.write_text(json.dumps({**batch, **updates}))
        result = cli(root, "preview", "gallery", "--from", folder, exit_code=1)
        assert result["diagnostics"][0]["code"] == "OAHUCLI028"
        assert page.read_text() == saved and "gallery" not in result["data"]
    manifest.write_text("{")
    cli(root, "preview", "gallery", "--from", folder, exit_code=1)
    assert page.read_text() == saved
    print("PASS offline gallery", flush=True)


def device_args(platform):
    if platform != "ios":
        return ()
    return ("--shutdown", "--device", args.device) if args.device else ("--shutdown",)


def render(app, host, fixture):
    cmd = ("preview", "run", "--project", host["project"], "--no-restore")
    output = app / "test output" / "preview.png"
    device = device_args(host["platform"])
    result = cli(app, *cmd, fixture["id"], *device, "--out", output, "--appearance", "dark")
    shot = result["data"]["renders"][0]
    assert output == Path(shot["screenshot"]) and output.read_bytes()[:8] == b"\x89PNG\r\n\x1a\n"
    assert shot["width"] > 0 and shot["height"] > 0 and shot["scale"] > 0
    assert Path(shot["log"]).is_file() and shot["appearance"] == "dark"
    assert not any(d["code"] == "OAHUCLI027" for d in result["diagnostics"])
    if device:
        assert isinstance(shot["device"]["owned"], bool)
    saved = output.read_bytes()
    folder = output.parent / host["platform"]
    result = cli(app, *cmd, "--all", *device, "--out", folder)["data"]
    assert result["summary"] == {"planned": 2, "succeeded": 2, "failed": 0}
    light, initial = result["renders"]
    assert light["appearance"] == "light" and Path(light["screenshot"]).read_bytes() != saved
    assert initial["fixture"]["id"] == "CounterViewModel.Initial"
    assert light["log"] != initial["log"] and Path(light["log"]).is_file()
    assert Path(initial["screenshot"]).read_bytes() != Path(light["screenshot"]).read_bytes()
    manifest = json.loads(Path(result["manifest"]).read_text())
    assert manifest["schemaVersion"] == 1 and manifest["complete"]
    assert [folder / r["screenshot"] for r in manifest["renders"]] == [
        Path(light["screenshot"]), Path(initial["screenshot"])]
    assert str(app) not in json.dumps(manifest)
    gallery_path = cli(app, "preview", "gallery", "--from", folder)["data"]["gallery"]
    assert Path(gallery_path).read_text().count("data:image/png;base64,") == 2
    bad = cli(app, *cmd, "Missing.ID", "--out", output, exit_code=1)
    assert bad["diagnostics"][-1]["code"] == "OAHUCLI024" and saved == output.read_bytes()
    typo = cli(app, *cmd, "CounterViewModel.Incremnted", "--out", output, exit_code=1)["diagnostics"][-1]
    assert "Did you mean" in typo["message"] and "CounterViewModel.Incremented" in typo["fix"]
    assert host["project"] in typo["fix"] and "--no-restore" in typo["fix"] and typo["docs"].endswith("previews.md")
    assert "Did you mean" not in bad["diagnostics"][-1]["message"] and output.read_bytes() == saved
    print("PASS render", host["platform"], flush=True)


def direct(app):
    assembly = next((app / "MyApp.Contracts/bin/Debug").rglob("MyApp.Contracts.dll"))
    folder = app / "direct output"
    swift, kotlin = folder / "Swift", folder / "Kotlin"
    response = app / "native.rsp"
    response.write_text(f'--assembly "{assembly}" --swift-out "{swift}"')
    cmd = ("generate", "native", "@native.rsp", "--kotlin-out", kotlin, "--kotlin-package", "org.example.screens")
    missing = cli(app, *cmd, "--check", exit_code=1)
    assert missing["project"] is None and not folder.exists()
    assert missing["diagnostics"][-1]["code"] == "OAHU217"
    issue = missing["diagnostics"][-1]
    assert issue["docs"].endswith("diagnostics.md") and "--check" not in issue["fix"]
    assert str(assembly) in issue["fix"] and str(swift) in issue["fix"]
    result = cli(app, *cmd)["data"]["generation"]
    assert result["files"] == missing["data"]["generation"]["files"]
    assert {f["change"] for f in result["files"]} == {"create"}
    assert cli(app, *cmd)["data"]["generation"]["files"] == []
    assert result["current"] and {o["language"] for o in result["outputs"]} == {"swift", "kotlin"}
    assert (swift / "CounterViewModel.swift").exists() and list(kotlin.rglob("CounterViewModel.kt"))
    assert cli(app, *cmd, "--check")["data"]["generation"]["current"]
    cli(app, *cmd, "--swift-module", "CustomScreens", "--check")
    cli(app, *cmd, "--assembly", "absent.dll", exit_code=1)
    print("PASS direct Swift and Kotlin generation", flush=True)


def verify_adoption(folder, platform, template, state):
    # Supply the screen as an app developer would, keeping all generated models untouched.
    host = cli(folder, "inspect")["data"]["targets"][0]["host"]
    suffix = "swift" if platform == "ios" else "kt"
    screen = "CounterViewModelScreen." + suffix
    package = Path(template["modules"][0]["path"])
    source = next(package.rglob(screen)).read_text()
    if platform == "android":
        source = source.replace("package " + template["modules"][0]["name"], "package " + state["kotlinPackage"])
    path = Path(host["modules"][0]["generated"]).parent / screen
    path.write_text(source)
    run(folder, "dotnet", "build", host["project"], "-f", host["framework"], "--no-restore", "-tl:off")
    assert cli(folder, "versions", "--check")["data"]["consistent"]
    shot = cli(folder, "preview", "run", "CounterViewModel.Incremented", "--no-restore",
               *device_args(platform))["data"]["renders"][0]
    assert shot["fixture"]["platform"] == platform and Path(shot["screenshot"]).is_file()
    assert path.read_text() == source
    print("PASS adopted host build, versions and preview", platform, flush=True)


def combined_gallery(app, platforms):
    out = app / "combined gallery"
    data = cli(app, "preview", "gallery", "--platform", *platforms, "--out", out, "--no-restore",
               *device_args("ios"))["data"]
    assert data["summary"] == dict(planned=4, succeeded=4, failed=0)
    manifest = json.loads((out / "previews.json").read_text())
    assert manifest["complete"]
    assert {(r["platform"], r["id"]) for r in manifest["renders"]} == {
        (platform, "CounterViewModel." + fixture) for platform in platforms for fixture in ("Initial", "Incremented")}
    assert Path(data["gallery"]).read_text().count("data:image/png;base64,") == 4
    print("PASS combined gallery", flush=True)


def native(root, args):
    # Install the independent template nupkg in an isolated hive. No checkout or tool manifest is required.
    run(root, "dotnet", "new", "install", args.template.resolve(), "--debug:custom-hive", root / "hive")
    work = root / "consumer"
    work.mkdir()
    feed = quoteattr(str(args.feed.resolve()))
    (work / "NuGet.config").write_text(f"""<configuration>
      <packageSources><clear/><add key="local" value={feed}/>
        <add key="nuget" value="https://api.nuget.org/v3/index.json"/></packageSources>
      <packageSourceMapping><clear/>
        <packageSource key="local"><package pattern="AdamE.Oahu*"/></packageSource>
        <packageSource key="nuget"><package pattern="*"/></packageSource>
      </packageSourceMapping></configuration>""")
    run(work, "dotnet", "new", "oahu-app", "--debug:custom-hive", root / "hive", "--no-update-check",
        "-n", "MyApp", "--platform", *args.native)
    app = work / "MyApp"
    source = app / "MyApp.Previews" / "CounterPreviews.cs"
    source.write_text(source.read_text().replace("[OahuPreview]", """[OahuPreview]
    public static ICounterViewModel Initial() => new CounterViewModel();

    [OahuPreview]"""))
    targets = cli(app, "inspect")["data"]["targets"]
    assert {t["host"]["platform"] for t in targets} == set(args.native)
    assert all(t["evidence"]["restore"] == "missing" for t in targets)
    empty = cli(app, "preview", "list")
    assert empty["data"]["previews"] == [] and empty["outcome"] == "warning"
    if len(targets) > 1:
        cli(app, "generate", exit_code=2)
    for target in targets:
        host = target["host"]
        platform = host["platform"]
        cmd = ("generate", "--platform", platform)
        module = host["modules"][0]
        folder = Path(module["generated"])
        missing = cli(app, *cmd, "--check", exit_code=1)
        assert not folder.exists(), folder
        assert {f["change"] for f in missing["data"]["generation"]["files"]} == {"create"}
        assert any(d["code"] == "OAHU217" and d["fix"] for d in missing["diagnostics"])
        created = cli(app, *cmd, "--no-restore")["data"]["generation"]["files"]
        if args.legacy_build:
            assert created is None
        else:
            assert created == missing["data"]["generation"]["files"], created
            assert cli(app, *cmd, "--no-restore")["data"]["generation"]["files"] == []
        assert cli(app, *cmd, "--check", "--no-restore")["data"]["generation"]["current"]
        previews = cli(app, "preview", "list", "--project", host["project"])["data"]["previews"]
        assert len(previews) == 2
        fixture = previews[0]
        assert fixture["id"] == "CounterViewModel.Incremented" and fixture["platform"] == platform
        assert fixture["source"] == "MyApp.CounterPreviews.Incremented"
        assert fixture["id"] in Path(fixture["catalog"]).read_text().splitlines()[fixture["line"] - 1]
        status = cli(app, "doctor", "--project", host["project"])
        assert status["data"]["targets"][0]["build"] == "ok", status
        versions_report = cli(app, "versions", "--project", host["project"])["data"]["targets"][0]
        assert versions_report["runtime"]["available"]
        assert versions_report["runtime"]["version"] == host["oahuVersion"]
        if platform == "android":
            dry = cli(app, "versions", "--project", host["project"], "--align-android", "--dry-run")
            planned = dry["data"]["alignment"]
            assert planned["modules"][0]["constraints"] and len(planned["changes"]) == 2
            assert not (Path(module["path"]) / "oahu-host-versions.gradle").exists()
        paths = cli(app, "versions", "--project", host["project"], "--why", "AdamE.Oahu.Build")["data"]["paths"]
        assert paths and all(p["path"][-1]["id"] == "AdamE.Oahu.Build" for p in paths)
        if args.render:
            run(app, "dotnet", "build", host["project"], "-f", host["framework"], "--no-restore", "-tl:off")
            assert cli(app, "versions", "--project", host["project"], "--check")["data"]["consistent"]
            print("PASS template build and dependency checks", platform, flush=True)
            render(app, host, fixture)
        file = next(folder.rglob("CounterViewModel." + ("swift" if platform == "ios" else "kt")))
        saved = file.read_bytes()
        file.write_bytes(saved + b"// drift\n")
        before = file.read_bytes()
        changed = cli(app, *cmd, "--check", exit_code=1)
        assert file.read_bytes() == before
        assert {"path": str(file), "change": "update"} in changed["data"]["generation"]["files"]
        updated = cli(app, *cmd)["data"]["generation"]["files"]
        if not args.legacy_build:
            assert updated == changed["data"]["generation"]["files"], updated
        assert file.read_bytes() == saved

    direct(app)
    entries = cli(app, "preview", "list")["data"]["previews"]
    assert len(entries) == 2 * len(targets)
    if args.render and len(targets) > 1:
        cli(app, "preview", "run", "CounterViewModel.Incremented", "--out", "both.png", exit_code=2)
        assert not (app / "both.png").exists()
        assert cli(app, "versions", "--check")["data"]["consistent"]
        combined_gallery(app, args.native)
    # Adopt a stock application without touching its entry point or existing resources.
    for platform in args.native:
        name = "Existing." + ("iOS" if platform == "ios" else "Android")
        run(app, "dotnet", "new", platform, "-n", name, "--no-update-check")
        folder = app / name
        sources = {f: f.read_bytes() for f in folder.glob("*.cs")}
        init = ("init", "--platform", platform, "--project", name, "--contracts", "MyApp.Contracts",
                "--shared", "MyApp.Shared", "--previews", "MyApp.Previews", "--raise-minimum",
                "--agent-instructions")
        plan = cli(app, *init, "--dry-run")["data"]["init"]
        assert not (folder / ".oahu").exists()
        assert cli(app, *init)["data"]["init"]["changes"] == plan["changes"]
        assert all(f.read_bytes() == content for f, content in sources.items())
        assert not cli(folder, "init", "--platform", platform)["data"]["init"]["changes"]
        cli(folder, "generate")
        assert cli(folder, "generate", "--check", "--no-restore")["data"]["generation"]["current"]
        assert len(cli(folder, "preview", "list")["data"]["previews"]) == 2
        guide = folder / ".oahu" / name / platform / "AGENTS.md"
        assert "data.generation.files" in guide.read_text()
        assert ("--align-android --dry-run" in guide.read_text()) == (platform == "android")
        if args.render:
            template = next(t["host"] for t in targets if t["host"]["platform"] == platform)
            verify_adoption(folder, platform, template, plan["state"])
        cli(folder, "init", "--platform", platform, "--no-agent-instructions")
        assert not guide.exists() and all(f.read_bytes() == content for f, content in sources.items())
        print("PASS existing app", platform, flush=True)
    props = app / "Directory.Build.props"
    saved_props = props.stat()
    os.utime(props, (saved_props.st_atime, saved_props.st_mtime + 3600))
    assert all(t["evidence"]["restore"] == "stale" for t in cli(app, "inspect")["data"]["targets"])
    os.utime(props, ns=(saved_props.st_atime_ns, saved_props.st_mtime_ns))
    for project in ("Contracts", "Shared", "Previews"):
        for file in (app / ("MyApp." + project)).glob("*.cs"):
            file.write_text(file.read_text().replace("Counter", "Orders"))
    for target in targets:
        host = target["host"]
        cmd = ("generate", "--project", host["project"], "--no-restore")
        stale = cli(app, *cmd, "--check", exit_code=1)
        assert {"create", "remove"} <= {f["change"] for f in stale["data"]["generation"]["files"]}
        written = cli(app, *cmd)["data"]["generation"]["files"]
        if not args.legacy_build:
            assert written == stale["data"]["generation"]["files"], written
        assert cli(app, *cmd, "--check")["data"]["generation"]["files"] == []
        print("PASS generation", host["platform"], flush=True)


parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--native", nargs="+", choices=("ios", "android"))
parser.add_argument("--legacy-build", action="store_true", help="Expect a build package without write reporting")
parser.add_argument("--device", help="Select an existing iOS simulator by UDID or unique name")
parser.add_argument("--render", action="store_true", help="Exercise each selected native renderer")
parser.add_argument("--tool-package", type=Path, help="Test an existing CLI nupkg instead of building the tool")
parser.add_argument("--native-only", action="store_true", help="Skip the basic suite when repeating native workflows")
parser.add_argument("--template", type=Path)
parser.add_argument("--feed", type=Path)
args = parser.parse_args()
if args.native_only and not args.native:
    parser.error("--native-only needs --native")
if args.render and not args.native:
    parser.error("--render needs --native")
if args.native and (not args.template or not args.feed):
    parser.error("--native needs --template and --feed")

with tempfile.TemporaryDirectory(prefix="oahu cli ") as tmp:
    root = Path(tmp).resolve()
    package = root / "package"
    version = "0.1.0-cli.1"
    if args.tool_package:
        with ZipFile(args.tool_package) as archive:
            metadata = ET.fromstring(archive.read("AdamE.Oahu.Cli.nuspec"))
            version = metadata.findtext(".//{*}version")
        package.mkdir()
        (package / f"AdamE.Oahu.Cli.{version}.nupkg").write_bytes(args.tool_package.read_bytes())
    else:
        run(ROOT, "dotnet", "pack", "src/cli/AdamE.Oahu.Cli", "-c", "Release",
            "-p:Version=" + version, "-o", package)
    run(root, "dotnet", "tool", "install", "AdamE.Oahu.Cli", "--tool-path", root / "tools",
        "--source", package, "--version", version)
    TOOL = root / "tools" / ("oahu.exe" if os.name == "nt" else "oahu")
    assert cli(root, "--version")["data"]["version"] == version
    if args.native_only:
        native(root, args)
        raise SystemExit(0)
    overview = run(root, TOOL, "--help")
    assert "Usage: oahu" in overview
    for name in ("init", "doctor", "inspect", "versions", "generate", "generate native",
                 "preview list", "preview run", "preview gallery"):
        topic = name.split()
        help_text = run(root, TOOL, *topic, "--help")
        assert name in overview and "Example: oahu " + name in help_text and "--json" in help_text
        assert run(root, TOOL, "help", *topic) == help_text
    assert "--configuration" not in run(root, TOOL, "init", "--help")
    for invalid in (("init", "--configuration", "Debug", "--platform", "ios"),
                    ("versions", "--align-android", "--platform", "ios"),
                    ("preview", "run", "--platform", "android", "--all", "--shutdown"),
                    ("inspect", "--device", "A"), ("generate", "--dry-run"), ("doctor", "--check")):
        cli(root, *invalid, exit_code=2)
    print("PASS command help, examples and option rules", flush=True)
    assert cli(root, "unknown", exit_code=2)["diagnostics"][0]["code"] == "OAHUCLI022"

    assert "--assembly" in run(root, TOOL, "help", "generate", "native")
    for invalid in ((), ("--assembly", "x"), ("--assembly", "x", "--kotlin-out", "out"),
                    ("--project", "App"), ("--swift-out", "out"), ("--check", "--check")):
        cli(root, "generate", "native", *invalid, exit_code=2)
    cli(root, "generate", "native", "--assembly", "absent.dll", "--swift-out", "out", exit_code=1)
    assert not (root / "out").exists()
    print(run(ROOT, "dotnet", "run", "--project", "tests/cli/Simulator", "-c", "Release").strip(), flush=True)
    gallery(root)
    versions.check(root, cli)
    initialization.check(root, cli)
    app = root / "Hand Written"
    app.mkdir()
    project = app / "App.csproj"
    project.write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <TargetPlatformIdentifier>Android</TargetPlatformIdentifier>
    <OahuKotlinGeneratedFolder>Custom</OahuKotlinGeneratedFolder>
  </PropertyGroup>
  <ItemGroup>
    <OahuGradleModule Include="Screens" Package="org.test.screens" />
    <ProjectReference Include="../Fixtures.csproj" OahuPreview="true" ReferenceOutputAssembly="false"
                      Condition="'$(Configuration)' == 'Debug'" />
  </ItemGroup>
  <Target Name="ShouldNeverRun" BeforeTargets="Restore;Build"><Error Text="Unexpected build" /></Target>
</Project>""")
    host = cli(app, "inspect")["data"]["targets"][0]["host"]
    assert host["modules"][0]["generated"] == str(app / "Custom")
    assert host["references"][0]["preview"]
    assert not (app / "obj").exists()
    assert not cli(root, "inspect", "--project", project, "--configuration", "Release")["data"]["targets"][0]["host"]["references"]
    for invalid in (("--platform", "ios"), ("--framework", "net9.0"), ("--foo",), ("--project",)):
        cli(app, "inspect", *invalid, exit_code=2)
    (root / "App.slnx").write_text('<Solution><Project Path="Hand Written/App.csproj" /></Solution>')
    assert cli(root, "inspect")["data"]["targets"][0]["host"]["project"] == str(project)
    (root / "Other.slnx").write_text("<Solution />")
    cli(root, "inspect", exit_code=2)

    doctor = cli(app, "doctor", exit_code=1)
    assert doctor["data"]["targets"][0]["build"] == "blocked"
    assert any("Fixtures.csproj" in d["message"] and d["docs"] for d in doctor["diagnostics"])
    assert not (app / "obj").exists()
    cli(app, "doctor", "--platform", "unknown", exit_code=2)

    assert any(d["code"] == "OAHUCLI013" for d in doctor["diagnostics"])
    (app / "Screens").mkdir()
    (app / "Screens/build.gradle.kts").touch()
    (app / "settings.gradle.kts").touch()
    missing = cli(app, "doctor", exit_code=1)
    assert any("gradle-wrapper.jar" in d["message"] for d in missing["diagnostics"])
    empty = root / "empty"
    empty.mkdir()
    previous = os.environ.get("ANDROID_HOME")
    try:
        os.environ["ANDROID_HOME"] = str(empty)
        env = cli(empty, "doctor", "--platform", "android", exit_code=1)
        assert env["project"] is None
        assert any(d["code"] == "OAHUCLI011" and d["fix"] for d in env["diagnostics"])
    finally:
        if previous is None:
            os.environ.pop("ANDROID_HOME")
        else:
            os.environ["ANDROID_HOME"] = previous

    assert any("platforms;android-37.0" in (d["fix"] or "") for d in env["diagnostics"])

    apple = root / "Apple"
    apple.mkdir()
    (apple / "Host.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <TargetPlatformIdentifier>iOS</TargetPlatformIdentifier>
    <SupportedOSPlatformVersion>16.0</SupportedOSPlatformVersion>
  </PropertyGroup>
  <ItemGroup><OahuSwiftPackage Include="Views" /></ItemGroup>
</Project>""")
    apple_checks = cli(apple, "doctor", exit_code=1)["diagnostics"]
    assert any("Package.swift" in d["message"] for d in apple_checks)
    assert any("17.0" in d["message"] for d in apple_checks)

    assert "preview list" in run(root, TOOL, "preview", "--help")
    cli(app, "preview", "list", "--check", exit_code=2)
    for invalid in ((), ("Some", "Other"), ("X", "--appearance", "bad"), ("X", "--out", "readme.md"),
                    ("X", "--configuration", "Release"), ("--all", "X"), ("X", "--all"), ("--all", "--all"),
                    ("--all", "--out", "result.png"), ("X", "--appearance", "both"),
                    ("--all", "--platform", "android", "android"), ("--all", "--platform", "android", "unknown")):
        cli(app, "preview", "run", *invalid, exit_code=2)
    batch = cli(apple, "preview", "run", "--all", "--appearance", "both", "--out", "batch", exit_code=1)
    assert batch["diagnostics"][-1]["code"] == "OAHUCLI024"
    assert not json.loads(Path(batch["data"]["manifest"]).read_text())["complete"]
    assert "--check" in run(root, TOOL, "generate", "--help")
    cli(app, "inspect", "--check", exit_code=2)
    cli(app, "doctor", "--no-restore", exit_code=2)
    broken = cli(app, "generate", "--no-restore", "--check", exit_code=1)
    assert broken["data"]["generation"]["current"] is None
    assert any(d["fix"] for d in broken["diagnostics"]), broken
    # Exercise actual MSBuild log formatting and duplicate summary lines without network restore.
    saved = project.read_text()
    project.write_text(saved.replace("</Project>", """  <Target Name="OahuGenerateNative">
    <Warning Code="NU1605" Text="Detected package downgrade." />
    <Warning Code="NU1301" Text="Unable to load service index." />
    <Error Code="NU1107" Text="Version conflict detected." />
  </Target>
</Project>"""))
    issues = cli(app, "generate", "--configuration", "Release", "--no-restore", exit_code=1)["diagnostics"]
    for code, hint in (("NU1605", "higher version"), ("NU1301", "access"), ("NU1107", "central package")):
        issue, = [d for d in issues if d["code"] == code]
        assert hint in issue["message"] and issue["docs"].endswith(code.lower())
        assert str(project) in issue["fix"] and "Configuration=Release" in issue["fix"]
    project.write_text(saved)
    (root / "Combined.slnx").write_text(
        '<Solution><Project Path="Hand Written/App.csproj" /><Project Path="Apple/Host.csproj" /></Solution>')
    cli(root, "generate", "--project", "Combined.slnx", exit_code=2)
    if args.native:
        native(root, args)
    print("PASS installed CLI")

"""Run against an installed CLI without mobile workloads."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile


def snapshot(root):
    return {str(f.relative_to(root)): f.read_bytes() for f in root.rglob("*") if f.is_file()}


def android(root, cli):
    app = root.resolve() / "Existing.Android"
    app.mkdir()
    project = app / "Existing.Android.csproj"
    project.write_text("""<Project Sdk="Microsoft.NET.Sdk">
    <PropertyGroup>
        <TargetFramework>net11.0</TargetFramework>
        <TargetPlatformIdentifier>Android</TargetPlatformIdentifier>
        <AndroidApplication>true</AndroidApplication>
        <OutputType>Library</OutputType>
        <SupportedOSPlatformVersion>30.0</SupportedOSPlatformVersion>
        <OahuVersion>1.2.3</OahuVersion>
    </PropertyGroup>
</Project>""")
    (app / "settings.gradle").write_text("// existing build")
    cmd = ("init", "--platform", "android")
    for invalid in ("no_dot", "demo.class", "a.3x", "a..b"):
        cli(app, *cmd, "--kotlin-package", invalid, exit_code=2)
    original = snapshot(app)
    package = ("--kotlin-package", "org.example.screens")
    preview = cli(app, *cmd, *package, "--dry-run")["data"]["init"]
    assert snapshot(app) == original
    applied = cli(app, *cmd, *package)["data"]["init"]
    assert preview["changes"] == applied["changes"] and not applied["state"]["raiseMinimum"]
    folder = app / "OahuAndroid"
    assert (folder / "gradle/wrapper/gradle-wrapper.jar").read_bytes().startswith(b"PK")
    assert "org.example.screens" in (folder / "Screens/build.gradle.kts").read_text()
    assert (app / "settings.gradle").read_text() == "// existing build"
    assert (folder / "gradlew").is_file()
    with (folder / "Screens/build.gradle.kts").open("a") as f:
        f.write("// user dependencies\n")
    saved = snapshot(app)
    assert not cli(app, *cmd)["data"]["init"]["changes"]
    cli(app, *cmd, "--kotlin-package", "org.changed", exit_code=1)
    assert snapshot(app) == saved
    print("PASS Android module, wrapper, Kotlin package and reruns", flush=True)


def check(root, cli):
    android(root, cli)
    repo = root.resolve() / "Existing app"
    app = repo / "Shop.iOS"
    app.mkdir(parents=True)
    project = app / "Shop.iOS.csproj"
    project.write_bytes(b'\xef\xbb\xbf<Project Sdk="Microsoft.NET.Sdk">\r\n'
                        b'  <!-- application-owned -->\r\n  <PropertyGroup>\r\n'
                        b'    <TargetFramework>net11.0</TargetFramework>\r\n'
                        b'    <TargetPlatformIdentifier>iOS</TargetPlatformIdentifier>\r\n'
                        b'    <OutputType>Exe</OutputType>\r\n'
                        b'    <SupportedOSPlatformVersion>15.0</SupportedOSPlatformVersion>\r\n'
                        b'  </PropertyGroup>\r\n</Project>')
    for role in ("Contracts", "Shared", "Previews"):
        folder = repo / ("Shop." + role)
        folder.mkdir()
        (folder / (folder.name + ".csproj")).write_text('<Project Sdk="Microsoft.NET.Sdk"/>')
    (app / "Program.cs").write_text("// original app\n")
    (repo / "Shop.slnx").write_text('<Solution><Project Path="Shop.iOS/Shop.iOS.csproj" /></Solution>')
    before = snapshot(repo)
    doctor = cli(app, "doctor", exit_code=1)
    setup = next(d for d in doctor["diagnostics"] if d["code"] == "OAHUCLI004" and d["fix"])
    assert "init --project" in setup["fix"] and "--platform ios" in setup["fix"]
    assert "OAHU_VERSION" in setup["fix"] and setup["fix"].endswith("--dry-run")
    assert "--configuration" not in setup["fix"]
    cmd = ("init", "--platform", "ios", "--version", "1.2.3")
    for invalid in ((), ("--platform", "unknown"), ("--platform", "ios"), ("--platform", "android"),
                    (*cmd[1:], "--contracts", "Missing"), (*cmd[1:], "--kotlin-package", "a.b")):
        cli(app, "init", "--dry-run", *invalid, exit_code=2)
    plan = cli(repo, *cmd, "--dry-run")["data"]["init"]
    assert plan["state"]["raiseMinimum"] and plan["state"]["contracts"] == "../Shop.Contracts/Shop.Contracts.csproj"
    assert plan["dryRun"] and any(c["path"] == str(project) for c in plan["changes"])
    assert plan == cli(app, *cmd, "--dry-run")["data"]["init"]
    assert snapshot(repo) == before
    print("PASS init discovery and dry run", flush=True)

    cli(app, *cmd, exit_code=2)
    assert snapshot(repo) == before
    applied = cli(app, *cmd, "--raise-minimum")["data"]["init"]
    assert applied["changes"] == plan["changes"]
    assert project.read_bytes().startswith(before["Shop.iOS/Shop.iOS.csproj"].split(b"</Project>")[0])
    assert (app / "Program.cs").read_text() == "// original app\n"
    manifest = app / "Screens/Package.swift"
    assert "OahuSwiftUI" in manifest.read_text()
    manifest.write_text(manifest.read_text() + "// app dependency\n")
    current = snapshot(repo)
    assert not cli(app, "init", "--platform", "ios")["data"]["init"]["changes"]
    assert current == snapshot(repo)
    host = cli(app, "inspect")["data"]["targets"][0]["host"]
    assert len(host["references"]) == 3 and host["minimumOS"] == "17.0"
    release = cli(app, "inspect", "--configuration", "Release")["data"]["targets"][0]["host"]
    assert len(release["references"]) == 2
    (repo / ".git").mkdir()
    guide = app / ".oahu/Shop.iOS/ios/AGENTS.md"
    root_file = repo / "AGENTS.md"
    claude = repo / "CLAUDE.md"
    root_file.write_bytes(b"# Team rules\r\n\r\nKeep this line.")
    claude.write_text("@AGENTS.md\n")
    original = snapshot(repo)
    assert not guide.exists()
    cli(app, *cmd, "--agent-instructions", "--no-agent-instructions", exit_code=2)
    proposed = cli(app, *cmd, "--agent-instructions", "--dry-run")["data"]["init"]
    assert snapshot(repo) == original
    enabled = cli(app, *cmd, "--agent-instructions")["data"]["init"]
    assert proposed["changes"] == enabled["changes"]
    assert "Shop.Contracts" in guide.read_text() and "preview gallery" in guide.read_text()
    assert all(s in guide.read_text() for s in ("data.generation.files", "--why", "preview run", "--framework"))
    assert "--align-android" not in guide.read_text()
    assert "SwiftUI" in guide.read_text() and "dotnet test" not in guide.read_text()
    assert root_file.read_text().count("<!-- oahu-init:") == 1
    assert claude.read_text() == "@AGENTS.md\n"
    assert not cli(app, *cmd)["data"]["init"]["changes"]
    clean = guide.read_bytes()
    guide.write_bytes(clean + b"local edits")
    modified = snapshot(repo)
    cli(app, *cmd, "--no-agent-instructions", exit_code=1)
    assert snapshot(repo) == modified
    guide.write_bytes(clean)
    cli(app, *cmd, "--no-agent-instructions")
    assert snapshot(repo) == original
    print("PASS agent opt-in, reruns, collision protection and removal", flush=True)
    props = app / ".oahu/Shop.iOS/ios/Oahu.props"
    props.write_text(props.read_text() + "<!-- local -->")
    changed = snapshot(repo)
    assert cli(app, *cmd, exit_code=1)["diagnostics"][0]["code"] == "OAHUCLI038"
    assert changed == snapshot(repo)
    central = repo / "Directory.Packages.props"
    central.write_text("""<Project>
    <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
    <ItemGroup><PackageVersion Include="AdamE.Oahu.Build" Version="1.2.3" /></ItemGroup>
</Project>""")
    second = repo / "Other.iOS"
    second.mkdir()
    (second / "Other.iOS.csproj").write_bytes(before["Shop.iOS/Shop.iOS.csproj"])
    cli(second, "init", "--platform", "ios", "--raise-minimum")
    assert central.read_text().count("AdamE.Oahu.iOS") == 1
    assert central.read_text().count("AdamE.Oahu.Build") == 1
    assert 'Version="' not in (second / ".oahu/Other.iOS/ios/Oahu.props").read_text()
    assert not cli(second, *cmd)["data"]["init"]["changes"]
    cli(second, "init", "--platform", "ios", "--version", "2.0.0", exit_code=1)
    collision = repo / "Unmanaged.iOS"
    (collision / "Screens").mkdir(parents=True)
    (collision / "Screens/Package.swift").write_text("// existing")
    (collision / "Unmanaged.csproj").write_bytes(before["Shop.iOS/Shop.iOS.csproj"])
    saved = snapshot(collision)
    cli(collision, *cmd, "--raise-minimum", exit_code=1)
    assert saved == snapshot(collision)
    print("PASS Swift package setup and collision handling", flush=True)
    print("PASS managed integration, central versions and file ownership", flush=True)

if __name__ == "__main__":
    def invoke(cwd, *args, exit_code=0):
        result = subprocess.run([sys.argv[1], *args, "--json"], cwd=cwd, capture_output=True, text=True, timeout=120)
        assert result.returncode == exit_code, (args, result.stdout[-1400:], result.stderr)
        return json.loads(result.stdout)

    with tempfile.TemporaryDirectory() as folder:
        check(Path(folder), invoke)

"""Pack and exercise an installed tool without touching the user's tool manifest."""
import json
import os
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]


def run(cwd, *args, exit_code=0):
    result = subprocess.run(args, cwd=cwd, text=True, capture_output=True, timeout=240)
    if result.returncode != exit_code:
        raise RuntimeError(f"{args} in {cwd} returned {result.returncode}\n{result.stdout}\n{result.stderr}")
    return result.stdout


def cli(cwd, *args, exit_code=0):
    data = json.loads(run(cwd, TOOL, *args, "--json", exit_code=exit_code))
    assert data["schemaVersion"] == 1
    assert (data["outcome"] == "failed") == (exit_code != 0)
    return data


with tempfile.TemporaryDirectory(prefix="oahu cli ") as tmp:
    root = Path(tmp).resolve()
    package = root / "package"
    run(ROOT, "dotnet", "pack", "src/cli/AdamE.Oahu.Cli", "-c", "Release",
        "-p:Version=0.1.0-cli.1", "-o", package)
    run(root, "dotnet", "tool", "install", "AdamE.Oahu.Cli", "--tool-path", root / "tools",
        "--source", package, "--version", "0.1.0-cli.1")
    TOOL = root / "tools" / ("oahu.exe" if os.name == "nt" else "oahu")
    assert "Usage: oahu" in run(root, TOOL, "--help")
    assert cli(root, "--version")["data"]["version"] == "0.1.0-cli.1"
    assert cli(root, "unknown", exit_code=2)["diagnostics"][0]["code"] == "OAHUCLI022"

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
    for args in (("--platform", "ios"), ("--framework", "net9.0"), ("--foo",), ("--project",)):
        cli(app, "inspect", *args, exit_code=2)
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
    print("PASS installed CLI")

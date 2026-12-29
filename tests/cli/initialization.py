"""Run against an installed CLI without mobile workloads."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile


def snapshot(root):
    return {str(f.relative_to(root)): f.read_bytes() for f in root.rglob("*") if f.is_file()}


def check(root, cli):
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


if __name__ == "__main__":
    def invoke(cwd, *args, exit_code=0):
        result = subprocess.run([sys.argv[1], *args, "--json"], cwd=cwd, capture_output=True, text=True, timeout=120)
        assert result.returncode == exit_code, (args, result.stdout[-1400:], result.stderr)
        return json.loads(result.stdout)

    with tempfile.TemporaryDirectory() as folder:
        check(Path(folder), invoke)

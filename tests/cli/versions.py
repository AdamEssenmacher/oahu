"""Exercise restore and native evidence without requiring mobile workloads."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile


def check(root, cli):
    app = root.resolve() / "Dependency evidence"
    app.mkdir()
    project = app / "Host.csproj"
    project.write_text("""<Project Sdk="Microsoft.NET.Sdk">
    <PropertyGroup>
        <TargetFramework>net11.0</TargetFramework>
        <TargetPlatformIdentifier>Android</TargetPlatformIdentifier>
        <SupportedOSPlatformVersion>28.0</SupportedOSPlatformVersion>
        <OahuVersion>1.0.0</OahuVersion>
        <OahuAndroidVersion>1.0.0</OahuAndroidVersion>
        <OahuAndroidMavenRepository>maven</OahuAndroidMavenRepository>
    </PropertyGroup>
    <ItemGroup>
        <PackageReference Include="AdamE.Oahu.Build" Version="1.0.0" />
        <PackageReference Include="AdamE.Oahu.Android" Version="1.0.0" />
        <OahuGradleModule Include="Screens" Package="org.demo" />
    </ItemGroup>
    <Target Name="NeverBuild" BeforeTargets="Restore;Build"><Error Text="Unexpected build" /></Target>
    </Project>""")
    cache = app / "packages"
    cache.mkdir()
    (app / "maven").mkdir()
    module = app / "Screens"
    module.mkdir()
    target = cli(app, "inspect")["data"]["targets"][0]
    assets = Path(target["host"]["assets"])
    pom = Path(target["evidence"]["native"]["path"])
    assets.parent.mkdir(parents=True, exist_ok=True)
    pom.parent.mkdir(parents=True, exist_ok=True)
    deps = {"AdamE.Oahu.Build": {"version": "[1.0.0, )"}, "AdamE.Oahu.Android": {"version": "[1.0.0, )"}}
    packages = {"AdamE.Oahu.Build/1.0.0": {"type": "package"},
                "AdamE.Oahu.Android/1.0.0": {"type": "package", "dependencies": {"AdamE.Oahu": "1.0.0"}},
                "AdamE.Oahu/1.0.0": {"type": "package"}}
    graph = {"targets": {"net11.0": packages}, "packageFolders": {str(cache): {}},
             "project": {"restore": {"projectPath": str(project)},
                         "frameworks": {"net11.0": {"dependencies": deps}}}}

    def inspect():
        assets.write_text(json.dumps(graph))
        return cli(app, "inspect")["data"]["targets"][0]["evidence"]

    first = inspect()
    assert first["restore"] == "present", first
    graph["project"]["restore"]["projectPath"] = str(app / "Other.csproj")
    assert inspect()["restore"] == "stale"
    graph["project"]["restore"]["projectPath"] = str(project)
    deps["AdamE.Oahu.Build"]["version"] = "[0.9, )"
    assert inspect()["restore"] == "stale"
    deps["AdamE.Oahu.Build"]["version"] = "[1.0.0, )"
    packages["AdamE.Oahu/2.0.0"] = {"type": "package"}
    assert inspect()["restore"] == "ambiguous"
    del packages["AdamE.Oahu/2.0.0"]
    pom.write_text("<broken")
    assert inspect()["native"]["state"] == "unreadable"
    dependency = "<dependency><groupId>a</groupId><artifactId>b</artifactId><version>1.2.3</version></dependency>"

    def write_pom(content):
        pom.write_text('<project xmlns="http://maven.apache.org/POM/4.0.0"><dependencies>' +
                       content + "</dependencies></project>")

    write_pom(dependency * 2)
    assert inspect()["native"]["state"] == "ambiguous"
    write_pom(dependency)
    assert inspect()["native"]["dependencies"] == {"a:b": "1.2.3"}
    print("PASS resolution", flush=True)

    result = cli(app, "versions")["data"]["targets"][0]
    assert result["runtime"]["version"] == "1.0.0"
    assert result["host"]["requestedPackages"]["AdamE.Oahu.Build"] == "1.0.0"
    assert result["packages"][0] == {"id": "AdamE.Oahu", "version": "1.0.0", "targets": ["net11.0"]}
    original = assets.read_bytes()
    assets.write_text("{")
    assert cli(app, "versions")["outcome"] == "warning" and assets.read_text() == "{"
    assets.write_bytes(original)
    print("PASS versions", flush=True)

if __name__ == "__main__":
    def invoke(cwd, *args, exit_code=0):
        result = subprocess.run([sys.argv[1], *args, "--json"], cwd=cwd, capture_output=True, text=True, timeout=180)
        assert result.returncode == exit_code, (args, result.stdout[-1500:], result.stderr)
        return json.loads(result.stdout)

    with tempfile.TemporaryDirectory() as folder:
        check(Path(folder), invoke)

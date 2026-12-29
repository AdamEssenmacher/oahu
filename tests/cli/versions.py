"""Exercise restore and native evidence without requiring mobile workloads."""
import json
import os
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
    for name, kind in (("oahu-runtime", "jar"), ("oahu-compose", "aar")):
        artifact = app / "maven/com/adamessenmacher/oahu" / name / "1.0.0" / (name + "-1.0.0." + kind)
        artifact.parent.mkdir(parents=True)
        artifact.touch()
    assert cli(app, "versions", "--check")["data"]["consistent"]
    packages["AdamE.Oahu/2.0.0"] = packages.pop("AdamE.Oahu/1.0.0")
    inspect()
    bad = cli(app, "versions", "--check", exit_code=1)
    assert not bad["data"]["consistent"] and any(d["code"] == "OAHUCLI007" for d in bad["diagnostics"])
    assert any("--why" in (d["fix"] or "") and "AdamE.Oahu" in d["fix"] for d in bad["diagnostics"])
    doctor = cli(app, "doctor", exit_code=1)
    assert any("versions" in (d["fix"] or "") and "--check" in d["fix"] for d in doctor["diagnostics"])
    packages["AdamE.Oahu/1.0.0"] = packages.pop("AdamE.Oahu/2.0.0")
    packages["Xamarin.Foo/1.2.3.4"] = {"type": "package"}
    packages["AdamE.Oahu.Android/1.0.0"]["dependencies"]["Xamarin.Foo"] = "1.2.3.4"
    nuspec = cache / "xamarin.foo/1.2.3.4/xamarin.foo.nuspec"
    nuspec.parent.mkdir(parents=True)
    nuspec.write_text("<package><metadata><tags>artifact_versioned=a:b:1.2.3</tags></metadata></package>")
    inspect()
    cli(app, "versions", "--check")
    write_pom(dependency.replace("1.2.3", "2.0"))
    mismatch = cli(app, "versions", "--check", exit_code=1)["diagnostics"][-1]
    assert mismatch["code"] == "OAHUCLI032" and "--align-android --dry-run" in mismatch["fix"]
    checks = cli(app, "doctor", exit_code=1)["diagnostics"]
    assert any(d["code"] == "OAHUCLI032" and d["fix"] == mismatch["fix"] for d in checks)
    assert not (module / "oahu-host-versions.gradle").exists()
    trace = cli(app, "versions", "--why", "Xamarin.Foo")["data"]
    assert trace["paths"][0]["path"][-1]["id"] == "Xamarin.Foo"
    assert trace["android"][0]["lastBuild"] == "2.0"
    assets.write_text("{}")
    checks = cli(app, "doctor", exit_code=1)["diagnostics"]
    assert not any("--align-android" in (d["fix"] or "") for d in checks)
    inspect()
    write_pom(dependency)
    print("PASS versions --check", flush=True)
    packages["AdamE.Oahu/1.0.0"]["dependencies"] = {"AdamE.Oahu.Android": "1.0.0", "Xamarin.Foo": "1.0.0"}
    graph["targets"]["net11.0/android-arm64"] = packages
    inspect()
    why = cli(app, "versions", "--why", "xamarin.foo")["data"]
    assert len(why["paths"]) == 2
    for trace in why["paths"]:
        assert [p["id"] for p in trace["path"]] == ["AdamE.Oahu.Android", "Xamarin.Foo"]
        assert trace["path"][-1]["requested"] == "1.2.3.4"
    assert cli(app, "versions", "--why", "Missing")["outcome"] == "warning"
    assert len(cli(app, "versions", "--why", "AdamE.Oahu.Build")["data"]["paths"][0]["path"]) == 1
    cli(app, "versions", "--why", "Xamarin.Foo", "--check", exit_code=2)
    cli(app, "versions", "--why", exit_code=2)
    print("PASS managed dependency paths", flush=True)
    match = cli(app, "versions", "--why", "a:b")
    assert match["outcome"] == "warning"  # No wrapper in this fixture
    assert match["data"]["android"][0]["bindings"][0]["package"] == "Xamarin.Foo"
    assert match["data"]["android"][0]["lastBuild"] == "1.2.3"
    assert len(match["data"]["paths"]) == 2
    graph["libraries"] = {"Xamarin.Foo/1.2.3.4": {"files": ["aar/another.artifact.aar"]}}
    inspect()
    inferred = cli(app, "versions", "--why", "another:artifact")["data"]["android"][0]
    assert inferred["inferredPackages"] == ["Xamarin.Foo"] and not inferred["bindings"]
    for invalid in ("a:b:c", ":b", "a:", "a:b --scan"):
        cli(app, "versions", "--why", invalid, exit_code=2)
    print("PASS Android dependency mapping", flush=True)
    command = ("versions", "--align-android")
    for invalid in (("--dry-run",), ("--align-android", "--check"), ("--align-android", "--why", "X"),
                    ("--align-android", "--platform", "ios")):
        cli(app, "versions", *invalid, exit_code=2)
    script = module / "oahu-host-versions.gradle"
    build = module / "build.gradle.kts"
    original = b'\xef\xbb\xbf// App settings\r\nval glob = "**/*Previews.kt"\r\n'
    build.write_bytes(original)
    os.utime(pom, (1, 1))
    log = pom.with_name("gradle.log")
    log.write_text("BUILD FAILED\n")
    assert inspect()["native"]["state"] == "stale"
    log.write_text("> Task :Screens:oahuHandBack\nBUILD SUCCESSFUL in 3s\n")
    assert inspect()["native"]["state"] == "present"
    lock = module / "gradle.lockfile"
    lock.write_text("a:b:1.1.0=debugRuntimeClasspath\n")
    dry = cli(app, *command, "--dry-run")
    assert dry["diagnostics"][0]["code"] == "OAHUCLI037"
    assert build.read_bytes() == original and not script.exists()
    plan = dry["data"]["alignment"]
    assert len(plan["changes"]) == 2 and plan["dryRun"]
    assert len(plan["modules"][0]["constraints"]) == 1
    applied = cli(app, *command)
    assert applied["data"]["alignment"]["changes"] == plan["changes"]
    assert build.read_bytes() == original + b'apply(from = "oahu-host-versions.gradle")\r\n'
    saved = script.read_bytes()
    assert b"implementation('a:b:1.2.3')" in saved and b"Xamarin.Foo 1.2.3.4" in saved
    assert not cli(app, *command)["data"]["alignment"]["changes"]
    script.write_bytes(saved + b"// user changes")
    cli(app, *command, exit_code=1)
    assert script.read_bytes() == saved + b"// user changes"
    script.write_bytes(saved)
    build.write_text('/*\napply(from = "oahu-host-versions.gradle")\n*/\n')
    cli(app, *command, exit_code=1)
    groovy = module / "build.gradle"
    build.rename(groovy)
    groovy.write_text("// owned")
    cli(app, *command)
    assert groovy.read_text() == "// owned\napply from: 'oahu-host-versions.gradle'\n"
    assert not cli(app, *command)["data"]["alignment"]["changes"]
    packages["Xamarin.Other/1.0.0"] = {"type": "package"}
    other = cache / "xamarin.other/1.0.0/xamarin.other.nuspec"
    other.parent.mkdir(parents=True)
    other.write_text("<package><metadata><tags>artifact_versioned=a:b:2.0.0</tags></metadata></package>")
    inspect()
    conflict = cli(app, *command, exit_code=1)
    assert conflict["diagnostics"][0]["code"] == "OAHUCLI035" and script.read_bytes() == saved
    project.write_text(project.read_text().replace("</ItemGroup>",
        '<OahuIgnoreAndroidDependencyVersion Include="Xamarin.Other" /></ItemGroup>'))
    inspect()
    assert not cli(app, *command)["data"]["alignment"]["changes"]
    assets.write_text("{}")
    assert cli(app, *command, exit_code=1)["diagnostics"][0]["code"] == "OAHUCLI005"
    assert script.read_bytes() == saved
    print("PASS Android alignment", flush=True)

if __name__ == "__main__":
    def invoke(cwd, *args, exit_code=0):
        result = subprocess.run([sys.argv[1], *args, "--json"], cwd=cwd, capture_output=True, text=True, timeout=180)
        assert result.returncode == exit_code, (args, result.stdout[-1500:], result.stderr)
        return json.loads(result.stdout)

    with tempfile.TemporaryDirectory() as folder:
        check(Path(folder), invoke)

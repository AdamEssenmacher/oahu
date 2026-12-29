"""Exercise the installed package outside the checkout. See tests/templates/README.md."""
import argparse
import io
import json
import os
from pathlib import Path
import plistlib
import subprocess
import tempfile
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[2]
HOSTS = {"android": "Android", "ios": "iOS"}
SHARED = {"Contracts", "Shared", "Tests", "Previews"}


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def run(cwd, *args, failure=None):
    print("+", *args, flush=True)
    result = subprocess.run(args, cwd=cwd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    if failure is not None:
        require(result.returncode and failure in result.stdout, result.stdout)
    elif result.returncode:
        raise RuntimeError(f"{args} returned {result.returncode} in {cwd}\n{result.stdout}")
    return result.stdout


def new(folder, command, *args, failure=None):
    return run(folder, "dotnet", "new", command, "--debug:custom-hive", str(HIVE),
               "--no-update-check", *args, failure=failure)


def solution(app):
    return {p.attrib["Path"].replace("\\", "/") for p in ET.parse(next(app.glob("*.slnx"))).iter("Project")}


def generate(work, name, *platforms):
    new(work, "oahu-app", "-n", name, "--platform", *platforms)
    app = work / name
    stem = next(app.glob("*.slnx")).stem
    expected = SHARED | {HOSTS[key] for key in platforms}
    paths = {f"{stem}.{item}/{stem}.{item}.csproj" for item in expected}
    require(solution(app) == paths, solution(app))
    require({p.relative_to(app).as_posix() for p in app.glob("*/*.csproj")} == paths, app)
    require((app / ".gitignore").is_file(), "Missing .gitignore")
    for key, host in HOSTS.items():
        folder = app / f"{stem}.{host}"
        require(folder.exists() == (key in platforms), folder)
        require((f"## {host}" in (app / "README.md").read_text()) == (key in platforms), host)
        if key not in platforms:
            continue
        if key == "ios":
            info = plistlib.loads((folder / "Info.plist").read_bytes())
            require("CFBundleURLTypes" not in info, "Reference app URL handler leaked into template")
        else:
            jar = Path("gradle/wrapper/gradle-wrapper.jar")
            require((folder / jar).read_bytes() == (ROOT / "samples/ReferenceApp/Android" / jar).read_bytes(), jar)
            require(os.name == "nt" or os.access(folder / "gradlew", os.X_OK), "gradlew is not executable")
    for path in app.rglob("*"):
        if path.is_file() and path.suffix != ".jar":
            content = path.read_text(encoding="utf-8")
            require(not any(token in content for token in ("TemplateApp", "__APPID__", "__OAHU_VERSION__",
                                                            "__REFERENCES__", "<!--#if", str(ROOT))), path)
    return app


def structure(work):
    for template in ("oahu-app", "oahu-host"):
        missing = new(work, template, "-n", "Invalid", failure="--platform")
        require(all(host in missing for host in HOSTS.values()), missing)
        new(work, template, "-n", "Invalid", "--platform", "unknown", failure="--platform")
    new(work, "oahu-host", "-n", "Invalid", "--platform", "ios", "android", failure="android")
    # dotnet new can create the output directory before validating options.
    require(not list((work / "Invalid").rglob("*")), "Invalid invocation wrote files")
    unusual = generate(work, "3-Blue.Sky Test", "ios", "android")
    require((unusual / "_3_Blue_Sky_Test.slnx").exists(), unusual)
    for project in unusual.glob("*/*.csproj"):
        app_id = ET.parse(project).findtext(".//ApplicationId")
        if app_id:
            require(app_id == "com.example.app3blueskytest", app_id)
    app = generate(work, "Custom", "android")
    new(app, "oahu-host", "-n", "Custom", "-o", "src", "--platform", "ios",
        "--contracts", "../../Domain & UI/Domain.csproj", "--shared", "../../Models/Models.csproj",
        "--previews", "../../Fixtures/Fixtures.csproj")
    project = app / "src/Custom.iOS/Custom.iOS.csproj"
    refs = [p.attrib["Include"] for p in ET.parse(project).iter("ProjectReference")]
    require(refs == ["../../Domain & UI/Domain.csproj", "../../Models/Models.csproj",
                     "../../Fixtures/Fixtures.csproj"], refs)
    require("src/Custom.iOS/Custom.iOS.csproj" in solution(app), solution(app))

    app = generate(work, "Choice", "ios")
    other = app / "Other.slnx"
    other.write_text("<Solution />")
    before = {p: p.read_bytes() for p in app.glob("*.slnx")}
    new(app, "oahu-host", "-n", "Choice", "--platform", "android", failure="dotnet sln")
    require(all(p.read_bytes() == data for p, data in before.items()), "Ambiguous solution was edited")


def check_restore(app):
    for file in app.rglob("project.assets.json"):
        data = json.loads(file.read_text())
        for entry, lib in data["libraries"].items():
            if entry.lower().startswith("adame.oahu"):
                require(lib["type"] == "package" and entry.split("/")[1] == VERSION, entry)
        for target in data["project"]["restore"]["frameworks"].values():
            for project in target.get("projectReferences", {}):
                require(app in Path(project).resolve().parents, project)


def build(app, folder, *args):
    rid = "iossimulator-arm64" if folder.suffix == ".iOS" else "android-arm64"
    run(app, "dotnet", "build", folder.name, "-r", rid, *args)
    check_restore(app)


def missing_reference(work, key):
    name = "Missing" + HOSTS[key]
    first = "android" if key == "ios" else "ios"
    app = generate(work, name, first)
    new(app, "oahu-host", "-n", name, "--platform", key, "--contracts", "../Missing.csproj")
    folder = f"{name}.{HOSTS[key]}"
    run(app, "dotnet", "build", folder, "-t:OahuGenerateNative", failure="Missing project '../Missing.csproj'")
    run(app, "dotnet", "build", folder, "-t:OahuGenerateNative", "-p:OahuVersion=", failure="Set OahuVersion")


def native(work, key):
    host = HOSTS[key]
    name = "Solo" + host
    app = generate(work, name, key)
    folder = app / f"{name}.{host}"
    build(app, folder)
    capture = next(folder.glob("obj/Debug/**/oahu/previews/*.json"))
    require(json.loads(capture.read_text())["previews"][0]["id"] == "CounterViewModel.Incremented", capture)
    if key == "android":
        aar = next(folder.glob("obj/Debug/**/oahu/gradle/module.aar"))
        with zipfile.ZipFile(aar) as archive, zipfile.ZipFile(io.BytesIO(archive.read("classes.jar"))) as jar:
            require(any(path.endswith("/CounterPreviewKt.class") for path in jar.namelist()), aar)
    else:
        log = next(folder.glob("obj/Debug/**/oahu/swift/xcodebuild.log"))
        require("-DOAHU_PREVIEWS" in log.read_text(), log)
    build(app, folder, "-c", "Release")


def add_host(work, key, moved):
    host = HOSTS[key]
    name = ("Moved" if moved else "Add") + host
    first = "android" if key == "ios" else "ios"
    app = generate(work, name, first)
    # The existing app has evolved past its starter contract. Its native
    # screen and startup provide test input only after model generation.
    for path in app.rglob("*"):
        if path.suffix in (".cs", ".swift", ".kt"):
            path.write_text(path.read_text().replace("Counter", "Orders"))
    overrides = []
    if moved:
        for suffix, new_name in (("Contracts", "Domain"), ("Shared", "Models"), ("Previews", "Fixtures")):
            old = name + "." + suffix
            (app / old).rename(app / new_name)
            (app / new_name / (old + ".csproj")).rename(app / new_name / (new_name + ".csproj"))
            for path in [*app.glob("*/*.csproj"), *app.glob("*.slnx")]:
                path.write_text(path.read_text().replace(old, new_name))
            overrides += ["--" + suffix.lower(), f"../{new_name}/{new_name}.csproj"]

    existing = {p: p.read_bytes() for p in app.rglob("*") if p.is_file() and p.suffix != ".slnx"}
    before = solution(app)
    args = ("oahu-host", "-n", name, "--platform", key, *overrides)
    new(app, *args)
    folder = app / f"{name}.{host}"
    require(solution(app) == before | {f"{folder.name}/{folder.name}.csproj"}, solution(app))
    require(all(p.read_bytes() == content for p, content in existing.items()), "Existing files changed")
    startup = folder / "Startup.cs"
    require("Counter" not in startup.read_text(), startup)
    startup.write_text(startup.read_text() + "\n// Local edit\n")
    new(app, *args, failure="--force")
    require("// Local edit" in startup.read_text(), "Second creation overwrote edits")
    if key not in NATIVE:
        return

    build(app, folder, "-t:OahuGenerateNative")
    ext = "kt" if key == "android" else "swift"
    require(list((folder / "Screens").rglob(f"OrdersViewModelScreenProvider.{ext}")), folder)
    require(not list((folder / "Screens").rglob(f"OrdersViewModelScreen.{ext}")), "Unexpected screen stub")
    source = work / "Both" / f"Both.{host}"
    for path in (source / "Startup.cs", next(source.rglob(f"CounterViewModelScreen.{ext}"))):
        dest = folder / str(path.relative_to(source)).replace("Counter", "Orders")
        text = path.read_text().replace("Counter", "Orders").replace("@Both", "@" + name)
        dest.write_text(text.replace("appboth", "app" + name.lower()))
    build(app, folder)


def check(work, package, feed):
    global HIVE, VERSION
    HIVE = work / "hive"
    os.environ.update(NUGET_PACKAGES=str(work / "packages"), NUGET_HTTP_CACHE_PATH=str(work / "http"),
                      DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
    with zipfile.ZipFile(package) as archive:
        props = ET.fromstring(archive.read("content/oahu-app/Directory.Build.props"))
        VERSION = props.findtext(".//OahuVersion")
        require(VERSION and "__" not in VERSION, VERSION)
        for file in archive.namelist():
            require(not set(Path(file).parts).intersection({"bin", "obj", ".gradle", ".idea", "local.properties",
                    "oahu.local.properties", "Generated", "generated"}), file)
    if feed:
        config = ET.parse(ROOT / "NuGet.config")
        ET.SubElement(config.find("packageSources"), "add", key="local", value=str(feed))
        source = ET.SubElement(config.find("packageSourceMapping"), "packageSource", key="local")
        ET.SubElement(source, "package", pattern="AdamE.Oahu*")
        config.write(work / "NuGet.config", encoding="utf-8")
    run(work, "dotnet", "new", "install", str(package), "--debug:custom-hive", str(HIVE))
    structure(work)
    both = generate(work, "Both", "ios", "android")
    run(both, "dotnet", "test", "--project", "Both.Tests")
    check_restore(both)
    for key in HOSTS:
        if key in NATIVE:
            missing_reference(work, key)
            native(work, key)
        for moved in (False, True):
            add_host(work, key, moved)
    print("PASS templates", *NATIVE)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("package", type=Path)
    parser.add_argument("--feed", type=Path)
    parser.add_argument("--native", choices=HOSTS, nargs="+", default=[])
    args = parser.parse_args()
    NATIVE = args.native
    with tempfile.TemporaryDirectory(prefix="oahu-templates-") as root:
        check(Path(root).resolve(), args.package.resolve(), args.feed.resolve() if args.feed else None)

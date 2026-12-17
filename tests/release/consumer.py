"""Build the guide examples or a phone build from an isolated candidate feed."""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
from zipfile import ZipFile

from candidate import ROOT, CORE, BUILD, digest, require, validate_version, verify

SAMPLE = ROOT / "samples/ReferenceApp"
ANDROID_ID = "com.adamessenmacher.referenceapp"


def guide(platform, app, version):
    page = ROOT / f"docs/getting-started-{platform.lower()}.md"
    text = page.read_text()
    source, = re.findall(r"\x60{3}csharp\n(.*?)\x60{3}", text, re.S)
    for relative in re.findall(r"\]\(\.\./samples/ReferenceApp/([^)]+)\)", text):
        src = SAMPLE / relative
        dst = app / relative
        dst.parent.mkdir(parents=True, exist_ok=True)
        if src.is_dir():
            shutil.copytree(src, dst)
        else:
            shutil.copy2(src, dst)
    if platform == "Testing":
        (app / "Check.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup><PackageReference Include="AdamE.Oahu.Testing" Version="{version}" /></ItemGroup>
</Project>""")
        (app / "Program.cs").write_text(source)
        return
    project = app / platform / "ReferenceApp.csproj"
    project.write_text(re.sub(r' *<Compile Include="\.\./Shared/.*\n', '', project.read_text()))
    props = app / "Directory.Build.props"
    props.write_text(props.read_text().replace("0.0.0-local", version))
    (project.parent / ("Main.cs" if platform == "iOS" else "MainActivity.cs")).write_text(source)


def isolated(app, feed, platform, version):
    names = [CORE, CORE + "." + platform]
    if platform != "Testing":
        names.append(BUILD)
    candidate = mapping = ""
    if feed:
        local = app.parent / "feed"
        local.mkdir()
        for name in names:
            shutil.copy2(feed / f"{name}.{version}.nupkg", local)
        candidate = '<add key="candidate" value="../feed"/>'
        mapping = '<packageSource key="candidate"><package pattern="AdamE.Oahu*"/></packageSource>'
    (app / "NuGet.config").write_text(f"""<configuration>
  <packageSources><clear/>{candidate}<add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources>
  <packageSourceMapping><clear/>{mapping}<packageSource key="nuget.org"><package pattern="*"/></packageSource></packageSourceMapping>
</configuration>""")
    cache = app.parent / "packages"
    os.environ["NUGET_PACKAGES"] = str(cache)
    os.environ["NUGET_HTTP_CACHE_PATH"] = str(app.parent / "http")
    return {name: cache / name.lower() / version / f"{name.lower()}.{version}.nupkg" for name in names}


def check_restore(app, packages, feed, version):
    # Only the application's own projects and the isolated NuGet cache may supply Oahu.
    restores = list(app.rglob("project.assets.json"))
    require(restores, "Missing restore results")
    for assets in restores:
        project = json.loads(assets.read_text())
        for entry, library in project["libraries"].items():
            name, number = entry.split("/", 1)
            if name.lower().startswith(CORE.lower()):
                require(name in packages and number == version and library["type"] == "package",
                        f"Unexpected Oahu reference {entry} in {assets}")
        for reference in project["project"]["restore"]["frameworks"].values():
            for path in reference.get("projectReferences", {}):
                require(Path(path).resolve().is_relative_to(app), f"External project {path}")
    for name, path in packages.items():
        require(path.is_file(), f"Did not restore {name} {version}")
        if feed:
            require(digest(path) == digest(feed / f"{name}.{version}.nupkg"), f"Wrong bytes for {name}")


def android_publish(app, version):
    subprocess.run(["dotnet", "publish", "Android", "-r", "android-arm64", "-c", "Release",
                    "-p:OahuVersion=" + version, "-p:PublishTrimmed=true", "-p:PublishReadyToRun=true",
                    "-p:TrimMode=partial", "-p:PublishAot=false"], cwd=app, check=True)
    output = app / "Android/bin/Release/net11.0-android/android-arm64/publish"
    for ext in ("apk", "aab"):
        path = output / f"{ANDROID_ID}-Signed.{ext}"
        with ZipFile(path) as archive:
            require(any("lib/arm64-v8a/" in name and name.endswith(".so") for name in archive.namelist()),
                    f"No ARM64 runtime in {path}")
            dex = [archive.read(name) for name in archive.namelist() if name.endswith(".dex")]
            for symbol in (b"CounterViewModelScreenKt", b"CounterViewModel;", b"OahuMountKt"):
                require(any(symbol in data for data in dex), f"Missing {symbol!r} in {path}")
    return output / f"{ANDROID_ID}-Signed.apk"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("platform", choices=["Testing", "Android", "iOS"])
    parser.add_argument("version")
    parser.add_argument("--feed", type=Path, help="Omit for a public NuGet.org installation")
    parser.add_argument("--gallery", action="store_true", help="Build the full reference app")
    parser.add_argument("--output", type=Path, help="Copy the guide simulator app or x64 APK here")
    parser.add_argument("--device", help="Local device identifier, never an emulator")
    parser.add_argument("--digest", help="Approved SHA-256 of manifest.json")
    args = parser.parse_args()
    platform, version = args.platform, args.version
    validate_version(version)
    if args.device:
        require(args.gallery and args.feed and args.digest and platform != "Testing", "Supply --gallery --feed --digest")
        manifest = verify(args.feed, args.digest)
        require(manifest["version"] == version and manifest["commit"] == subprocess.check_output(
            ["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip(), "Check out the exact candidate revision")
        require(not subprocess.check_output(["git", "status", "--porcelain", "--", "samples/ReferenceApp"], cwd=ROOT),
                "Use an unmodified sample")
    app = Path(tempfile.mkdtemp()).resolve() / "app"
    print("Independent consumer", app, flush=True)
    if args.gallery:
        require(platform != "Testing", "Testing uses a standalone consumer")
        paths = subprocess.check_output(["git", "ls-files", "-z", platform, "Shared", "Contracts",
                                         "Directory.Build.props"], cwd=SAMPLE, text=True)
        for relative in paths.strip("\0").split("\0"):
            (app / relative).parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(SAMPLE / relative, app / relative)
    else:
        guide(platform, app, version)
    packages = isolated(app, args.feed, platform, version)
    if platform == "Testing":
        subprocess.run(["dotnet", "run", "-c", "Release"], cwd=app, check=True)
    elif platform == "Android":
        product = android_publish(app, version)
    else:
        rid = "ios-arm64" if args.device else "iossimulator-arm64"
        command = ["dotnet", "publish" if args.device else "build", "iOS", "-c", "Release",
                   "-r", rid, "-p:OahuVersion=" + version]
        if args.device:
            command.extend(["-p:EnableCodeSigning=true", "-p:BuildIpa=false"])
            for key in ("CodesignKey", "CodesignProvision", "ApplicationId"):
                if key in os.environ:
                    command.append(f"-p:{key}={os.environ[key]}")
        subprocess.run(command, cwd=app, check=True)
        product = app / "iOS/bin/Release/net11.0-ios" / rid / "ReferenceApp.app"
        require((product / "ReferenceApp").is_file(), "No iOS executable")
    check_restore(app, packages, args.feed, version)
    if args.output:
        require(not args.device and not args.gallery and platform != "Testing", "Expected a guide app")
        if platform == "Android":
            subprocess.run(["dotnet", "build", "Android", "-c", "Release", "-r", "android-x64"], cwd=app, check=True)
            check_restore(app, packages, args.feed, version)
            apk = app / "Android/bin/Release/net11.0-android/android-x64" / f"{ANDROID_ID}-Signed.apk"
            shutil.copy2(apk, args.output)
        else:
            shutil.copytree(product, args.output, symlinks=True)
    if args.device and platform == "Android":
        device = ["adb", "-s", args.device]
        require(not args.device.startswith("emulator-") and
                subprocess.check_output(device + ["shell", "getprop", "ro.kernel.qemu"], text=True).strip() != "1",
                "Select an Android phone")
        subprocess.run(device + ["install", "-r", product], check=True)
        activity = subprocess.check_output(device + ["shell", "cmd", "package", "resolve-activity", "--brief",
                                                   ANDROID_ID], text=True).splitlines()[-1]
        require(activity.startswith(ANDROID_ID + "/"), "Missing Android launcher activity")
        subprocess.run(device + ["shell", "am", "start", "-W", "-a", "android.intent.action.MAIN",
                                 "-c", "android.intent.category.LAUNCHER", "-n", activity], check=True)
    elif args.device:
        subprocess.run(["xcrun", "devicectl", "device", "install", "app", "--device", args.device, product], check=True)
        subprocess.run(["xcrun", "devicectl", "device", "process", "launch", "--device", args.device,
                        os.environ.get("ApplicationId", "com.adamessenmacher.oahu.referenceapp")], check=True)
    print("PASS", platform, "gallery" if args.gallery else "guide", version)


if __name__ == "__main__":
    main()

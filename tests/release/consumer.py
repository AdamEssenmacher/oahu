"""Build the guide examples or a phone build from an isolated candidate feed."""
import argparse
import json
import os
import plistlib
from pathlib import Path
import re
import shlex
import shutil
import subprocess
import tempfile
from zipfile import ZipFile

from candidate import ROOT, CORE, BUILD, digest, require, validate_version, verify

SAMPLE = ROOT / "samples/ReferenceApp"
ANDROID_ID = "com.adamessenmacher.referenceapp"


def guide_commands(text, platform, version):
    # Only execute the documented dotnet commands. Device installation is tested separately.
    commands = [shlex.split(line) for block in re.findall(r"\x60{3}sh\n(.*?)\x60{3}", text, re.S)
                for line in block.splitlines() if line.strip().startswith("dotnet ")]
    expected = {
        "Testing": ["dotnet new console -f net11.0", f"dotnet add package AdamE.Oahu.Testing --version {version}",
                    "dotnet run -c Release"],
        "Android": ["dotnet publish Android -c Release -r android-arm64"],
        "iOS": ["dotnet build iOS -c Release -r iossimulator-arm64",
                "dotnet publish iOS -c Release -r ios-arm64 -p:EnableCodeSigning=false -p:BuildIpa=false"],
    }
    require(commands == [cmd.split() for cmd in expected[platform]], f"Check {platform} guide commands and version")
    if platform != "Testing":
        defaults = re.findall(r"(?:Set|Change) the default \x60OahuVersion\x60 to \x60([^\x60]+)\x60", text)
        require(defaults == [version], f"Check {platform} guide OahuVersion against {version}")
    return commands


def set_default(props, version):
    text, count = re.subn(r'(<OahuVersion\b[^>]*>)0\.0\.0-local(</OahuVersion>)',
                          rf'\g<1>{version}\g<2>', props.read_text())
    require(count == 1, "Expected one OahuVersion default of 0.0.0-local")
    props.write_text(text)


def guide(platform, app, version):
    page = ROOT / f"docs/getting-started-{platform.lower()}.md"
    text = page.read_text()
    commands = guide_commands(text, platform, version)
    if platform == "Testing":
        for command in commands[:2]:
            subprocess.run(command, cwd=app, check=True)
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
        (app / "Program.cs").write_text(source)
        return commands[2:]
    if platform == "iOS":
        plist = app / "iOS/Info.plist"
        info = plistlib.loads(plist.read_bytes())
        info.pop("CFBundleURLTypes", None)
        plist.write_bytes(plistlib.dumps(info))
    project = app / platform / "ReferenceApp.csproj"
    project.write_text(re.sub(r' *<Compile Include="\.\./Shared/.*\n', '', project.read_text()))
    set_default(app / "Directory.Build.props", version)
    (project.parent / ("Main.cs" if platform == "iOS" else "MainActivity.cs")).write_text(source)
    return commands


def approved_feed(feed, expected, version):
    require(bool(feed) == bool(expected), "Supply both --feed and --digest or neither")
    if not feed:
        return None
    manifest = verify(feed, expected)
    require(manifest["version"] == version, "Candidate version mismatch")
    return manifest


def check_bytes(path, manifest, name, version):
    require(path.is_file(), f"Did not restore {name} {version}")
    if manifest:
        approved = manifest["files"][f"{name}.{version}.nupkg"]["sha256"]
        require(digest(path) == approved, f"Wrong bytes for {name}")


def isolated(app, feed, platform, version, manifest):
    names = [CORE, CORE + "." + platform]
    if platform != "Testing":
        names.append(BUILD)
    candidate = mapping = ""
    if feed:
        local = app.parent / "feed"
        local.mkdir()
        for name in names:
            copied = shutil.copy2(feed / f"{name}.{version}.nupkg", local)
            check_bytes(Path(copied), manifest, name, version)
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


def check_restore(app, packages, manifest, version):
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
        check_bytes(path, manifest, name, version)


def android_product(app):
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


def install_android(serial, product):
    device = ["adb", "-s", serial]

    def shell(*args):
        return subprocess.check_output(device + ["shell", *args], text=True).strip()

    require(not serial.startswith("emulator-") and
            all(shell("getprop", key) != "1" for key in ("ro.kernel.qemu", "ro.boot.qemu")) and
            shell("getprop", "ro.hardware").lower() not in ("ranchu", "goldfish"), "Select an Android phone")
    subprocess.run(device + ["install", "-r", product], check=True)
    activity = shell("cmd", "package", "resolve-activity", "--brief", ANDROID_ID).splitlines()[-1]
    require(activity.startswith(ANDROID_ID + "/"), "Missing Android launcher activity")
    result = shell("am", "start", "-W", "-a", "android.intent.action.MAIN",
                   "-c", "android.intent.category.LAUNCHER", "-n", activity)
    require(re.search(r"^Status:\s*ok\s*$", result, re.MULTILINE), f"Android launch failed: {result}")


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
    manifest = approved_feed(args.feed, args.digest, version)
    if args.device:
        require(args.gallery and args.feed and args.digest and platform != "Testing", "Supply --gallery --feed --digest")
        require(manifest["commit"] == subprocess.check_output(
            ["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip(), "Check out the exact candidate revision")
        require(not subprocess.check_output(["git", "status", "--porcelain", "--", "samples/ReferenceApp"], cwd=ROOT),
                "Use an unmodified sample")
    app = Path(tempfile.mkdtemp()).resolve() / "app"
    print("Independent consumer", app, flush=True)
    app.mkdir()
    packages = isolated(app, args.feed, platform, version, manifest)
    if args.gallery:
        require(platform != "Testing", "Testing uses a standalone consumer")
        paths = subprocess.check_output(["git", "ls-files", "-z", platform, "Shared", "Contracts",
                                         "Directory.Build.props"], cwd=SAMPLE, text=True)
        for relative in paths.strip("\0").split("\0"):
            (app / relative).parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(SAMPLE / relative, app / relative)
        if platform == "Android":
            subprocess.run(["dotnet", "publish", "Android", "-c", "Release", "-r", "android-arm64",
                            "-p:OahuVersion=" + version], cwd=app, check=True)
    else:
        for command in guide(platform, app, version):
            subprocess.run(command, cwd=app, check=True)
        if platform == "iOS":
            native = app / "iOS/obj/Release/net11.0-ios/ios-arm64/native/ReferenceApp.o"
            require(native.is_file() and native.stat().st_size, "Missing Native AOT output")
    if platform == "Android":
        product = android_product(app)
    elif platform == "iOS":
        rid = "ios-arm64" if args.device else "iossimulator-arm64"
        if args.gallery:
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
    check_restore(app, packages, manifest, version)
    if args.output:
        require(not args.device and not args.gallery and platform != "Testing", "Expected a guide app")
        if platform == "Android":
            subprocess.run(["dotnet", "build", "Android", "-c", "Release", "-r", "android-x64"], cwd=app, check=True)
            check_restore(app, packages, manifest, version)
            apk = app / "Android/bin/Release/net11.0-android/android-x64" / f"{ANDROID_ID}-Signed.apk"
            shutil.copy2(apk, args.output)
        else:
            shutil.copytree(product, args.output, symlinks=True)
    if args.device and platform == "Android":
        install_android(args.device, product)
    elif args.device:
        subprocess.run(["xcrun", "devicectl", "device", "install", "app", "--device", args.device, product], check=True)
        subprocess.run(["xcrun", "devicectl", "device", "process", "launch", "--device", args.device,
                        os.environ.get("ApplicationId", "com.adamessenmacher.oahu.referenceapp")], check=True)
    print("PASS", platform, "gallery" if args.gallery else "guide", version)


if __name__ == "__main__":
    main()

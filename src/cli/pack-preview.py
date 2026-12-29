"""Build the local CLI evaluation ZIP. Never pushes packages or changes tool manifests."""
import argparse
import hashlib
from pathlib import Path
import re
import subprocess
from tempfile import TemporaryDirectory
from xml.etree import ElementTree
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parents[2]
DEFAULT_VERSION = "0.1.0-cli.8"
PROJECTS = {
    "AdamE.Oahu": "core",
    "AdamE.Oahu.Testing": "testing",
    "AdamE.Oahu.Build": "build",
    "AdamE.Oahu.Android": "android",
    "AdamE.Oahu.iOS": "ios",
    "AdamE.Oahu.Cli": "cli",
}
TEMPLATES = "AdamE.Oahu.Templates"
# Templates live on their own branch. Use an explicit revision so another worktree cannot affect a pack.
TEMPLATE_REF = "209f4e0afba38100244f54df6f1707cacb5395c8"


def run(*cmd):
    subprocess.run(cmd, cwd=ROOT, check=True)


def build(work, version, template_ref):
    source = work / "templates"
    source.mkdir()
    archive = work / "source.tar"
    run("git", "archive", "--output", archive, template_ref, "src/templates", "samples/ReferenceApp",
        "templates", "Directory.Build.props", "Directory.Packages.props", "global.json", "NuGet.config",
        "icon.png", "README.md")
    run("tar", "-xf", archive, "-C", source)
    frameworks = work / "frameworks"
    run("src/swift/build-xcframeworks.sh", frameworks, version)
    packages = work / "packages"
    for name, area in PROJECTS.items():
        run("dotnet", "pack", ROOT / "src" / area / name, "-c", "Release", "-o", packages / "feed",
            "-p:Version=" + version, "-p:OahuXCFrameworksFolder=" + str(frameworks))
    run("dotnet", "pack", source / "src/templates" / TEMPLATES, "-c", "Release", "-o", packages,
        "-p:Version=" + version, "-p:OahuVersion=" + version)
    return packages


def contents(packages, version):
    # Allow only the expected artifacts. Ignore symbol packages and older previews in the input feed.
    files = {}
    for name in [*PROJECTS, TEMPLATES]:
        relative = ("" if name == TEMPLATES else "feed/") + f"{name}.{version}.nupkg"
        path = packages / relative
        with ZipFile(path) as package:
            root = ElementTree.fromstring(package.read(name + ".nuspec"))
            if root.findtext(".//{*}id") != name or root.findtext(".//{*}version") != version or package.testzip():
                raise ValueError(f"Invalid package or mismatched identity: {path}")
            if name == TEMPLATES:
                props = ElementTree.fromstring(package.read("content/oahu-app/Directory.Build.props"))
                if props.findtext(".//OahuVersion") != version:
                    raise ValueError("The app template must pin the versions in this feed.")
            if name == "AdamE.Oahu.Cli":
                files_in_tool = {Path(p).name for p in package.namelist()}
                if not {"AdamE.Oahu.Build.dll", "DotnetToolSettings.xml", "NuGet.Versioning.dll"} <= files_in_tool:
                    raise ValueError("Missing tool dependency or settings.")
        files[relative] = path.read_bytes()

    for guide in ("cli", "cli-init-ios", "cli-init-android", "getting-started-ios", "getting-started-android",
                  "diagnostics", "previews"):
        text = (ROOT / f"docs/{guide}.md").read_text(encoding="utf-8")
        files[f"docs/{guide}.md"] = text.replace(DEFAULT_VERSION, version).encode()
    evaluation = ROOT / "src/cli/preview"
    files["README.md"] = (evaluation / "README.md").read_text(encoding="utf-8").replace("@VERSION@", version).encode()
    files["NuGet.config"] = (evaluation / "NuGet.config").read_bytes()
    files["SHA256SUMS"] = "".join(f"{hashlib.sha256(data).hexdigest()}  {name}\n"
                                  for name, data in sorted(files.items())).encode()
    return files


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", default=DEFAULT_VERSION)
    parser.add_argument("--output", type=Path, default=ROOT / "artifacts/cli")
    inputs = parser.add_mutually_exclusive_group()
    inputs.add_argument("--templates-ref", default=TEMPLATE_REF, help="Trusted local Git revision with the templates")
    inputs.add_argument("--packages", type=Path, help="Reuse tested nupkgs from an extracted distribution")
    args = parser.parse_args()
    if not re.fullmatch(r"\d+\.\d+\.\d+-cli\.\d+", args.version):
        parser.error("Expected a local preview version such as 0.1.0-cli.8")
    args.output.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(prefix="oahu-pack-") as tmp:
        packages = args.packages or build(Path(tmp), args.version, args.templates_ref)
        files = contents(packages, args.version)
        dest = args.output / f"OAHU-{args.version}.zip"
        with TemporaryDirectory(dir=args.output) as staging:
            packed = Path(staging) / dest.name
            with ZipFile(packed, "w", compression=ZIP_DEFLATED) as archive:
                for name, data in sorted(files.items()):
                    archive.writestr(name, data)
            packed.replace(dest)
    print(dest)


if __name__ == "__main__":
    main()

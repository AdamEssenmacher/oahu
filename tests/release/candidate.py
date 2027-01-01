"""Create and verify the exact feed used for package-only consumer builds."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from xml.etree import ElementTree
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[2]
CORE = "AdamE.Oahu"
BUILD = CORE + ".Build"
IDS = (CORE, BUILD, CORE + ".Testing", CORE + ".iOS", CORE + ".Android")
REPO = "https://github.com/AdamEssenmacher/oahu"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def validate_version(version):
    require(re.fullmatch(r"(?:0|[1-9]\d*)(?:\.(?:0|[1-9]\d*)){2}-preview\.[1-9]\d*", version, re.ASCII),
            "Expected a preview version such as 0.1.0-preview.1")


def inventory(version):
    validate_version(version)
    return {f"{name}.{version}.{ext}": name for name in IDS for ext in ("nupkg", "snupkg")
            if ext != "snupkg" or name != BUILD}


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def inspect(path, name, version, commit):
    with ZipFile(path) as package:
        files = set(package.namelist())
        require(len(files) == len(package.namelist()) and package.testzip() is None,
                f"Corrupt or duplicate entries in {path}")
        metadata = ElementTree.fromstring(package.read(name + ".nuspec")).find("{*}metadata")
        require(metadata.findtext("{*}id") == name and metadata.findtext("{*}version") == version,
                f"Wrong package identity in {path}")
        repo = metadata.find("{*}repository")
        require(repo is not None and repo.get("url") == REPO and repo.get("commit") == commit,
                f"Wrong source revision in {path}")
        if path.suffix == ".snupkg":
            pdb, = (f for f in files if f.endswith(".pdb"))
            require(pdb.startswith("lib/") and pdb.endswith("/" + name + ".pdb")
                    and all(f.endswith((".pdb", ".nuspec", ".xml", ".psmdcp", ".rels")) for f in files),
                    f"Invalid portable symbol package {path}")
            subprocess.run(["dotnet", "run", "--file", ROOT / "tests/release/VerifySymbols.cs",
                            "--", path.resolve(), pdb], cwd=ROOT, check=True, stdout=sys.stderr)
            return
        require(package.read("README.md") == (ROOT / "README.md").read_bytes(), f"Stale README in {path}")
        require(metadata.findtext("{*}license") == "MIT" and metadata.findtext("{*}readme") == "README.md"
                and package.read("README.md").strip() and metadata.findtext("{*}authors") == "Adam Essenmacher",
                f"Missing package metadata in {path}")
        deps = [(d.get("id"), d.get("version")) for d in metadata.findall(".//{*}dependency")
                if d.get("id").startswith(CORE)]
        require(deps == ([] if name in (CORE, BUILD) else [(CORE, version)]),
                f"Incorrect Oahu dependencies in {path}: {deps}")
        if name != BUILD:
            assembly, = (f for f in files if f.startswith("lib/") and f.endswith("/" + name + ".dll"))
            ElementTree.fromstring(package.read(assembly[:-4] + ".xml"))


def files(feed, version, commit):
    require(re.fullmatch("[a-f0-9]{40}", commit), "Expected a full Git revision")
    expected = inventory(version)
    found = {p.name for p in feed.iterdir()} - {"manifest.json"}
    require(found == set(expected), f"Unexpected or missing artifacts: {sorted(found ^ set(expected))}")
    result = {}
    for filename, name in expected.items():
        path = feed / filename
        require(path.is_file() and not path.is_symlink(), f"Invalid artifact {path}")
        inspect(path, name, version, commit)
        result[filename] = {"sha256": digest(path), "bytes": path.stat().st_size}
    return result


def verify(feed, expected):
    path = feed / "manifest.json"
    data = path.read_bytes()
    require(hashlib.sha256(data).hexdigest() == expected, "Manifest digest mismatch")
    manifest = json.loads(data)
    require(manifest["files"] == files(feed, manifest["version"], manifest["commit"]),
            "Candidate contents changed")
    return manifest


def create(feed, version, commit, tools):
    entries = files(feed, version, commit)
    subprocess.run([sys.executable, ROOT / "tests/release/check_packages.py", feed, "--release"], check=True)
    for platform in ("ios", "android"):
        name, = [n for n in IDS if n.lower().endswith("." + platform)]
        subprocess.run([sys.executable, ROOT / "tests" / platform / "package/check_package.py",
                        feed / f"{name}.{version}.nupkg"], check=True)
    manifest = dict(version=version, commit=commit, files=entries, toolchains=tools,
                    run=os.environ.get("GITHUB_RUN_ID", "local"), attempt=os.environ.get("GITHUB_RUN_ATTEMPT", "1"))
    path = feed / "manifest.json"
    path.write_text(json.dumps(manifest, indent=2, sort_keys=True) + "\n")
    print("Candidate manifest SHA-256", digest(path))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("feed", type=Path)
    commands = parser.add_subparsers(dest="command", required=True)
    build = commands.add_parser("create")
    build.add_argument("version")
    build.add_argument("commit")
    build.add_argument("tools", nargs="+", type=Path)
    commands.add_parser("verify").add_argument("digest")
    args = parser.parse_args()
    if args.command == "create":
        create(args.feed, args.version, args.commit, {p.stem: p.read_text().strip() for p in args.tools})
    else:
        print(verify(args.feed, args.digest)["version"])

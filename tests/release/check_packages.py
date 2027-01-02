"""Shared package checks for CI and release candidates."""
import json
import sys
from pathlib import Path
from xml.etree import ElementTree
from zipfile import ZipFile

missing_ids = {"AdamE.Oahu", "AdamE.Oahu.Build", "AdamE.Oahu.Testing"}
errors = []
for package in sorted(Path(sys.argv[1]).glob("*.nupkg")):
    with ZipFile(package) as archive:
        (manifest,) = [name for name in archive.namelist() if "/" not in name and name.endswith(".nuspec")]
        nuspec = ElementTree.fromstring(archive.read(manifest))
        package_id = nuspec.findtext("{*}metadata/{*}id")
        missing_ids.discard(package_id)
        # Restore ignores a dependency's exclude today, so only the manifest shows the core's assets held back.
        if package_id == "AdamE.Oahu.Testing":
            core = nuspec.findall(".//{*}dependencies//{*}dependency[@id='AdamE.Oahu']")
            if not core:
                errors.append(f"No AdamE.Oahu dependency in {package.name}")
            for dependency in core:
                if "exclude" in dependency.attrib or dependency.get("include", "All").lower() != "all":
                    errors.append(
                        f"The AdamE.Oahu dependency in {package.name} restricts its assets "
                        f"(include={dependency.get('include')!r}, exclude={dependency.get('exclude')!r}), "
                        "so a test project may lose the core's analyzer, generator and build props")
        if package_id == "AdamE.Oahu" and "analyzers/dotnet/cs/AdamE.Oahu.Analyzers.dll" not in archive.namelist():
            errors.append(f"No contract analyzer in {package.name}")
        if package_id == "AdamE.Oahu" and "buildTransitive/AdamE.Oahu.props" not in archive.namelist():
            errors.append(f"No contract analyzer source metadata in {package.name}")
        # The web host brings the build check that refuses WebAssembly threads, and the core with all its assets.
        if package_id == "AdamE.Oahu.Web":
            for name in ["lib/net11.0/AdamE.Oahu.Web.dll", "lib/net11.0/AdamE.Oahu.Web.xml",
                         "buildTransitive/AdamE.Oahu.Web.targets"]:
                if name not in archive.namelist():
                    errors.append(f"Missing {name} in {package.name}")
            core = nuspec.findall(".//{*}dependencies//{*}dependency[@id='AdamE.Oahu']")
            if not core:
                errors.append(f"No AdamE.Oahu dependency in {package.name}")
            for dependency in core:
                excluded = dependency.get("exclude", "").lower().replace(" ", "").split(",")
                if any(asset in excluded for asset in ["analyzers", "build", "buildtransitive", "compile", "runtime"]):
                    errors.append(
                        f"The AdamE.Oahu dependency in {package.name} excludes {dependency.get('exclude')!r}, "
                        "so an app may lose the core's analyzer, generator and build props")
        if package_id == "AdamE.Oahu":
            docs_path = "lib/net11.0/AdamE.Oahu.xml"
            if docs_path not in archive.namelist():
                errors.append(f"Missing {docs_path} in {package.name}")
            else:
                xml = ElementTree.fromstring(archive.read(docs_path))
                remarks = xml.find(".//member[@name='T:AdamE.Oahu.IOahuKeyed']/remarks")
                if remarks is None or "OAHU037" not in "".join(remarks.itertext()):
                    errors.append(f"IOahuKeyed remarks missing the row diagnostic in {package.name}")
        # The build package is targets and two tools, the generator and the preview runner: no library, no
        # dependency, and tools that run on .NET 11, or on the lowest later major version when 11 is missing.
        # Their symbols are embedded in the tools, as a symbol package holds lib/'s.
        if package_id == "AdamE.Oahu.Build":
            names = archive.namelist()
            tool = "tools/net11.0/any/"
            for name in ["AdamE.Oahu.Build.dll", "AdamE.Oahu.Build.deps.json", "AdamE.Oahu.Build.runtimeconfig.json",
                         "AdamE.Oahu.Build.PreviewRunner.dll", "AdamE.Oahu.Build.PreviewRunner.runtimeconfig.json"]:
                if tool + name not in names:
                    errors.append(f"Missing {tool}{name} in {package.name}")
            for name in ["buildTransitive/AdamE.Oahu.Build.props", "buildTransitive/AdamE.Oahu.Build.targets",
                         "buildTransitive/AdamE.Oahu.Build.Kotlin.targets", "buildTransitive/oahu-gradle.init.gradle.kts",
                         "buildTransitive/AdamE.Oahu.Build.Swift.targets", "buildTransitive/oahu-swift-build.sh",
                         "buildTransitive/oahu-swift-links.sh"]:
                if name not in names:
                    errors.append(f"Missing {name} in {package.name}")
            if any(name.startswith(("lib/", "ref/")) for name in names):
                errors.append(f"A library in {package.name}, whose tool no project should reference")
            if nuspec.find(".//{*}dependencies") is not None:
                errors.append(f"Dependencies in {package.name}, which an app would get with the build targets")
            if nuspec.findtext("{*}metadata/{*}developmentDependency") != "true":
                errors.append(f"{package.name} is not a development dependency, so an app's dependents would get it")
            for config in ["AdamE.Oahu.Build.runtimeconfig.json", "AdamE.Oahu.Build.PreviewRunner.runtimeconfig.json"]:
                if tool + config in names:
                    runtime = json.loads(archive.read(tool + config))
                    if runtime["runtimeOptions"].get("rollForward") != "Major":
                        errors.append(f"The tool of {config} in {package.name} does not roll forward to a newer major .NET")
            continue
    if not package.with_suffix(".snupkg").is_file():
        errors.append(f"No symbol package for {package.name}")

for package_id in sorted(missing_ids):
    errors.append(f"No package for {package_id}")
for error in errors:
    print(f"::error::{error}")
raise SystemExit(bool(errors))

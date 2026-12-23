"""Checks the AdamE.Oahu.Blazor package: every file it holds, its dependencies, and that it has a symbol package.

An app that references only this package gets the core's analyzer and generator through the dependency on the core, so
that dependency must hold back none of the core's assets. Restore ignores a dependency's exclude today, so only the
manifest shows it.

Usage: python3 check_package.py PATH/TO/AdamE.Oahu.Blazor.<version>.nupkg
"""

import sys
import zipfile
from pathlib import Path
from xml.etree import ElementTree

ID = "AdamE.Oahu.Blazor"
FILES = {
    "README.md",
    f"buildTransitive/{ID}.targets",
    f"lib/net11.0/{ID}.dll",
    f"lib/net11.0/{ID}.xml",
}
# What NuGet itself writes into every package.
NUGET_FILES = ("[Content_Types].xml", "_rels/", "package/")


def check(path):
    errors = []
    with zipfile.ZipFile(path) as package:
        names = {name for name in package.namelist() if not name.startswith(NUGET_FILES)} - {f"{ID}.nuspec"}
        errors += [f"Missing {name}." for name in sorted(FILES - names)]
        errors += [f"Unexpected {name}." for name in sorted(names - FILES)]
        metadata = ElementTree.fromstring(package.read(f"{ID}.nuspec")).find("{*}metadata")
        version = metadata.findtext("{*}version")
        if metadata.findtext("{*}id") != ID:
            errors.append(f"The package id is {metadata.findtext('{*}id')!r}, not {ID!r}.")
        for name, value in (("license", "MIT"), ("readme", "README.md")):
            if metadata.findtext("{*}" + name) != value:
                errors.append(f"The {name} is {metadata.findtext('{*}' + name)!r}, not {value!r}.")
        if "Blazor" not in metadata.findtext("{*}description", ""):
            errors.append("The description does not name Blazor.")
        dependencies = {dependency.get("id"): dependency for dependency in metadata.iterfind(".//{*}dependency")}
        # Another package is one more that every app gets, so adding it is a decision.
        if set(dependencies) != {"AdamE.Oahu", "Microsoft.AspNetCore.Components"}:
            errors.append(f"The dependencies are {sorted(dependencies)}.")
        core = dependencies.get("AdamE.Oahu")
        if core is not None:
            if core.get("version") != version:
                errors.append(f"The package is {version} and depends on AdamE.Oahu {core.get('version')}.")
            if "exclude" in core.attrib or core.get("include", "All").lower() != "all":
                errors.append(f"The AdamE.Oahu dependency restricts its assets ({core.attrib}), so an app may lose the "
                              "core's analyzer, generator and build props.")
    symbols = Path(path).with_suffix(".snupkg")
    if not symbols.is_file():
        errors.append(f"No symbol package {symbols.name}.")
    else:
        with zipfile.ZipFile(symbols) as package:
            if f"lib/net11.0/{ID}.pdb" not in package.namelist():
                errors.append(f"No symbols in {symbols.name}.")
    return errors


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    problems = check(sys.argv[1])
    for problem in problems:
        print(f"::error::{problem}")
    if problems:
        sys.exit(1)
    print(f"PASS {Path(sys.argv[1]).name}")

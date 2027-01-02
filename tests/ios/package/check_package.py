"""Checks the AdamE.Oahu.iOS package: the host's assembly, the Swift runtime's two XCFrameworks with a device and a
simulator slice each, stamped with the package's version, the Swift sources of both packages without their tests, the
props that give AdamE.Oahu.Build's targets the frameworks' folder, and the targets that remove an app's copies of the
Swift frameworks before the SDK copies them in.

It reads the package alone, so it runs on any system with Python 3. With dotnet on the path it also extracts the
package and evaluates its props and targets, as an app's build imports them; without dotnet it says it skipped that.
A TMPDIR whose path holds %x or %s crashes `dotnet msbuild` itself (.NET 11 SDK), before it reads the props.

Usage: python3 check_package.py PATH/TO/AdamE.Oahu.iOS.<version>.nupkg
"""

import json
import os
import plistlib
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile
from xml.etree import ElementTree

MODULES = ("OahuRuntime", "OahuSwiftUI")
PROPS = "buildTransitive/AdamE.Oahu.iOS.props"
TARGETS = "buildTransitive/AdamE.Oahu.iOS.targets"
# What TARGETS imports from beside itself: the part the macOS host shares.
SHARED_TARGETS = "buildTransitive/AdamE.Oahu.Apple.targets"
# Each XCFramework's libraries: identifier, architectures and platform variant.
SLICES = {
    "ios-arm64": (("arm64",), None),
    "ios-arm64_x86_64-simulator": (("arm64", "x86_64"), "simulator"),
}
ROOT_FILES = {"[Content_Types].xml", "README.md", "icon.png"}
ROOT_FOLDERS = ("_rels/", "package/", "lib/", "buildTransitive/", "xcframeworks/", "swift/")
# The repository's SDK pin, which MSBuild, run outside the repository, would not find; absent from an exported copy.
GLOBAL_JSON = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "global.json")


def unexpected_files(names, manifest):
    return sorted(name for name in names if name != manifest and name not in ROOT_FILES
                  and not name.startswith(ROOT_FOLDERS))


def check_framework(package, names, module, bundle_version):
    errors = []
    root = f"xcframeworks/{module}.xcframework/"
    if root + "Info.plist" not in names:
        return [f"Missing {root}Info.plist."]
    libraries = plistlib.loads(package.read(root + "Info.plist")).get("AvailableLibraries", [])
    found = {
        library.get("LibraryIdentifier"): (tuple(sorted(library.get("SupportedArchitectures", []))),
                                           library.get("SupportedPlatformVariant"))
        for library in libraries
    }
    if found != SLICES:
        errors.append(f"{module}.xcframework has the slices {found}, not {SLICES}.")
    for library in libraries:
        identifier = library.get("LibraryIdentifier")
        framework = f"{root}{identifier}/{library.get('LibraryPath')}/"
        binary = framework + module
        if binary not in names:
            errors.append(f"Missing {binary}.")
        plist_path = framework + "Info.plist"
        if plist_path not in names:
            errors.append(f"Missing {plist_path}.")
        else:
            info = plistlib.loads(package.read(plist_path))
            if info.get("CFBundleIdentifier") != f"AdamE.Oahu.{module}":
                errors.append(f"{plist_path} has the bundle identifier {info.get('CFBundleIdentifier')!r}.")
            for key in ("CFBundleShortVersionString", "CFBundleVersion"):
                if info.get(key) != bundle_version:
                    errors.append(f"{plist_path} has the {key} {info.get(key)!r}, and the package {bundle_version!r}.")
        # A module interface for each architecture, and no binary module, which only the compiler that wrote it reads.
        suffix = "-simulator" if library.get("SupportedPlatformVariant") == "simulator" else ""
        for architecture in library.get("SupportedArchitectures", []):
            interface = f"{framework}Modules/{module}.swiftmodule/{architecture}-apple-ios{suffix}.swiftinterface"
            if interface not in names:
                errors.append(f"Missing {interface}.")
        if any(name.startswith(framework + "Modules/") and name.endswith(".swiftmodule") for name in names):
            errors.append(f"{framework} holds a binary module.")
        symbols = library.get("DebugSymbolsPath")
        if not symbols or not any(name.startswith(f"{root}{identifier}/{symbols}/{module}.framework.dSYM/")
                                  for name in names):
            errors.append(f"No dSYM for {module} in {identifier}.")
    return errors


def check_sources(names):
    errors = []
    for module in MODULES:
        root = f"swift/{module}/"
        if root + "Package.swift" not in names:
            errors.append(f"Missing {root}Package.swift.")
        if not any(name.startswith(f"{root}Sources/{module}/") and name.endswith(".swift") for name in names):
            errors.append(f"No Swift source in {root}Sources/{module}/.")
    # The tests read files of the checkout, so they stay there, and each manifest declares no test target without them.
    tests = sorted(name for name in names if name.startswith(tuple(f"swift/{module}/Tests/" for module in MODULES)))
    if tests:
        errors.append(f"The packages' tests were packed: {tests[:5]}")
    hidden = sorted(name for name in names if name.startswith("swift/")
                    and any(part.startswith(".") for part in name.split("/")))
    if hidden:
        errors.append(f"What tools leave in a package's folder was packed: {hidden[:5]}")
    others = sorted({name.split("/")[1] for name in names if name.startswith("swift/")} - set(MODULES))
    if others:
        errors.append(f"swift/ holds more than the two packages: {others}")
    return errors


def imports_shared_targets(targets):
    """Whether the targets file has an Import of the file beside it, by the property that names it: the property alone
    imports nothing."""
    project = ElementTree.fromstring(targets)
    return (any(element.get("Project") == "$(_OahuAppleTargets)" for element in project.iter("Import"))
            and any(element.text == "$(MSBuildThisFileDirectory)AdamE.Oahu.Apple.targets"
                    for element in project.iter("_OahuAppleTargets")))


def evaluate_build_files(package_path):
    """What the props and the targets give an app's build, as MSBuild evaluates them from the extracted package."""
    dotnet = shutil.which("dotnet")
    if dotnet is None:
        print("Skipped evaluating the props and targets: dotnet is not on the path.")
        return []
    # MSBuild runs in another folder, where a relative entry of PATH would name nothing.
    dotnet = os.path.abspath(dotnet)
    with tempfile.TemporaryDirectory() as temporary:
        # One folder down, so that the shared targets' path in the repository, three folders above the package's
        # buildTransitive, is in this new folder too, and names nothing whatever is beside it.
        work = os.path.join(temporary, "app")
        os.mkdir(work)
        extracted = os.path.join(work, "package")
        with zipfile.ZipFile(package_path) as package:
            package.extractall(extracted)
        # The project and the package sit in one folder, which MSBuild runs in, so neither the command line nor the
        # Import names the temporary folder, whose path may hold characters that either would need quoted or escaped.
        # The project has no SDK, so it imports nothing but the two: no Directory.Build.props from above the folder.
        with open(os.path.join(work, "app.proj"), "w") as file:
            file.write(f'<Project><Import Project="package/{PROPS}" /><Import Project="package/{TARGETS}" /></Project>')
        if os.path.isfile(GLOBAL_JSON):
            shutil.copy(GLOBAL_JSON, work)
        # Several properties are printed as JSON.
        result = subprocess.run([dotnet, "msbuild", "app.proj", "-getProperty:OahuSwiftRuntimeFolder",
                                 "-getProperty:_OahuHostRemovesSwiftFrameworks", "-getProperty:_OahuHostPackage"],
                                cwd=work, capture_output=True, text=True, check=False)
        if result.returncode != 0:
            return [f"MSBuild could not evaluate {PROPS} and {TARGETS}, as an app's build does, and exited with "
                    f"{result.returncode}: {result.stdout}{result.stderr}"]
        properties = json.loads(result.stdout)["Properties"]
        folder = properties["OahuSwiftRuntimeFolder"]
        expected = os.path.join(os.path.realpath(extracted), "xcframeworks") + os.sep
        if os.path.realpath(folder) + os.sep != expected or not folder.endswith(("/", "\\")):
            return [f"{PROPS} sets OahuSwiftRuntimeFolder to {folder!r}, not the package's xcframeworks folder."]
        missing = [module for module in MODULES
                   if not os.path.isfile(os.path.join(folder, f"{module}.xcframework", "Info.plist"))]
        if missing:
            return [f"The folder {PROPS} gives does not hold {missing}."]
        removes = properties["_OahuHostRemovesSwiftFrameworks"]
        if removes != "true":
            return [f"{TARGETS} and what it imports leave _OahuHostRemovesSwiftFrameworks {removes!r}, not 'true', so "
                    "the build of every app with a Swift package would stop with OAHU263."]
        host = properties["_OahuHostPackage"]
        if host != "AdamE.Oahu.iOS":
            return [f"{TARGETS} sets _OahuHostPackage to {host!r}, not 'AdamE.Oahu.iOS', which its messages name."]
    return []


def check(package_path):
    errors = []
    with zipfile.ZipFile(package_path) as package:
        names = set(package.namelist())
        (manifest,) = [name for name in names if "/" not in name and name.endswith(".nuspec")]
        nuspec = ElementTree.fromstring(package.read(manifest))
        package_id = nuspec.findtext("{*}metadata/{*}id")
        version = nuspec.findtext("{*}metadata/{*}version")
        if package_id != "AdamE.Oahu.iOS":
            errors.append(f"The package id is {package_id!r}, not 'AdamE.Oahu.iOS'.")
        # A bundle version holds only numbers, as build-xcframeworks.sh writes it.
        bundle_version = re.sub(r"[-+].*$", "", version)
        # In three numbers, as the pack compares it: NuGet writes at least three, and the pack refuses a fourth.
        numbers = bundle_version.split(".")
        if len(numbers) > 3:
            errors.append(f"The version {version!r} has four numbers, which a bundle version cannot hold.")
        bundle_version = ".".join((numbers + ["0", "0"])[:max(3, len(numbers))])
        # NuGet leaves build metadata out of a dependency's version.
        identity_version = re.sub(r"\+.*$", "", version)

        dependencies = {d.get("id"): d.get("version") for d in nuspec.iter() if d.tag.endswith("dependency")}
        if dependencies.get("AdamE.Oahu") != identity_version:
            errors.append(f"AdamE.Oahu is a dependency at {dependencies.get('AdamE.Oahu')!r}, "
                          f"not at {identity_version!r}.")

        library = re.compile(r"lib/net[0-9.]+-ios[0-9.]*/AdamE\.Oahu\.iOS\.(dll|xml)")
        libraries = sorted(name for name in names if library.fullmatch(name))
        if len(libraries) != 2 or len({name.split("/")[1] for name in libraries}) != 1:
            errors.append(f"Expected AdamE.Oahu.iOS.dll and .xml in one lib/ folder, found {libraries}.")

        if PROPS not in names:
            errors.append(f"Missing {PROPS}.")
        else:
            props = package.read(PROPS).decode()
            if "'$(MSBuildThisFileDirectory)', '..', 'xcframeworks'" not in props:
                errors.append(f"{PROPS} does not point at the package's xcframeworks folder.")
            if "Condition=\"'$(OahuSwiftRuntimeFolder)' == ''\"" not in props:
                errors.append(f"{PROPS} replaces an OahuSwiftRuntimeFolder the app set.")

        if TARGETS not in names:
            errors.append(f"Missing {TARGETS}.")
        elif not imports_shared_targets(package.read(TARGETS)):
            errors.append(f"{TARGETS} does not import {SHARED_TARGETS}.")
        if SHARED_TARGETS not in names:
            errors.append(f"Missing {SHARED_TARGETS}.")
        elif 'Name="_OahuRemoveEmbeddedSwiftFramework"' not in package.read(SHARED_TARGETS).decode():
            errors.append(f"{SHARED_TARGETS} does not remove the app's copies of the Swift frameworks.")

        for module in MODULES:
            errors += check_framework(package, names, module, bundle_version)
        frameworks = {name.split("/")[1] for name in names if name.startswith("xcframeworks/")}
        if frameworks != {f"{module}.xcframework" for module in MODULES}:
            errors.append(f"xcframeworks/ holds {sorted(frameworks)}.")
        errors += check_sources(names)

        unexpected = unexpected_files(names, manifest)
        if unexpected:
            errors.append(f"Files outside the package's folders: {unexpected}")
    if not errors:
        errors += evaluate_build_files(package_path)
    return errors


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    problems = check(sys.argv[1])
    for problem in problems:
        print(f"::error::{problem}")
    if problems:
        sys.exit(1)
    print(f"{sys.argv[1]} has the expected layout.")

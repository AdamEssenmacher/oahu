"""Checks the AdamE.Oahu.macOS package: the host's assembly, the Swift runtime's two XCFrameworks, each in a zip archive
that keeps a macOS framework's links, with one slice for Apple silicon and Intel, stamped with the package's version and
built for macOS 14, the Swift sources of both packages without their tests, the props that name the archives' folder, and
the targets and the script that extract them in an app's build.

It reads the package alone, and the archives in it without extracting them, so it runs on any system with Python 3.9 or
later. With dotnet on the path it also extracts the package and evaluates its props and targets, as an app's build imports
them; without dotnet it says it skipped that. It is a script of its own, as the iOS and Android packages' checks are, and
test_check_package.py tests it.

It judges what this repository's pack made, with ditto: a pack that lost the links, added files, or took the wrong
frameworks or another version. It reads each archive as Python's zipfile does, and is no defence against an archive made
to read one way here and to extract another way with ditto, which no pack makes.
A TMPDIR whose path holds %x or %s crashes `dotnet msbuild` itself (.NET 11 SDK), before it reads the props.

Usage: python3 check_package.py PATH/TO/AdamE.Oahu.macOS.<version>.nupkg
"""

import io
import json
import os
import plistlib
import re
import shutil
import stat
import struct
import subprocess
import sys
import tempfile
import zipfile
from xml.etree import ElementTree

MODULES = ("OahuRuntime", "OahuSwiftUI")
PROPS = "buildTransitive/AdamE.Oahu.macOS.props"
TARGETS = "buildTransitive/AdamE.Oahu.macOS.targets"
# What TARGETS runs, from beside itself, to extract the archives.
SCRIPT = "buildTransitive/oahu-extract-runtime.sh"
# What TARGETS imports from beside itself: the part the iOS host shares.
SHARED_TARGETS = "buildTransitive/AdamE.Oahu.Apple.targets"
# Each XCFramework's one library: identifier, architectures and platform. A variant would be Mac Catalyst's.
SLICE = "macos-arm64_x86_64"
ARCHITECTURES = ("arm64", "x86_64")
# The architectures as a universal binary's header names them: the processor's type and subtype in the system's
# mach/machine.h. Another subtype of the same type is another architecture, as arm64e is.
PROCESSORS = {(0x0100000C, 0), (0x01000007, 3)}
SLICES = {SLICE: (ARCHITECTURES, "macos", None)}
MINIMUM_SYSTEM_VERSION = "14.0"
# What NuGet itself writes into every package.
NUGET_FILES = ("[Content_Types].xml", "_rels/", "package/")
# The repository's SDK pin, which MSBuild, run outside the repository, would not find; absent from an exported copy.
GLOBAL_JSON = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "global.json")
TOP_LEVEL = ("lib/", "buildTransitive/", "xcframeworks/", "swift/", "README.md")


def entry_path(info):
    """An entry's path, without the slash that ends a folder's."""
    return info.filename.rstrip("/")


def is_link(info):
    # The high half of the attributes is a Unix file mode only where the archive says a Unix system made the entry.
    return info.create_system == 3 and stat.S_ISLNK(info.external_attr >> 16)


def has_odd_part(info):
    """Whether a part of an entry's path is empty, as an absolute path's first is, or is "." or "..". An extraction
    could put such an entry elsewhere than where its path seems to lead. One slash at the end is a folder's."""
    return any(part in ("", ".", "..") for part in info.filename.removesuffix("/").split("/"))


def is_universal(binary):
    """Whether a file is a Mach-O universal binary of ARCHITECTURES and no other, by its header, which also gives the
    place of each architecture's part: each must be in the file and not empty. What is in a part is not read."""
    if len(binary) < 8 or struct.unpack_from(">II", binary) != (0xCAFEBABE, len(PROCESSORS)):
        return False
    end = 8 + 20 * len(PROCESSORS)
    if len(binary) < end:
        return False
    parts = list(struct.iter_unpack(">IIIII", binary[8:end]))
    return ({(kind, subtype) for kind, subtype, *_ in parts} == PROCESSORS
            and all(size > 0 and end <= offset and offset + size <= len(binary) for _, _, offset, size, _ in parts))


def check_archive(content, name, module, bundle_version):
    """The zip archive of a module's XCFramework, whose bytes are given: its errors, each naming the archive."""
    try:
        with zipfile.ZipFile(io.BytesIO(content)) as archive:
            damaged = archive.testzip()
            errors = ([f"{damaged} is damaged."] if damaged else check_framework(archive, module, bundle_version))
    except zipfile.BadZipFile as error:
        errors = [f"it is not a zip archive: {error}."]
    return [f"{name}: {error}" for error in errors]


def check_framework(archive, module, bundle_version):
    # First, as every rule below takes a path for the place where the entry is extracted.
    odd = sorted(info.filename for info in archive.infolist() if has_odd_part(info))
    if odd:
        return [f"it holds paths with an empty part, '.' or '..': {odd[:5]}"]
    errors = []
    root = f"{module}.xcframework"
    entries = {entry_path(info): info for info in archive.infolist()}
    if len(entries) != len(archive.infolist()):
        errors.append("it holds one path more than once.")
    # Made by ditto without --norsrc and --noextattr: each such file would be beside its original in the framework.
    attributes = sorted(path for path in entries
                        if any(part.startswith("._") or part == "__MACOSX" for part in path.split("/")))
    if attributes:
        return errors + [f"it holds files of extended attributes: {attributes[:5]}"]
    roots = sorted({path.split("/")[0] for path in entries})
    if roots != [root]:
        return errors + [f"its root holds {roots}, not {root} alone."]

    # By real paths, and not through a link, so a copy of what a link names is not taken for it.
    files = {path for path, info in entries.items() if not info.is_dir() and not is_link(info)}
    if f"{root}/Info.plist" not in files:
        return errors + [f"missing {root}/Info.plist."]
    libraries = plistlib.loads(archive.read(f"{root}/Info.plist")).get("AvailableLibraries", [])
    found = {
        library.get("LibraryIdentifier"): (tuple(sorted(library.get("SupportedArchitectures", []))),
                                           library.get("SupportedPlatform"), library.get("SupportedPlatformVariant"))
        for library in libraries
    }
    if found != SLICES or len(libraries) != 1:
        return errors + [f"{root} has the slices {found}, not {SLICES}."]
    others = sorted({path.split("/")[1] for path in entries if "/" in path} - {"Info.plist", SLICE})
    if others:
        errors.append(f"{root} holds more than its Info.plist and its slice: {others}")
    # By the part of each entry's path, since an archive need not hold an entry for a file's folder.
    slice_folder = f"{root}/{SLICE}"
    symbols_folder = libraries[0].get("DebugSymbolsPath")
    others = sorted({path.split("/")[2] for path in entries if path.startswith(f"{slice_folder}/")}
                    - {f"{module}.framework", symbols_folder})
    if others:
        errors.append(f"{slice_folder} holds more than {module}.framework and its debug symbols: {others[:5]}")

    framework = f"{slice_folder}/{module}.framework"
    if libraries[0].get("LibraryPath") != f"{module}.framework":
        errors.append(f"{root} names the framework {libraries[0].get('LibraryPath')!r}.")
    # A versioned bundle: its files are in Versions/A, and its root holds links to them. codesign refuses one whose root
    # holds copies, as in an archive that does not keep links.
    links = {
        f"{framework}/Versions/Current": "A",
        f"{framework}/{module}": f"Versions/Current/{module}",
        f"{framework}/Modules": "Versions/Current/Modules",
        f"{framework}/Resources": "Versions/Current/Resources",
    }
    for path, target in links.items():
        if path not in entries:
            errors.append(f"missing the link {path}.")
        elif not is_link(entries[path]):
            errors.append(f"{path} is not stored as a link.")
        elif archive.read(entries[path]).decode() != target:
            errors.append(f"{path} links to {archive.read(entries[path]).decode()!r}, not {target!r}.")
    other_links = sorted(path for path, info in entries.items() if is_link(info) and path not in links)
    if other_links:
        errors.append(f"it holds links that the frameworks do not have: {other_links[:5]}")
    # By each entry's whole path, since an archive need not hold an entry for a file's folder. What is below a link's path
    # counts too: the link has nothing below it.
    versions = f"{framework}/Versions"
    contents = f"{versions}/A"
    beside = sorted(path for path in entries if path.startswith(f"{framework}/")
                    and path not in links and path not in (versions, contents) and not path.startswith(f"{contents}/"))
    if beside:
        errors.append(f"{framework} holds more than its links and Versions/A: {beside[:5]}")

    if f"{contents}/{module}" not in files:
        errors.append(f"missing {contents}/{module}.")
    elif not is_universal(archive.read(f"{contents}/{module}")):
        errors.append(f"{contents}/{module} is not a universal binary of {' and '.join(ARCHITECTURES)}.")
    plist_path = f"{contents}/Resources/Info.plist"
    if plist_path not in files:
        errors.append(f"missing {plist_path}.")
    else:
        info = plistlib.loads(archive.read(plist_path))
        for key, expected in (("CFBundleIdentifier", f"AdamE.Oahu.{module}"),
                              ("CFBundleShortVersionString", bundle_version), ("CFBundleVersion", bundle_version),
                              ("LSMinimumSystemVersion", MINIMUM_SYSTEM_VERSION)):
            if info.get(key) != expected:
                errors.append(f"{plist_path} has the {key} {info.get(key)!r}, not {expected!r}.")
    # A module interface for each architecture, and no binary module, which only the compiler that wrote it reads. The
    # folder of the interfaces is named as a binary module is.
    for architecture in ARCHITECTURES:
        interface = f"{contents}/Modules/{module}.swiftmodule/{architecture}-apple-macos.swiftinterface"
        if interface not in files:
            errors.append(f"missing {interface}.")
    if any(path.endswith(".swiftmodule") for path in files):
        errors.append(f"{framework} holds a binary module.")
    symbols = f"{slice_folder}/{symbols_folder}/{module}.framework.dSYM/"
    if f"{symbols}Contents/Resources/DWARF/{module}" not in files:
        errors.append(f"no dSYM for {module}.")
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
        result = subprocess.run([dotnet, "msbuild", "app.proj", "-getProperty:_OahuSwiftRuntimeArchives",
                                 "-getProperty:OahuSwiftRuntimeFolder", "-getProperty:OahuSwiftRuntimeDependsOn",
                                 "-getProperty:_OahuHostRemovesSwiftFrameworks", "-getProperty:_OahuHostPackage"],
                                cwd=work, capture_output=True, text=True, check=False)
        if result.returncode != 0:
            return [f"MSBuild could not evaluate {PROPS} and {TARGETS}, as an app's build does, and exited with "
                    f"{result.returncode}: {result.stdout}{result.stderr}"]
        properties = json.loads(result.stdout)["Properties"]
        folder = properties["_OahuSwiftRuntimeArchives"]
        expected = os.path.join(os.path.realpath(extracted), "xcframeworks") + os.sep
        if os.path.realpath(folder) + os.sep != expected or not folder.endswith(("/", "\\")):
            return [f"{PROPS} sets _OahuSwiftRuntimeArchives to {folder!r}, not the package's xcframeworks folder."]
        # An OahuSwiftRuntimeFolder set here would be taken for one the app set, and nothing would be extracted.
        if properties["OahuSwiftRuntimeFolder"] != "":
            return [f"{PROPS} or {TARGETS} sets OahuSwiftRuntimeFolder to {properties['OahuSwiftRuntimeFolder']!r} "
                    "before the archives are extracted."]
        if "_OahuExtractSwiftRuntime" not in properties["OahuSwiftRuntimeDependsOn"].split(";"):
            return [f"{TARGETS} leaves OahuSwiftRuntimeDependsOn {properties['OahuSwiftRuntimeDependsOn']!r}, so nothing "
                    "extracts the archives."]
        removes = properties["_OahuHostRemovesSwiftFrameworks"]
        if removes != "true":
            return [f"{TARGETS} and what it imports leave _OahuHostRemovesSwiftFrameworks {removes!r}, not 'true', so "
                    "the build of every app with a Swift package would stop with OAHU263."]
        host = properties["_OahuHostPackage"]
        if host != "AdamE.Oahu.macOS":
            return [f"{TARGETS} sets _OahuHostPackage to {host!r}, not 'AdamE.Oahu.macOS', which its messages name."]
    return []


def check(package_path):
    errors = []
    with zipfile.ZipFile(package_path) as package:
        names = set(package.namelist())
        (manifest,) = [name for name in names if "/" not in name and name.endswith(".nuspec")]
        nuspec = ElementTree.fromstring(package.read(manifest))
        package_id = nuspec.findtext("{*}metadata/{*}id")
        version = nuspec.findtext("{*}metadata/{*}version")
        if package_id != "AdamE.Oahu.macOS":
            errors.append(f"The package id is {package_id!r}, not 'AdamE.Oahu.macOS'.")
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

        library = re.compile(r"lib/net[0-9.]+-macos[0-9.]*/AdamE\.Oahu\.macOS\.(dll|xml)")
        libraries = sorted(name for name in names if library.fullmatch(name))
        if len(libraries) != 2 or len({name.split("/")[1] for name in libraries}) != 1:
            errors.append(f"Expected AdamE.Oahu.macOS.dll and .xml in one lib/ folder, found {libraries}.")

        # evaluate_build_files reads what the props set.
        for path in (PROPS, SCRIPT):
            if path not in names:
                errors.append(f"Missing {path}.")
        if TARGETS not in names:
            errors.append(f"Missing {TARGETS}.")
        elif not imports_shared_targets(package.read(TARGETS)):
            errors.append(f"{TARGETS} does not import {SHARED_TARGETS}.")
        if SHARED_TARGETS not in names:
            errors.append(f"Missing {SHARED_TARGETS}.")
        elif 'Name="_OahuRemoveEmbeddedSwiftFramework"' not in package.read(SHARED_TARGETS).decode():
            errors.append(f"{SHARED_TARGETS} does not remove the app's copies of the Swift frameworks.")

        archives = {f"xcframeworks/{module}.xcframework.zip": module for module in MODULES}
        for name, module in archives.items():
            if name not in names:
                errors.append(f"Missing {name}.")
            else:
                errors += check_archive(package.read(name), name, module, bundle_version)
        others = sorted(name for name in names if name.startswith("xcframeworks/") and name not in archives)
        if others:
            errors.append(f"xcframeworks/ holds more than the two archives: {others[:5]}")
        errors += check_sources(names)

        unexpected = sorted(name for name in names if name != manifest
                            and not name.startswith(TOP_LEVEL) and not name.startswith(NUGET_FILES))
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

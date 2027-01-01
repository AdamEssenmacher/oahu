"""Tests check_package.py with stand-in packages made here: a whole one is accepted, and a copy of it with one thing wrong
is refused, naming it. The stand-ins hold the repository's own props, targets and script, and archives of the entries that
ditto writes, so the test needs no Mac, no macOS workload and no XCFramework. With dotnet on the path the whole one's props
and targets are evaluated too.

Usage: python3 -B -m unittest discover -s tests/macos/package -v
"""

import contextlib
import io
import os
import plistlib
import stat
import struct
import tempfile
import unittest
import warnings
import zipfile

import check_package

REPOSITORY = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..")
VERSION = "1.2.3-preview.4"
SLICE = "macos-arm64_x86_64"


class Link(str):
    """What a link names, as an entry's contents."""


def read(path):
    with open(os.path.join(REPOSITORY, path), "rb") as file:
        return file.read()


# As the system's mach/machine.h numbers them: the processor's type and subtype.
PROCESSORS = {"arm64": (0x0100000C, 0), "x86_64": (0x01000007, 3), "arm64e": (0x0100000C, 2)}


def universal(*architectures, size=8):
    """A Mach-O universal binary's header for the architectures, and after it a stand-in of that size for each."""
    end = 8 + 20 * len(architectures)
    header = struct.pack(">II", 0xCAFEBABE, len(architectures))
    for index, architecture in enumerate(architectures):
        header += struct.pack(">IIIII", *PROCESSORS[architecture], end + index * size, size, 0)
    return header + b"x" * (size * len(architectures))


def framework_entries(module):
    """The entries of a module's archive by path: bytes for a file, a Link for a link, and None for a folder."""
    root = f"{module}.xcframework"
    library = {"LibraryIdentifier": SLICE, "LibraryPath": f"{module}.framework", "DebugSymbolsPath": "dSYMs",
               "SupportedArchitectures": ["arm64", "x86_64"], "SupportedPlatform": "macos"}
    framework = f"{root}/{SLICE}/{module}.framework"
    contents = f"{framework}/Versions/A"
    interfaces = f"{contents}/Modules/{module}.swiftmodule"
    symbols = f"{root}/{SLICE}/dSYMs/{module}.framework.dSYM/Contents"
    return {
        root: None,
        f"{root}/Info.plist": plistlib.dumps({"AvailableLibraries": [library]}),
        f"{root}/{SLICE}": None,
        framework: None,
        f"{framework}/{module}": Link(f"Versions/Current/{module}"),
        f"{framework}/Modules": Link("Versions/Current/Modules"),
        f"{framework}/Resources": Link("Versions/Current/Resources"),
        f"{framework}/Versions": None,
        f"{framework}/Versions/Current": Link("A"),
        contents: None,
        f"{contents}/{module}": universal("x86_64", "arm64"),
        f"{contents}/Resources": None,
        f"{contents}/Resources/Info.plist": plistlib.dumps({
            "CFBundleIdentifier": f"AdamE.Oahu.{module}", "CFBundleShortVersionString": "1.2.3",
            "CFBundleVersion": "1.2.3", "LSMinimumSystemVersion": "14.0"}),
        f"{contents}/Modules": None,
        interfaces: None,
        f"{interfaces}/arm64-apple-macos.swiftinterface": b"",
        f"{interfaces}/x86_64-apple-macos.swiftinterface": b"",
        f"{symbols}/Resources/DWARF/{module}": b"symbols",
    }


def archive(entries, system=3):
    """A zip archive of the entries, as a Unix system writes one unless told otherwise."""
    content = io.BytesIO()
    with zipfile.ZipFile(content, "w") as file:
        for path, value in entries.items():
            info = zipfile.ZipInfo(path + ("/" if value is None else ""))
            info.create_system = system
            kind = stat.S_IFDIR if value is None else stat.S_IFLNK if isinstance(value, Link) else stat.S_IFREG
            info.external_attr = (kind | 0o755) << 16
            file.writestr(info, value if value is not None else b"")
    return content.getvalue()


def package_files():
    """A whole package's files by path."""
    files = {
        "AdamE.Oahu.macOS.nuspec": f"""<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><metadata>
            <id>AdamE.Oahu.macOS</id><version>{VERSION}</version><dependencies><group targetFramework="net11.0-macos27.2">
            <dependency id="AdamE.Oahu" version="{VERSION}" /></group></dependencies></metadata></package>""".encode(),
        "README.md": b"",
        "[Content_Types].xml": b"",
        "lib/net11.0-macos27.2/AdamE.Oahu.macOS.dll": b"",
        "lib/net11.0-macos27.2/AdamE.Oahu.macOS.xml": b"",
        check_package.SHARED_TARGETS: read("src/hosts/apple/AdamE.Oahu.Apple.targets"),
    }
    for path in (check_package.PROPS, check_package.TARGETS, check_package.SCRIPT):
        files[path] = read("src/macos/AdamE.Oahu.macOS/" + path)
    for module in check_package.MODULES:
        files[f"swift/{module}/Package.swift"] = b""
        files[f"swift/{module}/Sources/{module}/Source.swift"] = b""
        files[f"xcframeworks/{module}.xcframework.zip"] = archive(framework_entries(module))
    return files


class CheckPackage(unittest.TestCase):
    def check(self, files):
        with tempfile.TemporaryDirectory() as folder:
            path = os.path.join(folder, "package.nupkg")
            with zipfile.ZipFile(path, "w") as package:
                for name, content in files.items():
                    package.writestr(name, content)
            with contextlib.redirect_stdout(io.StringIO()):
                return check_package.check(path)

    def refused(self, files, *messages):
        """The package has these errors, in this order, each by a part of its text, and no other."""
        errors = self.check(files)
        self.assertEqual(len(messages), len(errors), errors)
        for message, error in zip(messages, errors):
            self.assertIn(message, error)

    def refused_archive(self, change, *messages, system=3):
        """As refused, for a package whose OahuSwiftUI archive holds the entries after the change."""
        entries = framework_entries("OahuSwiftUI")
        change(entries)
        files = package_files()
        files["xcframeworks/OahuSwiftUI.xcframework.zip"] = archive(entries, system)
        self.refused(files, *("xcframeworks/OahuSwiftUI.xcframework.zip: " + message for message in messages))

    framework = f"OahuSwiftUI.xcframework/{SLICE}/OahuSwiftUI.framework"

    def test_a_whole_package_is_accepted(self):
        self.assertEqual([], self.check(package_files()))

    def test_a_link_that_is_stored_as_a_file_is_refused(self):
        for link in ("Versions/Current", "OahuSwiftUI", "Modules", "Resources"):
            with self.subTest(link):
                def copied(entries, path=f"{self.framework}/{link}"):
                    entries[path] = b"a copy"
                self.refused_archive(copied, f"{self.framework}/{link} is not stored as a link.")

    def test_a_link_in_an_archive_of_another_system_is_refused(self):
        # The attributes then hold no Unix mode, and an extraction would write files.
        errors = [f"{self.framework}/{link} is not stored as a link."
                  for link in ("Versions/Current", "OahuSwiftUI", "Modules", "Resources")]
        self.refused_archive(lambda entries: None, *errors, system=0)

    def test_a_link_that_is_missing_another_or_one_more_is_refused(self):
        self.refused_archive(lambda entries: entries.pop(f"{self.framework}/Resources"),
                             f"missing the link {self.framework}/Resources.")
        self.refused_archive(lambda entries: entries.update({f"{self.framework}/Versions/Current": Link("B")}),
                             f"{self.framework}/Versions/Current links to 'B', not 'A'.")
        self.refused_archive(
            lambda entries: entries.update({f"{self.framework}/Versions/A/Resources/out": Link("/etc")}),
            "it holds links that the frameworks do not have: ")

    def test_files_of_extended_attributes_are_refused(self):
        self.refused_archive(lambda entries: entries.update({f"{self.framework}/Versions/A/Resources/._Info.plist": b""}),
                             "it holds files of extended attributes: ")
        self.refused_archive(lambda entries: entries.update({"__MACOSX": None, "__MACOSX/._OahuSwiftUI.xcframework": b""}),
                             "it holds files of extended attributes: ")

    def test_another_root_folder_is_refused(self):
        def renamed(entries):
            for path in list(entries):
                entries[path.replace("OahuSwiftUI.xcframework", "SwiftUI.xcframework")] = entries.pop(path)

        self.refused_archive(renamed, "its root holds ['SwiftUI.xcframework'], not OahuSwiftUI.xcframework alone.")
        self.refused_archive(lambda entries: entries.update({"more": b""}),
                             "its root holds ['OahuSwiftUI.xcframework', 'more'], not OahuSwiftUI.xcframework alone.")

    def test_a_path_that_is_there_twice_is_refused(self):
        content = io.BytesIO(archive(framework_entries("OahuRuntime")))
        with zipfile.ZipFile(content, "a") as file, warnings.catch_warnings():
            warnings.simplefilter("ignore")
            file.writestr(f"OahuRuntime.xcframework/{SLICE}/OahuRuntime.framework/Versions/A/OahuRuntime",
                          universal("arm64", "x86_64"))
        files = package_files()
        files["xcframeworks/OahuRuntime.xcframework.zip"] = content.getvalue()
        self.refused(files, "xcframeworks/OahuRuntime.xcframework.zip: it holds one path more than once.")

    def test_a_framework_of_another_version_identifier_or_macOS_is_refused(self):
        path = f"{self.framework}/Versions/A/Resources/Info.plist"
        for key, value in (("CFBundleIdentifier", "AdamE.Oahu.OahuRuntime"), ("CFBundleShortVersionString", "1.2.4"),
                           ("CFBundleVersion", "1"), ("LSMinimumSystemVersion", "15.0")):
            with self.subTest(key):
                def changed(entries, name=key, other=value):
                    entries[path] = plistlib.dumps({**plistlib.loads(entries[path]), name: other})
                self.refused_archive(changed, f"{path} has the {key} {value!r}, not ")

    def test_another_slice_is_refused(self):
        def library(entries, **values):
            path = "OahuSwiftUI.xcframework/Info.plist"
            (only,) = plistlib.loads(entries[path])["AvailableLibraries"]
            entries[path] = plistlib.dumps({"AvailableLibraries": [{**only, **values}]})

        for values in ({"SupportedArchitectures": ["arm64"]}, {"SupportedPlatform": "ios"},
                       {"SupportedPlatformVariant": "maccatalyst"}, {"LibraryIdentifier": "macos-arm64"}):
            with self.subTest(values):
                self.refused_archive(lambda entries, v=values: library(entries, **v), "OahuSwiftUI.xcframework has the slices ")

    def test_a_missing_or_an_extra_file_is_refused(self):
        contents = f"{self.framework}/Versions/A"
        interface = f"{contents}/Modules/OahuSwiftUI.swiftmodule/x86_64-apple-macos.swiftinterface"
        symbols = f"OahuSwiftUI.xcframework/{SLICE}/dSYMs/OahuSwiftUI.framework.dSYM/Contents/Resources/DWARF/OahuSwiftUI"
        for path, message in (("OahuSwiftUI.xcframework/Info.plist", "missing OahuSwiftUI.xcframework/Info.plist."),
                              (f"{contents}/OahuSwiftUI", f"missing {contents}/OahuSwiftUI."),
                              (f"{contents}/Resources/Info.plist", f"missing {contents}/Resources/Info.plist."),
                              (interface, f"missing {interface}."), (symbols, "no dSYM for OahuSwiftUI.")):
            with self.subTest(path):
                self.refused_archive(lambda entries, p=path: entries.pop(p), message)
        for path, message in (("OahuSwiftUI.xcframework/ios-arm64/x", "OahuSwiftUI.xcframework holds more than "),
                              (f"{self.framework}/Info.plist", f"{self.framework} holds more than its links "),
                              (f"{self.framework}/Versions/B", f"{self.framework} holds more than its links "),
                              (f"{contents}/Modules/arm64.swiftmodule", f"{self.framework} holds a binary module.")):
            with self.subTest(path):
                self.refused_archive(lambda entries, p=path: entries.update({p: b""}), message)

    def test_a_file_beside_the_links_and_Versions_A_is_refused_without_an_entry_for_its_folder(self):
        # Not every tool writes an entry for each folder, as ditto does. An extraction makes the folder all the same.
        for path in ("Extra/file", "Extra/folder/file", "Versions/B/file", "Modules/file", "Resources/Info.plist",
                     "OahuSwiftUI/file", "Versions/Current/file"):
            with self.subTest(path):
                self.refused_archive(lambda entries, p=f"{self.framework}/{path}": entries.update({p: b""}),
                                     f"{self.framework} holds more than its links and Versions/A: "
                                     f"['{self.framework}/{path}']")

    def test_a_path_that_an_extraction_could_resolve_to_another_is_refused(self):
        slice_folder = f"OahuSwiftUI.xcframework/{SLICE}"
        for path in (f"{slice_folder}/../../../evil", f"{self.framework}/Versions/A/../../Extra/file",
                     f"{self.framework}/Versions/A/./file", f"{self.framework}/Versions/A//file",
                     f"{self.framework}/Versions/A/Resources/..", "../evil", "./evil", "/evil", "//evil"):
            with self.subTest(path):
                self.refused_archive(lambda entries, p=path: entries.update({p: b""}),
                                     f"it holds paths with an empty part, '.' or '..': ['{path}']")
        # A folder's entry ends in one slash.
        for path in (f"{self.framework}/Versions/A/", f"{self.framework}/Versions/A/..", ""):
            with self.subTest(folder=path):
                self.refused_archive(lambda entries, p=path: entries.update({p: None}),
                                     f"it holds paths with an empty part, '.' or '..': ['{path}/']")

    def test_a_path_with_two_dots_in_the_runtimes_archive_is_refused(self):
        files = package_files()
        files["xcframeworks/OahuRuntime.xcframework.zip"] = archive(
            {**framework_entries("OahuRuntime"), "OahuRuntime.xcframework/../evil": b""})
        self.refused(files, "xcframeworks/OahuRuntime.xcframework.zip: it holds paths with an empty part, ")

    def test_an_entry_beside_the_framework_and_its_debug_symbols_is_refused(self):
        slice_folder = f"OahuSwiftUI.xcframework/{SLICE}"
        for path, value, name in (("Other.framework/Versions/A/Other", b"", "Other.framework"), ("file", b"", "file"),
                                  ("Extra", None, "Extra"), ("dSYMs2/file", b"", "dSYMs2"), ("None/file", b"", "None"),
                                  ("OahuSwiftUI.framework.more/file", b"", "OahuSwiftUI.framework.more")):
            with self.subTest(path):
                self.refused_archive(lambda entries, p=f"{slice_folder}/{path}", v=value: entries.update({p: v}),
                                     f"{slice_folder} holds more than OahuSwiftUI.framework and its debug symbols: "
                                     f"['{name}']")

    def test_debug_symbols_in_a_folder_that_the_Info_plist_does_not_name_are_refused(self):
        path = "OahuSwiftUI.xcframework/Info.plist"
        for name in ("Symbols", None):
            with self.subTest(name):
                def renamed(entries, value=name):
                    (library,) = plistlib.loads(entries[path])["AvailableLibraries"]
                    del library["DebugSymbolsPath"]
                    if value:
                        library["DebugSymbolsPath"] = value
                    entries[path] = plistlib.dumps({"AvailableLibraries": [library]})
                self.refused_archive(renamed, f"OahuSwiftUI.xcframework/{SLICE} holds more than ",
                                     "no dSYM for OahuSwiftUI.")

    def test_a_binary_that_is_not_universal_for_both_architectures_is_refused(self):
        path = f"{self.framework}/Versions/A/OahuSwiftUI"
        both = universal("x86_64", "arm64")
        for name, binary in (("empty", b""), ("text", b"no Mach-O binary, but longer than a header is"),
                             ("one architecture", universal("arm64")), ("one of them twice", universal("arm64", "arm64")),
                             ("arm64e", universal("x86_64", "arm64e")), ("one more", universal("x86_64", "arm64", "arm64e")),
                             ("cut in the magic", both[:3]), ("cut in the header", both[:40]),
                             ("header alone", both[:48]), ("cut in the last slice", both[:-1]),
                             ("empty slices", universal("x86_64", "arm64", size=0))):
            with self.subTest(name):
                self.refused_archive(lambda entries, b=binary: entries.update({path: b}),
                                     f"{path} is not a universal binary of arm64 and x86_64.")

    def test_an_archive_without_entries_for_folders_is_accepted(self):
        files = package_files()
        for module in check_package.MODULES:
            entries = {path: value for path, value in framework_entries(module).items() if value is not None}
            files[f"xcframeworks/{module}.xcframework.zip"] = archive(entries)
        self.assertEqual([], self.check(files))

    def test_an_archive_that_is_no_zip_or_missing_is_refused(self):
        files = package_files()
        files["xcframeworks/OahuRuntime.xcframework.zip"] = b"no archive"
        self.refused(files, "xcframeworks/OahuRuntime.xcframework.zip: it is not a zip archive")
        del files["xcframeworks/OahuRuntime.xcframework.zip"]
        self.refused(files, "Missing xcframeworks/OahuRuntime.xcframework.zip.")

    def test_a_framework_packed_as_a_folder_is_refused(self):
        self.refused({**package_files(), "xcframeworks/OahuRuntime.xcframework/Info.plist": b""},
                     "xcframeworks/ holds more than the two archives: ")

    def test_a_package_without_one_of_its_build_files_is_refused(self):
        for path in (check_package.PROPS, check_package.TARGETS, check_package.SCRIPT, check_package.SHARED_TARGETS):
            with self.subTest(path):
                files = package_files()
                del files[path]
                self.refused(files, f"Missing {path}.")

    def test_another_id_dependency_or_library_is_refused(self):
        files = package_files()
        manifest = files["AdamE.Oahu.macOS.nuspec"]
        for old, new, message in ((b"<id>AdamE.Oahu.macOS", b"<id>AdamE.Oahu.iOS", "The package id is 'AdamE.Oahu.iOS'"),
                                  (b'id="AdamE.Oahu" version="1.2.3-preview.4"', b'id="AdamE.Oahu" version="1.2.2"',
                                   "AdamE.Oahu is a dependency at '1.2.2'")):
            with self.subTest(message):
                self.refused({**files, "AdamE.Oahu.macOS.nuspec": manifest.replace(old, new)}, message)
        del files["lib/net11.0-macos27.2/AdamE.Oahu.macOS.xml"]
        self.refused(files, "Expected AdamE.Oahu.macOS.dll and .xml in one lib/ folder")


if __name__ == "__main__":
    unittest.main()

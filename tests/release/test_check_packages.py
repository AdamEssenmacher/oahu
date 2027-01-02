"""Exercise the package check on small feeds: which packages it requires, and what it reads of the terminal host."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

import candidate

CHECK = Path(__file__).with_name("check_packages.py")
TERMINAL = "AdamE.Oahu.TerminalGui"
TOOL = "tools/net11.0/any/"
DOCS = ("<doc><members><member name='T:AdamE.Oahu.IOahuKeyed'><remarks>OAHU037</remarks></member></members></doc>")


def nuspec(package_id, dependencies="", extra=""):
    return (f"<package><metadata><id>{package_id}</id>{extra}"
            f"<dependencies><group>{dependencies}</group></dependencies></metadata></package>")


def packages(terminal_core="<dependency id='AdamE.Oahu' version='1.0.0' />"):
    """The files of each package a feed holds, as the check reads them."""
    build = {"AdamE.Oahu.Build.nuspec":
             "<package><metadata><id>AdamE.Oahu.Build</id><developmentDependency>true</developmentDependency>"
             "</metadata></package>"}
    for name in ["AdamE.Oahu.Build.dll", "AdamE.Oahu.Build.deps.json", "AdamE.Oahu.Build.PreviewRunner.dll"]:
        build[TOOL + name] = ""
    for name in ["AdamE.Oahu.Build.runtimeconfig.json", "AdamE.Oahu.Build.PreviewRunner.runtimeconfig.json"]:
        build[TOOL + name] = json.dumps({"runtimeOptions": {"rollForward": "Major"}})
    for name in ["AdamE.Oahu.Build.props", "AdamE.Oahu.Build.targets", "AdamE.Oahu.Build.Kotlin.targets",
                 "oahu-gradle.init.gradle.kts", "AdamE.Oahu.Build.Swift.targets", "oahu-swift-build.sh",
                 "oahu-swift-links.sh"]:
        build["buildTransitive/" + name] = ""
    return {
        "AdamE.Oahu": {
            "AdamE.Oahu.nuspec": nuspec("AdamE.Oahu"),
            "analyzers/dotnet/cs/AdamE.Oahu.Analyzers.dll": "",
            "buildTransitive/AdamE.Oahu.props": "",
            "lib/net11.0/AdamE.Oahu.xml": DOCS,
        },
        "AdamE.Oahu.Build": build,
        "AdamE.Oahu.Testing": {
            "AdamE.Oahu.Testing.nuspec": nuspec("AdamE.Oahu.Testing", "<dependency id='AdamE.Oahu' version='1.0.0' />"),
        },
        TERMINAL: {
            TERMINAL + ".nuspec": nuspec(
                TERMINAL, terminal_core + "<dependency id='Terminal.Gui' version='2.6.0' exclude='Build,Analyzers' />"),
            f"lib/net11.0/{TERMINAL}.dll": "",
            f"lib/net11.0/{TERMINAL}.xml": "<doc />",
            "README.md": "Oahu for Terminal.Gui",
        },
    }


class CheckPackagesTests(unittest.TestCase):
    def check(self, feed, *options):
        """Writes the feed, runs the check on it, and returns its exit code and the errors it printed."""
        with tempfile.TemporaryDirectory() as folder:
            for package_id, files in feed.items():
                path = Path(folder, package_id + ".1.0.0.nupkg")
                with ZipFile(path, "w") as package:
                    for name, text in files.items():
                        package.writestr(name, text)
                path.with_suffix(".snupkg").write_bytes(b"")
            result = subprocess.run([sys.executable, "-B", CHECK, folder, *options], capture_output=True, text=True)
        return result.returncode, [line.removeprefix("::error::") for line in result.stdout.splitlines()]

    def test_the_solutions_feed_must_hold_the_terminal_host(self):
        self.assertEqual((0, []), self.check(packages()))
        without = packages()
        del without[TERMINAL]
        self.assertEqual((1, [f"No package for {TERMINAL}"]), self.check(without))

    def test_a_release_candidates_feed_is_checked_without_the_terminal_host(self):
        without = packages()
        del without[TERMINAL]
        self.assertEqual((0, []), self.check(without, "--release"))
        del without["AdamE.Oahu.Testing"]
        self.assertEqual((1, ["No package for AdamE.Oahu.Testing"]), self.check(without, "--release"))

    def test_the_gtk_hosts_feed_is_checked_without_the_testing_package_and_the_terminal_host(self):
        gtk = "AdamE.Oahu.Gtk"
        feed = packages()
        del feed[TERMINAL], feed["AdamE.Oahu.Testing"]
        self.assertEqual((1, [f"No package for {gtk}"]), self.check(feed, "--gtk"))
        feed[gtk] = {name: "" for name in [f"lib/net11.0/{gtk}.dll", f"lib/net11.0/{gtk}.xml",
                                           f"buildTransitive/{gtk}.targets", "README.md", "icon.png"]}
        feed[gtk].update({f"OahuGtk/{source}.vala": ""
                          for source in ("model", "mount", "preview", "rows", "text", "wire")})
        feed[gtk][gtk + ".nuspec"] = nuspec(gtk, "<dependency id='AdamE.Oahu' version='1.0.0' />")
        self.assertEqual((0, []), self.check(feed, "--gtk"))

    def test_the_candidate_asks_for_the_release_check(self):
        with tempfile.TemporaryDirectory() as folder, \
                patch("candidate.files", return_value={}), patch("candidate.subprocess.run") as run:
            candidate.create(Path(folder), "0.1.0-preview.1", "a" * 40, {})
        self.assertEqual([sys.executable, CHECK, Path(folder), "--release"], run.call_args_list[0].args[0])

    def test_the_terminal_host_brings_the_core_whole_and_terminal_gui(self):
        code, errors = self.check(packages("<dependency id='AdamE.Oahu' version='1.0.0' exclude='Build,Analyzers' />"))
        self.assertEqual(1, code)
        self.assertEqual(1, len(errors))
        self.assertIn(f"The AdamE.Oahu dependency in {TERMINAL}.1.0.0.nupkg restricts its assets", errors[0])

        bare = packages()
        bare[TERMINAL] = {TERMINAL + ".nuspec": nuspec(TERMINAL, "<dependency id='AdamE.Oahu' version='1.0.0' />")}
        self.assertEqual(
            (1, [f"No Terminal.Gui dependency in {TERMINAL}.1.0.0.nupkg",
                 f"Missing lib/net11.0/{TERMINAL}.dll in {TERMINAL}.1.0.0.nupkg",
                 f"Missing lib/net11.0/{TERMINAL}.xml in {TERMINAL}.1.0.0.nupkg",
                 f"Missing README.md in {TERMINAL}.1.0.0.nupkg"]),
            self.check(bare))

    def test_an_option_it_does_not_know_is_refused(self):
        for arguments in ([], ["feed", "--relase"], ["feed", "--release", "--release"], ["feed", "--release", "--gtk"]):
            result = subprocess.run([sys.executable, "-B", CHECK, *arguments], capture_output=True, text=True)
            self.assertNotEqual(0, result.returncode)
            self.assertEqual("Usage: check_packages.py FEED [--release | --gtk]", result.stderr.strip())


if __name__ == "__main__":
    unittest.main()

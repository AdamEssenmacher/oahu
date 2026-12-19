"""Checks that the NuGet packages AdamE.Oahu.Android depends on carry the catalog's versions of their Maven modules.

The Kotlin runtime and the Compose library run on these packages in an app, so a package at another version than the
catalog's would run them against libraries they were neither compiled nor tested against. The Kotlin standard library
is the exception: they are compiled and tested against the version of the catalog's kotlin-floor, and the package
brings the newer version of the catalog's kotlin.

Each Xamarin package the binding references must be listed here with the Gradle version catalog entry it stands for,
and the first three parts of its version in Directory.Packages.props must be that entry's version: the Xamarin
packages add a fourth part for their own releases of one upstream version.

Usage: python3 check_versions.py (from anywhere in the repository; Python 3.11 or later)
"""

import sys
import tomllib
from pathlib import Path
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[3]
CATALOG = ROOT / "src/android/gradle/libs.gradle.versions.toml"
PACKAGES = ROOT / "Directory.Packages.props"
BINDING = ROOT / "src/android/AdamE.Oahu.Android/AdamE.Oahu.Android.csproj"

# NuGet package -> the catalog's version for the Maven module it carries.
UPSTREAM = {
    # The catalog's Kotlin, above the kotlin-floor standard library that the POMs ask for so that an older Kotlin can
    # compile against the libraries. The SDK's Java dependency check accepts a POM that asks for an older version.
    "Xamarin.Kotlin.StdLib": lambda catalog: catalog["versions"]["kotlin"],
    "Xamarin.KotlinX.Coroutines.Core": lambda catalog: catalog["versions"]["coroutines"],
    "Xamarin.AndroidX.Compose.Foundation": lambda catalog: catalog["versions"]["compose"],
    "Xamarin.KotlinX.Coroutines.Android": lambda catalog: catalog["versions"]["coroutines"],
    "Xamarin.AndroidX.Compose.Runtime": lambda catalog: catalog["versions"]["compose"],
    "Xamarin.AndroidX.Compose.Runtime.Saveable": lambda catalog: catalog["versions"]["compose"],
    "Xamarin.AndroidX.Compose.UI": lambda catalog: catalog["versions"]["compose"],
    "Xamarin.AndroidX.Compose.UI.Graphics": lambda catalog: catalog["versions"]["compose"],
    "Xamarin.AndroidX.Lifecycle.Runtime": lambda catalog: catalog["libraries"]["lifecycle-runtime"]["version"],
    "Xamarin.AndroidX.SavedState.SavedState.Compose":
        lambda catalog: catalog["libraries"]["savedstate-compose"]["version"],
}


def check():
    catalog = tomllib.loads(CATALOG.read_text())
    versions = {item.get("Include"): item.get("Version") for item in ElementTree.parse(PACKAGES).iter("PackageVersion")}
    referenced = {item.get("Include") for item in ElementTree.parse(BINDING).iter("PackageReference")}
    errors = []
    for package in sorted(name for name in referenced if name.startswith("Xamarin.")):
        if package not in UPSTREAM:
            errors.append(f"{BINDING.name} references {package}, "
                          f"which {Path(__file__).name} does not map to the catalog.")
    for package, upstream in UPSTREAM.items():
        if package not in referenced:
            errors.append(f"{Path(__file__).name} maps {package}, which {BINDING.name} no longer references.")
        nuget = versions.get(package)
        expected = upstream(catalog)
        if nuget is None:
            errors.append(f"No version for {package} in {PACKAGES.name}.")
        elif ".".join(nuget.split(".")[:3]) != expected:
            errors.append(f"{package} is {nuget} in {PACKAGES.name}, "
                          f"but the catalog's version for it is {expected}.")
    return errors


if __name__ == "__main__":
    problems = check()
    for problem in problems:
        print(f"::error::{problem}")
    if problems:
        sys.exit(1)
    print(f"The NuGet versions match {CATALOG.name}.")

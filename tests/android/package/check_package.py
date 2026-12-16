"""Checks the AdamE.Oahu.Android package: its layout, its dependencies and that the app and the maven folder carry
the same runtime jar.

Usage: python3 check_package.py PATH/TO/AdamE.Oahu.Android.<version>.nupkg
"""

import hashlib
import io
import json
import re
import sys
import zipfile
from xml.etree import ElementTree

GROUP_PATH = "maven/com/adamessenmacher/oahu"
# The packages of what the runtime and the Compose library run on, which an app gets through this package.
RUN_ON = (
    "Xamarin.Kotlin.StdLib",
    "Xamarin.KotlinX.Coroutines.Core",
    "Xamarin.AndroidX.Compose.Foundation",
    "Xamarin.KotlinX.Coroutines.Android",
    "Xamarin.AndroidX.Compose.Runtime",
    "Xamarin.AndroidX.Compose.Runtime.Saveable",
    "Xamarin.AndroidX.Compose.UI",
    "Xamarin.AndroidX.Compose.UI.Graphics",
    "Xamarin.AndroidX.Lifecycle.Runtime",
    "Xamarin.AndroidX.SavedState.SavedState.Compose",
)


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def check(package_path):
    errors = []
    with zipfile.ZipFile(package_path) as package:
        names = set(package.namelist())
        (manifest,) = [name for name in names if "/" not in name and name.endswith(".nuspec")]
        nuspec = ElementTree.fromstring(package.read(manifest))
        package_id = nuspec.findtext("{*}metadata/{*}id")
        version = nuspec.findtext("{*}metadata/{*}version")
        if package_id != "AdamE.Oahu.Android":
            errors.append(f"The package id is {package_id!r}, not 'AdamE.Oahu.Android'.")

        # The build names the modules with the version the props give, and NuGet writes its normalized form in the
        # nuspec. The build refuses a version NuGet would rewrite, so the two must be the same string.
        props = "buildTransitive/AdamE.Oahu.Android.props"
        if props not in names:
            return errors + [f"Missing {props}."]
        props_text = package.read(props).decode()
        props_version = re.search(r"<OahuAndroidVersion>([^<]*)</OahuAndroidVersion>", props_text)
        if props_version is None or props_version.group(1) != version:
            found = props_version.group(1) if props_version else None
            return errors + [f"{props} gives the version {found!r}, and the nuspec {version!r}."]
        if "'$(MSBuildThisFileDirectory)', '..', 'maven'" not in props_text:
            errors.append(f"{props} does not point at the package's maven folder.")

        # The Java libraries the package brings, which its targets tell the SDK's Java dependency check of: the two
        # modules at the version, and a library of each package it runs on; each library once, as the check needs.
        targets = "buildTransitive/AdamE.Oahu.Android.targets"
        if targets not in names:
            errors.append(f"Missing {targets}.")
        brought = re.findall(r'<_OahuAndroidJavaDependency Include="([^"]*)" Artifact="([^"]*)" Package="([^"]*)" />', props_text)
        for module in ("oahu-runtime", "oahu-compose"):
            if (f"com.adamessenmacher.oahu:{module}:{version}", f"com.adamessenmacher.oahu:{module}", "") not in brought:
                errors.append(f"{props} does not list {module} {version} as a Java library the package brings.")
        for library, artifact, _ in brought:
            if library.rsplit(":", 1)[0] != artifact:
                errors.append(f"{props} lists {library} as the artifact {artifact}.")
        artifacts = [artifact for _, artifact, _ in brought]
        if len(set(artifacts)) != len(artifacts):
            errors.append(f"{props} lists a Java library twice: {sorted(a for a in set(artifacts) if artifacts.count(a) > 1)}")
        listed_packages = {package for _, _, package in brought}
        for required in RUN_ON:
            if required.lower() not in listed_packages:
                errors.append(f"{props} lists no Java library of {required}.")

        # The core at the same version, and the NuGet packages that carry what the runtime jar needs at run time.
        dependencies = {d.get("id"): d.get("version") for d in nuspec.iter() if d.tag.endswith("dependency")}
        if dependencies.get("AdamE.Oahu") != version:
            errors.append(f"AdamE.Oahu is a dependency at {dependencies.get('AdamE.Oahu')!r}, not at {version!r}.")
        for required in RUN_ON:
            if required not in dependencies:
                errors.append(f"No dependency on {required}.")

        library = re.compile(r"lib/net[0-9.]+-android[0-9.]*/[^/]+\.(dll|aar|jar)")
        libraries = sorted(name for name in names if library.fullmatch(name))
        compose_aar = f"oahu-compose-{version}.aar"
        expected = sorted(["AdamE.Oahu.Android.aar", "AdamE.Oahu.Android.dll", compose_aar])
        folders = {name.split("/")[1] for name in libraries}
        if len(folders) != 1 or sorted(name.split("/")[2] for name in libraries) != expected:
            errors.append(f"Expected {expected} in one lib/ folder, found {libraries}.")

        # Each module has the version's artifact, POM and Gradle module metadata, and no other version.
        modules = {"oahu-runtime": "jar", "oahu-compose": "aar"}
        for module, extension in modules.items():
            stem = f"{GROUP_PATH}/{module}/{version}/{module}-{version}"
            for suffix in (f".{extension}", ".pom", ".module"):
                if stem + suffix not in names:
                    errors.append(f"Missing {stem + suffix}.")
            versions = {name.split("/")[5] for name in names
                        if name.startswith(f"{GROUP_PATH}/{module}/") and name.count("/") > 5}
            if versions != {version}:
                errors.append(f"{module} has the versions {sorted(versions)}, not only {version}.")
            # Gradle checks the artifact against the hash its module metadata records.
            if stem + ".module" in names and stem + f".{extension}" in names:
                metadata = json.loads(package.read(stem + ".module"))
                recorded = {f["sha256"] for variant in metadata["variants"] for f in variant.get("files", [])
                            if f["name"] == f"{module}-{version}.{extension}"}
                actual = sha256(package.read(stem + f".{extension}"))
                if recorded != {actual}:
                    errors.append(f"{module}'s module metadata records {sorted(recorded)}, the artifact is {actual}.")
        module_folders = tuple(f"{GROUP_PATH}/{module}/" for module in modules)
        unexpected = sorted(name for name in names if name.startswith("maven/") and not name.startswith(module_folders))
        if unexpected:
            errors.append(f"Files outside the two modules in maven/: {unexpected}")

        compose_pom = f"{GROUP_PATH}/oahu-compose/{version}/oahu-compose-{version}.pom"
        if compose_pom in names:
            pom = ElementTree.fromstring(package.read(compose_pom))
            runtime = [d for d in pom.iter() if d.tag.endswith("dependency")
                       and d.findtext("{*}groupId") == "com.adamessenmacher.oahu"
                       and d.findtext("{*}artifactId") == "oahu-runtime"]
            if [d.findtext("{*}version") for d in runtime] != [version]:
                errors.append(f"oahu-compose's POM does not depend on oahu-runtime {version}.")

        # One set of bytes: the jar the binding's .aar gives the app is the jar in the maven folder.
        runtime_jar = f"{GROUP_PATH}/oahu-runtime/{version}/oahu-runtime-{version}.jar"
        archives = [name for name in libraries if name.endswith("/AdamE.Oahu.Android.aar")]
        if runtime_jar in names and archives:
            with zipfile.ZipFile(io.BytesIO(package.read(archives[0]))) as aar:
                app_jars = {sha256(aar.read(name)) for name in aar.namelist() if name.endswith(".jar")}
            if app_jars != {sha256(package.read(runtime_jar))}:
                errors.append(f"The jars in {archives[0]} ({sorted(app_jars)}) are not the maven folder's runtime jar.")
        # And the Compose AAR the app gets is the maven folder's.
        maven_aar = f"{GROUP_PATH}/oahu-compose/{version}/{compose_aar}"
        app_aars = [name for name in libraries if name.endswith("/" + compose_aar)]
        if maven_aar in names and app_aars and sha256(package.read(app_aars[0])) != sha256(package.read(maven_aar)):
            errors.append(f"{app_aars[0]} is not the maven folder's {compose_aar}.")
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

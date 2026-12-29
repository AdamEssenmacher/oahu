"""Assemble both dotnet new templates from a single copy of each host."""
import json
from pathlib import Path
import shutil
import sys

ROOT = Path(__file__).resolve().parents[3]
SOURCE = ROOT / "templates"
SAMPLE = ROOT / "samples/ReferenceApp"
PLATFORMS = {"ios": "iOS", "android": "Android"}
PROJECTS = ("Contracts", "Shared", "Previews", "Tests")


def copy_tree(source, destination):
    shutil.copytree(source, destination, dirs_exist_ok=True, ignore=shutil.ignore_patterns(
        "bin", "obj", "build", "Generated", "generated", ".build", ".swiftpm", ".gradle", ".kotlin",
        ".oahu", ".idea", ".vs", ".vscode", "DerivedData", "xcuserdata", "*.user", ".DS_Store", "local.properties", "oahu.local.properties"))


def write(path, text):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


def replace(path, token, value):
    text = path.read_text(encoding="utf-8")
    if token not in text:
        raise ValueError(f"Expected {token} in {path}")
    write(path, text.replace(token, value))


def reference(project, host):
    path = f"../TemplateApp.{project}/TemplateApp.{project}.csproj"
    option = project.lower()
    extra = ' OahuPreview="true" ReferenceOutputAssembly="false"' if project == "Previews" else ""
    condition = f' Condition="Exists(\'{path}\')"' if extra and host else ""
    default = f'        <ProjectReference Include="{path}"{extra}{condition} />'
    if not host:
        return default
    # Only the conventional preview project is optional. Preserve an explicit
    # reference even if the path is wrong, so CheckOahuSetup can report it.
    return f'''        <!--#if ({option} != "") -->
        <ProjectReference Include="__{option}__"{extra} />
        <!--#else -->
{default}
        <!--#endif -->'''


def configuration(host):
    kind = "host" if host else "app"
    symbols = {
        "platform": {
            "type": "parameter", "datatype": "choice", "isRequired": True,
            "description": "Choose one host." if host else "Choose one or more hosts.",
            "choices": [{"choice": key} for key in PLATFORMS],
            "allowMultipleValues": not host,
        },
        "projectName": {"type": "derived", "valueSource": "name", "valueTransform": "projectId",
                        "fileRename": "TemplateApp", "replaces": "TemplateApp"},
        "appId": {"type": "derived", "valueSource": "projectName", "valueTransform": "packageId",
                  "replaces": "__APPID__"},
    }
    if host:
        for option in ("contracts", "shared", "previews"):
            symbols[option] = {
                "type": "parameter", "datatype": "text", "defaultValue": "",
                "description": f"Path to the {option} project from the new host project directory.",
            }
            symbols[option + "Path"] = {"type": "derived", "valueSource": option,
                                       "valueTransform": "xmlEncode", "replaces": f"__{option}__"}
    actions = [{
        "actionId": "CB9A6CF3-4F5C-4860-B9D2-03A574959774",
        "condition": '(platform == "android")', "args": {"+x": "**/gradlew"},
        "description": "Make the Android Gradle wrapper executable.",
        "manualInstructions": [{"text": "Run chmod +x gradlew in the Android host folder."}],
    }]
    if host:
        actions.append({
            "actionId": "D396686C-DE0E-4DE6-906D-291CD29FC5DE",
            "description": "Add the host to the solution.", "args": {"inRoot": "true"},
            "manualInstructions": [{"text": "Run dotnet sln <solution> add <host.csproj>. See the host README."}],
        })
    return {
        "author": "Adam Essenmacher", "identity": "AdamE.Oahu.Templates." + kind.title(),
        # The SDK shows the template name, but omits the choices when --platform is missing.
        "name": f"OAHU native {kind} ({', '.join(PLATFORMS.values())})",
        "shortName": "oahu-" + kind, "classifications": ["OAHU"],
        "tags": {"language": "C#", "type": "project"}, "preferNameDirectory": not host,
        "symbols": symbols,
        "forms": {
            "ascii": {"identifier": "replace", "pattern": "[^a-zA-Z0-9_]", "replacement": "_"},
            "projectId": {"identifier": "chain", "steps": ["safe_name", "ascii"]},
            "alphanumeric": {"identifier": "replace", "pattern": "[^a-zA-Z0-9]", "replacement": ""},
            "packageId": {"identifier": "chain", "steps": ["alphanumeric", "lowerCase"]},
        },
        "sources": [{
            "copyOnly": ["**/gradlew", "**/gradlew.bat", "**/gradle/wrapper/**"],
            "modifiers": [{"condition": f'!(platform == "{key}")', "exclude": [f"TemplateApp.{name}/**"]}
                          for key, name in PLATFORMS.items()],
        }],
        "primaryOutputs": [{"path": f"TemplateApp.{name}/TemplateApp.{name}.csproj",
                            "condition": f'(platform == "{key}")'} for key, name in PLATFORMS.items()],
        "postActions": actions,
    }


def stage(output, version, host):
    kind = "host" if host else "app"
    dest = output / ("oahu-" + kind)
    if not host:
        copy_tree(SOURCE / "app", dest)
        replace(dest / "Directory.Build.props", "__OAHU_VERSION__", version)
        solution = ["<Solution>"]
        for name in PROJECTS:
            solution.append(f'  <Project Path="TemplateApp.{name}/TemplateApp.{name}.csproj" />')
    refs = "\n".join(reference(name, host) for name in ("Contracts", "Shared", "Previews"))
    for key, name in PLATFORMS.items():
        source = SOURCE / "platforms" / key
        folder = dest / f"TemplateApp.{name}"
        copy_tree(source / "common", folder)
        copy_tree(source / kind, folder)
        replace(folder / f"TemplateApp.{name}.csproj", "__REFERENCES__", refs)
        # Reuse the wrapper, catalog and tooling files already tested by the public app.
        if key == "android":
            for file in ("gradlew", "gradlew.bat", "gradle.properties", "settings.gradle.kts", "build.gradle.kts",
                         "gradle/libs.versions.toml", "gradle/wrapper/gradle-wrapper.jar",
                         "gradle/wrapper/gradle-wrapper.properties", "Resources/values/styles.xml"):
                (folder / file).parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(SAMPLE / name / file, folder / file)
        shutil.copyfile(SAMPLE / name / ".gitignore", folder / ".gitignore")
        if host:
            shutil.copyfile(SOURCE / "host/README.md", folder / "README.md")
            replace(folder / "README.md", "__HOST__", name)
        else:
            solution.extend([f'  <!--#if (platform == "{key}") -->',
                             f'  <Project Path="TemplateApp.{name}/TemplateApp.{name}.csproj" />',
                             "  <!--#endif -->"])
    if not host:
        write(dest / "TemplateApp.slnx", "\n".join([*solution, "</Solution>", ""]))
    write(dest / ".template.config/template.json", json.dumps(configuration(host), indent=2) + "\n")


if __name__ == "__main__":
    for existing in (False, True):
        stage(Path(sys.argv[1]), sys.argv[2], existing)

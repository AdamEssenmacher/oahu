"""Makes the app of docs/getting-started-blazor.md in an empty folder, as a reader of the guide does.

It runs the guide's block that creates the project, copies the files the guide links to in the reference app, and
writes each other block of code to the file that the line before it names: "Create `FILE`", "Replace `FILE`" or "Add
this line to `FILE`". A block of code that no such line names is an error, so no code of the guide goes unbuilt.

Usage: python3 guide_app.py FOLDER. The folder has the NuGet.config that says where Oahu's packages come from.
"""

import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
SAMPLE = ROOT / "samples/ReferenceApp"
CREATES = "dotnet new blazorwasm"


def blocks(text):
    """Each fenced block, as its language, its content and the last line of text before it."""
    for match in re.finditer(r"^```(\w+)\n(.*?)^```$", text, re.MULTILINE | re.DOTALL):
        yield match[1], match[2], text[:match.start()].rstrip().rsplit("\n", 1)[-1]


def main(folder):
    text = (ROOT / "docs/getting-started-blazor.md").read_text()
    commands = [content for language, content, _ in blocks(text) if language == "sh" and CREATES in content]
    if len(commands) != 1:
        sys.exit("The guide must have one block of commands that creates the project.")
    subprocess.run(["bash", "-euo", "pipefail", "-c", commands[0]], cwd=folder, check=True)
    app = folder / "ReferenceApp"
    for relative in re.findall(r"\]\(\.\./samples/ReferenceApp/([^)]+)\)", text):
        (app / relative).parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(SAMPLE / relative, app / relative)
    for language, content, before in blocks(text):
        if language == "sh":
            continue
        named = re.search(r"\b(Create|Replace|Add this line to) `([^`]+)`:$", before)
        if named is None:
            sys.exit(f"The guide does not say which file this block goes to: {content}")
        file = app / named[2]
        if file.exists() != (named[1] != "Create"):
            sys.exit(f"The guide says {named[0]} and the file {'exists' if file.exists() else 'does not exist'}.")
        file.parent.mkdir(parents=True, exist_ok=True)
        with file.open("a" if named[1].startswith("Add") else "w") as output:
            output.write(content)
        print(named[1], named[2])


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    main(Path(sys.argv[1]).resolve())

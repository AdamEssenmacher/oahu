"""Pack and exercise an installed tool without touching the user's tool manifest."""
import json
import os
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]


def run(cwd, *args, exit_code=0):
    result = subprocess.run(args, cwd=cwd, text=True, capture_output=True, timeout=240)
    if result.returncode != exit_code:
        raise RuntimeError(f"{args} in {cwd} returned {result.returncode}\n{result.stdout}\n{result.stderr}")
    return result.stdout


def cli(cwd, *args, exit_code=0):
    data = json.loads(run(cwd, TOOL, *args, "--json", exit_code=exit_code))
    assert data["schemaVersion"] == 1
    assert (data["outcome"] == "failed") == (exit_code != 0)
    return data


with tempfile.TemporaryDirectory(prefix="oahu cli ") as tmp:
    root = Path(tmp).resolve()
    package = root / "package"
    run(ROOT, "dotnet", "pack", "src/cli/AdamE.Oahu.Cli", "-c", "Release",
        "-p:Version=0.1.0-cli.1", "-o", package)
    run(root, "dotnet", "tool", "install", "AdamE.Oahu.Cli", "--tool-path", root / "tools",
        "--source", package, "--version", "0.1.0-cli.1")
    TOOL = root / "tools" / ("oahu.exe" if os.name == "nt" else "oahu")
    assert "Usage: oahu" in run(root, TOOL, "--help")
    assert cli(root, "--version")["data"]["version"] == "0.1.0-cli.1"
    assert cli(root, "unknown", exit_code=2)["diagnostics"][0]["code"] == "OAHUCLI022"
    print("PASS installed CLI")

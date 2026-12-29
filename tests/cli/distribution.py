"""Verify the local preview ZIP and its packaging checks without running platform toolchains."""
import hashlib
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile

PACK = Path(__file__).resolve().parents[2] / "src/cli/pack-preview.py"


def check(path):
    with ZipFile(path) as bundle:
        assert bundle.testzip() is None
        files = {key: bundle.read(key) for key in bundle.namelist()}
    sums = files.pop("SHA256SUMS").decode().splitlines()
    assert sums == [f"{hashlib.sha256(data).hexdigest()}  {name}" for name, data in sorted(files.items())]
    assert "@VERSION@" not in files["README.md"].decode()
    packages = {name: data for name, data in files.items() if name.endswith(".nupkg")}
    assert len(packages) == 7
    assert {"NuGet.config", "docs/cli.md", "docs/cli-init-android.md", "docs/cli-init-ios.md"} <= files.keys()
    template, = [name for name in packages if name.startswith("AdamE.Oahu.Templates.")]
    version = template[len("AdamE.Oahu.Templates."):-len(".nupkg")]
    with TemporaryDirectory(prefix="oahu distribution ") as tmp:
        folder = Path(tmp)
        (folder / "feed").mkdir()
        for name, data in packages.items():
            (folder / name).write_bytes(data)
        (folder / "feed/unrelated.nupkg").write_text("ignore")
        output = folder / "out"
        cmd = [sys.executable, PACK, "--output", output, "--packages", folder, "--version", version]
        subprocess.run(cmd, check=True)
        result = output / ("OAHU-" + version + ".zip")
        saved = result.read_bytes()
        with ZipFile(result) as rebuilt:
            assert {n: rebuilt.read(n) for n in rebuilt.namelist() if n.endswith(".nupkg")} == packages
        # A wrong package with a matching filename must fail before replacing the working distribution.
        (folder / template).write_bytes(packages[f"feed/AdamE.Oahu.Cli.{version}.nupkg"])
        assert subprocess.run(cmd, capture_output=True).returncode != 0
        assert result.read_bytes() == saved
    print("PASS archive checksums, package selection and rejected replacement")


if __name__ == "__main__":
    check(Path(sys.argv[1]))

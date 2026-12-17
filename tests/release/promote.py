"""Authorize a completed candidate and compare signed public payloads before resuming a push."""
import argparse
import datetime
from hashlib import sha256
from io import BytesIO
import json
import os
from pathlib import Path
import subprocess
import time
from urllib.error import HTTPError
from urllib.request import urlopen
from zipfile import ZipFile

from candidate import BUILD, IDS, ROOT, require, verify

CHECKS = ("counter", "editing", "autofill", "navigation", "planner", "cancellation", "accessibility", "motion")
SOURCE = "https://api.nuget.org/v3/index.json"


def check_evidence(record, digest):
    require(record["manifest"] == digest, "Stale hardware evidence")
    for platform in ("iPhone", "Android"):
        device = record[platform]
        require(datetime.date.fromisoformat(device["date"]) <= datetime.date.today(), "Future evidence")
        require(device["model"].strip() and device["os"].strip() and device["physical"] is True,
                f"Missing physical {platform} device")
        configuration = "Native AOT" if platform == "iPhone" else "CoreCLR ReadyToRun"
        require(device["release"] == configuration, f"Wrong {platform} configuration")
        require(not device["defects"], f"Resolve open {platform} defects first")
        for name in CHECKS:
            result = device["checks"][name]
            require(result["pass"] is True and result["observation"].strip(),
                    f"Missing or failed {platform} check: {name}")


def check_run(run, jobs, manifest, run_id):
    require(run["path"] == ".github/workflows/candidate.yml" and run["event"] == "workflow_dispatch"
            and run["head_branch"] == "main" and run["head_sha"] == manifest["commit"]
            and run["repository"]["full_name"] == "AdamEssenmacher/oahu"
            and run["head_repository"]["full_name"] == run["repository"]["full_name"]
            and run["conclusion"] == "success" and str(run["id"]) == manifest["run"] == run_id
            and str(run["run_attempt"]) == manifest["attempt"], "Untrusted or superseded candidate run")
    require(any(job["name"] == "Qualified preview" for job in jobs)
            and all(job["conclusion"] == "success" for job in jobs), "Failed or skipped qualification job")


def authorize(manifest, digest, run_id):
    require(run_id.isdecimal(), "Invalid run ID")
    path = f"repos/AdamEssenmacher/oahu/actions/runs/{run_id}"
    run = json.loads(subprocess.check_output(["gh", "api", path]))
    pages = json.loads(subprocess.check_output(["gh", "api", "--paginate", "--slurp", path + "/jobs?per_page=100"]))
    check_run(run, [job for page in pages for job in page["jobs"]], manifest, run_id)
    subprocess.run(["git", "merge-base", "--is-ancestor", manifest["commit"], "HEAD"], cwd=ROOT, check=True)
    evidence = ROOT / "docs/releases" / (manifest["version"] + ".json")
    # A merged device record is separate from the revision installed on the phones.
    changed = subprocess.check_output(["git", "diff", "--name-only", "-z", manifest["commit"], "HEAD"],
                                      cwd=ROOT, text=True).strip("\0").split("\0")
    require(changed == [evidence.relative_to(ROOT).as_posix()], "Expected a main change limited to this evidence")
    require(evidence.with_suffix(".md").is_file(), "Missing preview notes")
    check_evidence(json.loads(evidence.read_text()), digest)


def payload(data):
    # NuGet.org repository-signs the submitted ZIP. Compare every other entry by path and content.
    with ZipFile(BytesIO(data)) as archive:
        require(len(set(archive.namelist())) == len(archive.namelist()), "Duplicate ZIP entry")
        return {name: sha256(archive.read(name)).digest() for name in archive.namelist()
                if name != ".signature.p7s"}


def remote(path, name, version):
    url = f"https://api.nuget.org/v3-flatcontainer/{name.lower()}/{version}/{path.name.lower()}"
    try:
        with urlopen(url, timeout=60) as response:
            data = response.read()
    except HTTPError as error:
        if error.code == 404:
            return False
        raise
    require(payload(path.read_bytes()) == payload(data), f"Different public payload for {path.name}")
    return True


def push(path, symbols=False):
    command = ["dotnet", "nuget", "push", str(path), "--source", SOURCE, "--api-key", os.environ["NUGET_API_KEY"]]
    # A resumed symbol upload can race processing of its first upload. The primary must already match.
    command.append("--skip-duplicate" if symbols else "--no-symbols")
    require(subprocess.run(command).returncode == 0, f"Could not publish {path.name}")


def distribute(feed, version, publish, retries=60):
    paths = {name: feed / f"{name}.{version}.nupkg" for name in IDS}
    # Check the whole set for conflicts before the first upload.
    existing = {name for name, path in paths.items() if remote(path, name, version)}
    if publish:
        for name, path in paths.items():
            if name not in existing:
                push(path)
            if name != BUILD:
                push(path.with_suffix(".snupkg"), symbols=True)
    pending = set(paths) - existing
    for attempt in range(retries):
        pending = {name for name in pending if not remote(paths[name], name, version)}
        if not pending:
            return
        if attempt + 1 < retries:
            time.sleep(15)
    raise ValueError("Still waiting for indexing: " + ", ".join(sorted(pending)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("feed", type=Path)
    parser.add_argument("digest")
    parser.add_argument("run_id")
    parser.add_argument("--publish", action="store_true")
    args = parser.parse_args()
    candidate = verify(args.feed, args.digest)
    authorize(candidate, args.digest, args.run_id)
    if args.publish:
        distribute(args.feed, candidate["version"], True)
        print("All five NuGet.org payloads match the candidate.")
    else:
        print(candidate["version"])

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
from release_tag import check_tag

CHECKS = ("counter", "editing", "autofill", "navigation", "planner", "cancellation", "accessibility", "motion")
SOURCE = "https://api.nuget.org/v3/index.json"
SCRIPT = "tests/release/promote.py"


def check_evidence(record, digest, *, assembled_on, utc_today=None):
    # A tester records a local day, which may be a day either side of UTC.
    today = utc_today or datetime.datetime.now(datetime.timezone.utc).date()
    require(record["manifest"] == digest, "Stale hardware evidence")
    for platform in ("iPhone", "Android"):
        device = record[platform]
        tested = datetime.date.fromisoformat(device["date"])
        require(tested >= assembled_on - datetime.timedelta(days=1), f"{platform} evidence predates assembly")
        require(tested <= today + datetime.timedelta(days=1), "Future evidence")
        require(device["model"].strip() and device["os"].strip() and device["physical"] is True,
                f"Missing physical {platform} device")
        configuration = "Native AOT" if platform == "iPhone" else "CoreCLR ReadyToRun"
        require(device["release"] == configuration, f"Wrong {platform} configuration")
        require(not device["defects"], f"Resolve open {platform} defects first")
        for name in CHECKS:
            result = device["checks"][name]
            require(result["pass"] is True and result["observation"].strip(),
                    f"Missing or failed {platform} check: {name}")


def assembly_job(jobs):
    # GitHub assigns a new job ID and attempt to a carried-over success but
    # preserves the original execution times. A real rebuild has a new interval.
    builds = [job for job in jobs if job["name"] == "Assemble candidate"]
    require(builds and len({job["run_attempt"] for job in builds}) == len(builds),
            "Missing or ambiguous candidate assembly")
    latest = max(builds, key=lambda job: job["run_attempt"])
    require(latest["conclusion"] == "success" and latest.get("started_at") and latest.get("completed_at"),
            "Missing successful candidate assembly")
    return min((job for job in builds
                if job["conclusion"] == "success" and job.get("started_at") == latest["started_at"]
                and job.get("completed_at") == latest["completed_at"]), key=lambda job: job["run_attempt"])


def check_run(run, jobs, manifest, run_id):
    require(run["path"] == ".github/workflows/candidate.yml" and run["event"] == "workflow_dispatch"
            and run["head_branch"] == "main" and run["head_sha"] == manifest["commit"]
            and run["repository"]["full_name"] == "AdamEssenmacher/oahu"
            and run["head_repository"]["full_name"] == run["repository"]["full_name"]
            and run["conclusion"] == "success" and str(run["id"]) == manifest["run"] == run_id
            and run["run_attempt"] >= 1, "Untrusted candidate run")
    # A failed-job retry keeps the successful assembly from an earlier attempt.
    # Consider each job's newest execution, including any skipped or failed leg.
    attempts = {}
    for job in jobs:
        attempt = job["run_attempt"]
        require(1 <= attempt <= run["run_attempt"], "Invalid job attempt")
        attempts[job["name"]] = max(attempts.get(job["name"], 0), attempt)
    require(attempts.get("Qualified preview") == run["run_attempt"], "Missing final qualification")
    assembly = assembly_job(jobs)
    require(str(assembly["run_attempt"]) == manifest["attempt"], "Superseded candidate assembly")
    require(all(job["conclusion"] == "success" for job in jobs
                if job["run_attempt"] == attempts[job["name"]]), "Failed or skipped qualification job")
    completed = datetime.datetime.fromisoformat(assembly["completed_at"].replace("Z", "+00:00"))
    require(completed.tzinfo is not None, "Assembly completion time needs a time zone")
    return completed.astimezone(datetime.timezone.utc).date()


def check_main():
    head = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    live = subprocess.check_output(["gh", "api", "repos/AdamEssenmacher/oahu/git/ref/heads/main",
                                    "--jq", ".object.sha"], text=True).strip()
    require(live == head, "Main changed since dispatch. Review the latest evidence and dispatch again.")


def list_jobs(path, attempts=3, pause=5):
    # GitHub ends a request after ten seconds with a server error. One page of 100 jobs took
    # longer for a run with three attempts, so read small pages and try again after a failure.
    for attempt in range(attempts):
        try:
            pages = json.loads(subprocess.check_output(["gh", "api", "--paginate", "--slurp",
                                                        path + "/jobs?filter=all&per_page=20"]))
            return [job for page in pages for job in page["jobs"]]
        except subprocess.CalledProcessError:
            if attempt + 1 == attempts:
                raise
            time.sleep(pause)


def check_changed(changed, evidence):
    # A merged device record is separate from the revision installed on the phones.
    # This script always runs from main and belongs to no package.
    require(evidence in changed and set(changed) <= {evidence, SCRIPT},
            "Expected a main change limited to this evidence and this script")


def authorize(manifest, digest, run_id):
    require(run_id.isdecimal(), "Invalid run ID")
    path = f"repos/AdamEssenmacher/oahu/actions/runs/{run_id}"
    run = json.loads(subprocess.check_output(["gh", "api", path]))
    assembled_on = check_run(run, list_jobs(path), manifest, run_id)
    subprocess.run(["git", "merge-base", "--is-ancestor", manifest["commit"], "HEAD"], cwd=ROOT, check=True)
    evidence = ROOT / "docs/releases" / (manifest["version"] + ".json")
    changed = subprocess.check_output(["git", "diff", "--name-only", "-z", manifest["commit"], "HEAD"],
                                      cwd=ROOT, text=True).strip("\0").split("\0")
    check_changed(changed, evidence.relative_to(ROOT).as_posix())
    require(evidence.with_suffix(".md").is_file(), "Missing preview notes")
    check_evidence(json.loads(evidence.read_text()), digest, assembled_on=assembled_on)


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


def distribute(feed, version, revision, retries=60):
    paths = {name: feed / f"{name}.{version}.nupkg" for name in IDS}
    # Check the whole set for conflicts before the first upload.
    existing = {name for name, path in paths.items() if remote(path, name, version)}
    check_tag(version, revision)
    check_main()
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
        distribute(args.feed, candidate["version"], candidate["commit"])
        print("All five NuGet.org payloads match the candidate.")
    else:
        check_tag(candidate["version"], candidate["commit"])
        check_main()
        print(candidate["version"])

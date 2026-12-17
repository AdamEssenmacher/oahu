"""Check the exact preview tag before upload and again before release notes."""
import json
import re
import subprocess
import sys

from candidate import require, validate_version

GIT = "repos/AdamEssenmacher/oahu/git"


def api(path, *args):
    return json.loads(subprocess.check_output(["gh", "api", f"{GIT}/{path}", *args]))


def target(tag):
    refs = api(f"matching-refs/tags/{tag}")
    exact = [ref["object"] for ref in refs if ref["ref"] == f"refs/tags/{tag}"]
    if not exact:
        return None
    obj, = exact
    while obj["type"] == "tag":
        obj = api("tags/" + obj["sha"])["object"]
    require(obj["type"] == "commit", f"{tag} does not point to a commit")
    return obj["sha"]


def check_tag(version, revision, *, create=False):
    validate_version(version)
    require(re.fullmatch("[a-f0-9]{40}", revision), "Expected a full revision")
    tag = "v" + version
    commit = target(tag)
    if commit is None:
        if not create:
            return
        api("refs", "--method", "POST", "-f", f"ref=refs/tags/{tag}", "-f", f"sha={revision}")
        commit = target(tag)
    require(commit == revision, f"Expected {tag} at {revision}, found {commit}")


if __name__ == "__main__":
    check_tag(sys.argv[1], sys.argv[2], create=True)

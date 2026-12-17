"""Exercise release refusal and interrupted publication without network access."""
from copy import deepcopy
from io import BytesIO
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

import candidate
import consumer
import promote

VERSION = "0.1.0-preview.1"
SHA = "a" * 40
DIGEST = "b" * 64


def archive(entries):
    data = BytesIO()
    with ZipFile(data, "w") as package:
        for name, value in entries.items():
            package.writestr(name, value)
    return data.getvalue()


class CandidateTests(unittest.TestCase):
    def test_inventory_and_versions(self):
        expected = candidate.inventory(VERSION)
        self.assertEqual(9, len(expected))
        self.assertEqual(set(candidate.IDS), set(expected.values()))
        self.assertNotIn(f"AdamE.Oahu.Build.{VERSION}.snupkg", expected)
        for version in ["0.0.0-local", "0.1", "0.1.0", "0.1.0-preview.01", VERSION + "+sha", "../other"]:
            with self.assertRaises(ValueError):
                candidate.inventory(version)

    def test_missing_extra_and_changed_files(self):
        import json
        with tempfile.TemporaryDirectory() as work, patch.object(candidate, "inspect"):
            feed = Path(work)
            for filename in candidate.inventory(VERSION):
                (feed / filename).write_bytes(b"candidate")
            manifest = feed / "manifest.json"
            manifest.write_text(json.dumps(dict(version=VERSION, commit=SHA, files=candidate.files(feed, VERSION, SHA))))
            digest = candidate.digest(manifest)
            candidate.verify(feed, digest)
            with self.assertRaises(ValueError):
                candidate.verify(feed, "wrong digest")
            extra = feed / "extra.nupkg"
            extra.touch()
            with self.assertRaises(ValueError):
                candidate.verify(feed, digest)
            extra.unlink()
            symbol = next(feed.glob("*.snupkg"))
            symbol.write_bytes(b"other")
            with self.assertRaises(ValueError):
                candidate.verify(feed, digest)
            symbol.unlink()
            with self.assertRaises(ValueError):
                candidate.verify(feed, digest)

    def test_mismatched_version_and_revision(self):
        with tempfile.TemporaryDirectory() as work:
            package = Path(work) / "wrong.nupkg"
            package.write_bytes(archive({"AdamE.Oahu.nuspec":
                f'<package><metadata><id>AdamE.Oahu</id><version>{VERSION}</version>'
                f'<repository url="{candidate.REPO}" commit="{SHA}"/></metadata></package>'}))
            for version, commit in [(VERSION, "b" * 40), ("0.2.0-preview.1", SHA)]:
                with self.assertRaises(ValueError):
                    candidate.inspect(package, candidate.CORE, version, commit)

    def test_stale_archive_or_external_project_fails_a_guide(self):
        import json
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            app = root / "app"
            app.mkdir()
            (app / "project.assets.json").write_text(json.dumps(dict(libraries={}, project=dict(restore=dict(frameworks={})))))
            package = root / "cached.nupkg"
            package.write_bytes(b"old")
            manifest = {"files": {f"{candidate.CORE}.{VERSION}.nupkg": {"sha256": "a" * 64}}}
            with self.assertRaisesRegex(ValueError, "Wrong bytes"):
                consumer.check_restore(app, {candidate.CORE: package}, manifest, VERSION)
            framework = dict(projectReferences={str(root / "other.csproj"): {}})
            restore = dict(frameworks={"net11.0": framework})
            (app / "project.assets.json").write_text(json.dumps(dict(project=dict(restore=restore), libraries={})))
            with self.assertRaisesRegex(ValueError, "External project"):
                consumer.check_restore(app, {}, None, VERSION)

    def test_skipped_and_untrusted_runs(self):
        repo = dict(full_name="AdamEssenmacher/oahu")
        run = dict(path=".github/workflows/candidate.yml", event="workflow_dispatch", head_branch="main",
                   head_sha=SHA, repository=repo, head_repository=repo, conclusion="success", id=123, run_attempt=1)
        manifest = dict(commit=SHA, run="123", attempt="1")
        jobs = [dict(name="Qualified preview", conclusion="success")]
        promote.check_run(run, jobs, manifest, "123")
        for changes in [dict(head_branch="topic"), dict(run_attempt=2), dict(event="pull_request"),
                        dict(conclusion="failure"), dict(head_sha="c" * 40), dict(path="other.yml")]:
            with self.assertRaises(ValueError):
                promote.check_run({**run, **changes}, jobs, manifest, "123")
        for other in [[], jobs + [dict(name="iOS", conclusion="skipped")]]:
            with self.assertRaises(ValueError):
                promote.check_run(run, other, manifest, "123")

    def test_phone_records_belong_to_this_candidate(self):
        device = dict(date="2025-01-01", model="Test", os="Test", physical=True, defects=[],
                      checks={key: {"pass": True, "observation": "Observed"} for key in promote.CHECKS})
        record = dict(manifest=DIGEST, iPhone=dict(device, release="Native AOT"),
                      Android=dict(deepcopy(device), release="CoreCLR ReadyToRun"))
        promote.check_evidence(record, DIGEST)
        with self.assertRaises(ValueError):
            promote.check_evidence(record, "stale")
        record["Android"]["physical"] = False
        with self.assertRaises(ValueError):
            promote.check_evidence(record, DIGEST)
        record["Android"]["physical"] = True
        record["iPhone"]["checks"]["editing"]["pass"] = False
        with self.assertRaises(ValueError):
            promote.check_evidence(record, DIGEST)

    def test_repository_signature_and_changed_payload(self):
        original = promote.payload(archive({"lib/a.dll": b"content"}))
        self.assertEqual(original, promote.payload(archive({"lib/a.dll": b"content", ".signature.p7s": b"signed"})))
        self.assertNotEqual(original, promote.payload(archive({"lib/a.dll": b"changed"})))

    def test_interrupted_upload_and_resume(self):
        uploaded = set()
        calls = []

        def push(path, symbols=False):
            if not symbols:
                self.assertNotIn(path, uploaded)
                uploaded.add(path)
                calls.append(path)
                if len(calls) == 2:
                    raise ValueError("interrupted")

        with patch.object(promote, "remote", lambda path, *_: path in uploaded), patch.object(promote, "push", push):
            with self.assertRaisesRegex(ValueError, "interrupted"):
                promote.distribute(Path("feed"), VERSION, True)
            promote.distribute(Path("feed"), VERSION, True)
            self.assertEqual([p.name for p in calls], [f"{name}.{VERSION}.nupkg" for name in candidate.IDS])

    def test_collision_blocks_all_uploads(self):
        with patch.object(promote, "remote", side_effect=[False, False, ValueError("conflict")]), \
                patch.object(promote, "push") as push:
            with self.assertRaisesRegex(ValueError, "conflict"):
                promote.distribute(Path("feed"), VERSION, True)
            push.assert_not_called()

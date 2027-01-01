"""Exercise release refusal and interrupted publication without network access."""
from copy import deepcopy
from datetime import date
from io import BytesIO
from pathlib import Path
import runpy
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

import candidate
import consumer
import promote
import release_tag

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
    def test_ios_package_root_files_match_exactly(self):
        checker = runpy.run_path(str(candidate.ROOT / "tests/ios/package/check_package.py"))
        manifest = "AdamE.Oahu.iOS.nuspec"
        allowed = {manifest, "README.md", "icon.png", "[Content_Types].xml", "_rels/.rels",
                   "lib/net11.0-ios/AdamE.Oahu.iOS.dll"}
        extra = {"icon.png.bak", "icon.png/extra", "README.md.old", "[Content_Types].xml.bak", "lib.old/file"}
        self.assertEqual(sorted(extra), checker["unexpected_files"](allowed | extra, manifest))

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
        jobs = [dict(name="Assemble candidate", conclusion="success", run_attempt=1, id=11,
                     started_at="2026-12-16T19:38:19Z", completed_at="2026-12-16T19:41:33Z"),
                dict(name="Qualified preview", conclusion="success", run_attempt=1)]
        promote.check_run(run, jobs, manifest, "123")
        for changes in [dict(head_branch="topic"), dict(run_attempt=2), dict(event="pull_request"),
                        dict(conclusion="failure"), dict(head_sha="c" * 40), dict(path="other.yml")]:
            with self.assertRaises(ValueError):
                promote.check_run({**run, **changes}, jobs, manifest, "123")
        for other in [[], jobs[1:], jobs + [dict(name="iOS", conclusion="skipped", run_attempt=1)]]:
            with self.assertRaises(ValueError):
                promote.check_run(run, other, manifest, "123")

        retry = dict(run, run_attempt=2)
        retried = [jobs[0], dict(jobs[1], conclusion="failure"), dict(jobs[1], run_attempt=2),
                   dict(name="iPad", conclusion="failure", run_attempt=1),
                   dict(name="iPad", conclusion="success", run_attempt=2)]
        promote.check_run(retry, retried, manifest, "123")
        with self.assertRaisesRegex(ValueError, "Failed or skipped"):
            promote.check_run(retry, retried[:-1], manifest, "123")
        copied = dict(jobs[0], id=22, run_attempt=2)
        self.assertEqual(date(2026, 12, 16), promote.check_run(retry, [copied, *retried], manifest, "123"))
        with self.assertRaisesRegex(ValueError, "Superseded"):
            promote.check_run(retry, [copied, *retried], dict(manifest, attempt="2"), "123")
        with self.assertRaisesRegex(ValueError, "Missing successful"):
            promote.check_run(retry, [dict(copied, started_at=None), *retried], manifest, "123")
        rebuilt = retried + [dict(copied, started_at="2026-12-19T23:59:09Z", completed_at="2026-12-20T00:16:52Z")]
        with self.assertRaisesRegex(ValueError, "Superseded"):
            promote.check_run(retry, rebuilt, manifest, "123")
        self.assertEqual(date(2026, 12, 20), promote.check_run(retry, rebuilt, dict(manifest, attempt="2"), "123"))

    def test_changed_main_or_tag_stops_every_upload(self):
        with patch.object(promote, "remote", return_value=False), patch.object(promote, "push") as push:
            with patch("release_tag.target", return_value="b" * 40):
                with self.assertRaisesRegex(ValueError, "Expected v"):
                    promote.distribute(Path("feed"), VERSION, SHA)
            with patch("release_tag.target", return_value=None), \
                    patch("promote.subprocess.check_output", side_effect=[SHA, "b" * 40]):
                with self.assertRaisesRegex(ValueError, "Main changed"):
                    promote.distribute(Path("feed"), VERSION, SHA)
            push.assert_not_called()
        with patch("promote.subprocess.check_output", side_effect=[SHA, SHA + "\n"]):
            promote.check_main()

    def test_job_list_is_read_in_small_pages_and_retried(self):
        pages = '[{"jobs": [{"id": 1}, {"id": 2}]}, {"jobs": [{"id": 3}]}]'
        failure = promote.subprocess.CalledProcessError(1, "gh")
        with patch("promote.subprocess.check_output", side_effect=[failure, failure, pages]) as request, \
                patch("promote.time.sleep") as sleep:
            self.assertEqual([{"id": 1}, {"id": 2}, {"id": 3}], promote.list_jobs("repos/o/r/actions/runs/1"))
        self.assertEqual(3, request.call_count)
        self.assertEqual(2, sleep.call_count)
        self.assertEqual("repos/o/r/actions/runs/1/jobs?filter=all&per_page=20", request.call_args.args[0][-1])
        with patch("promote.subprocess.check_output", side_effect=[failure] * 3) as request, \
                patch("promote.time.sleep"):
            with self.assertRaises(promote.subprocess.CalledProcessError):
                promote.list_jobs("repos/o/r/actions/runs/1")
        self.assertEqual(3, request.call_count)

    def test_main_differs_by_the_evidence_and_at_most_this_script(self):
        evidence = f"docs/releases/{VERSION}.json"
        promote.check_changed([evidence], evidence)
        promote.check_changed([evidence, "tests/release/promote.py"], evidence)
        for changed in ([""], ["tests/release/promote.py"], [evidence, "tests/release/candidate.py"],
                        [evidence, "tests/release/promote.py", "src/Oahu/Oahu.csproj"],
                        [f"docs/releases/{VERSION}.md"]):
            with self.subTest(changed=changed), self.assertRaisesRegex(ValueError, "limited to this evidence"):
                promote.check_changed(changed, evidence)

    def test_exact_and_annotated_tags(self):
        ref = f"refs/tags/v{VERSION}"
        commit = dict(type="commit", sha=SHA)
        tag = dict(type="tag", sha="c" * 40)
        prefix = dict(ref=ref + "0", object=dict(type="commit", sha="b" * 40))
        with patch("release_tag.api", return_value=[prefix]) as api:
            release_tag.check_tag(VERSION, SHA)
            api.assert_called_once()
        with patch("release_tag.api", side_effect=[[prefix, dict(ref=ref, object=tag)], dict(object=commit)]) as api:
            release_tag.check_tag(VERSION, SHA, create=True)
            self.assertEqual(2, api.call_count)
        with patch("release_tag.api", return_value=[dict(ref=ref, object=dict(type="tree", sha=SHA))]):
            with self.assertRaisesRegex(ValueError, "commit"):
                release_tag.check_tag(VERSION, SHA)

    def test_new_tag_is_read_back_before_release(self):
        for observed in [SHA, "c" * 40]:
            refs = [dict(ref=f"refs/tags/v{VERSION}", object=dict(type="commit", sha=observed))]
            with patch("release_tag.api", side_effect=[[], {}, refs]) as api:
                if observed == SHA:
                    release_tag.check_tag(VERSION, SHA, create=True)
                else:
                    with self.assertRaisesRegex(ValueError, "Expected v"):
                        release_tag.check_tag(VERSION, SHA, create=True)
                self.assertEqual(3, api.call_count)
                self.assertIn(f"sha={SHA}", api.call_args_list[1].args)
                self.assertIn("POST", api.call_args_list[1].args)

    def test_phone_records_belong_to_this_candidate(self):
        device = dict(date="2025-01-01", model="Test", os="Test", physical=True, defects=[],
                      checks={key: {"pass": True, "observation": "Observed"} for key in promote.CHECKS})
        record = dict(manifest=DIGEST, iPhone=dict(device, release="Native AOT"),
                      Android=dict(deepcopy(device), release="CoreCLR ReadyToRun"))
        assembled = date(2024, 12, 30)
        promote.check_evidence(record, DIGEST, assembled_on=assembled, utc_today=date(2024, 12, 31))
        with self.assertRaisesRegex(ValueError, "Future evidence"):
            promote.check_evidence(record, DIGEST, assembled_on=assembled, utc_today=date(2024, 12, 30))
        for platform in ("iPhone", "Android"):
            with self.subTest(platform=platform):
                prior = deepcopy(record)
                prior[platform]["date"] = "2024-12-29"
                promote.check_evidence(prior, DIGEST, assembled_on=assembled, utc_today=date(2025, 1, 1))
                prior[platform]["date"] = "2024-12-28"
                with self.assertRaisesRegex(ValueError, f"{platform} evidence predates assembly"):
                    promote.check_evidence(prior, DIGEST, assembled_on=assembled, utc_today=date(2025, 1, 1))
        with self.assertRaises(ValueError):
            promote.check_evidence(record, "stale", assembled_on=assembled)
        record["Android"]["physical"] = False
        with self.assertRaises(ValueError):
            promote.check_evidence(record, DIGEST, assembled_on=assembled)
        record["Android"]["physical"] = True
        record["iPhone"]["checks"]["editing"]["pass"] = False
        with self.assertRaises(ValueError):
            promote.check_evidence(record, DIGEST, assembled_on=assembled)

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

        with patch.object(promote, "remote", lambda path, *_: path in uploaded), patch.object(promote, "push", push), \
                patch.object(promote, "check_main"), patch.object(promote, "check_tag"):
            with self.assertRaisesRegex(ValueError, "interrupted"):
                promote.distribute(Path("feed"), VERSION, SHA)
            promote.distribute(Path("feed"), VERSION, SHA)
            self.assertEqual([p.name for p in calls], [f"{name}.{VERSION}.nupkg" for name in candidate.IDS])

    def test_collision_blocks_all_uploads(self):
        with patch.object(promote, "remote", side_effect=[False, False, ValueError("conflict")]), \
                patch.object(promote, "push") as push:
            with self.assertRaisesRegex(ValueError, "conflict"):
                promote.distribute(Path("feed"), VERSION, SHA)
            push.assert_not_called()

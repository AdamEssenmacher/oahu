"""Exercise the guide and phone checks without requiring a connected device."""
from pathlib import Path
import re
import tempfile
import unittest
from unittest.mock import patch

import candidate
import consumer

VERSION = "0.1.0-preview.1"


def guide_version():
    # Each preview updates the guides, so read their version. The candidate's guides job checks it.
    text = (candidate.ROOT / "docs/getting-started-testing.md").read_text()
    version, = re.findall(r"^dotnet add package AdamE\.Oahu\.Testing --version (\S+)$", text, re.M)
    return version


class ConsumerTests(unittest.TestCase):
    def test_guide_feed_is_pinned_before_copy(self):
        with tempfile.TemporaryDirectory() as work:
            feed = Path(work)
            (feed / "manifest.json").write_text("{}")
            self.assertIsNone(consumer.approved_feed(None, None, VERSION))
            for path, expected in ((feed, None), (None, "digest"), (feed, "wrong")):
                with self.assertRaises(ValueError):
                    consumer.approved_feed(path, expected, VERSION)
            with patch.object(consumer, "verify", return_value={"version": "0.1.0-preview.2"}):
                with self.assertRaisesRegex(ValueError, "version mismatch"):
                    consumer.approved_feed(feed, "digest", VERSION)

    def test_copied_and_cached_bytes_are_bound_to_the_manifest(self):
        with tempfile.TemporaryDirectory() as work:
            package = Path(work) / f"{candidate.CORE}.{VERSION}.nupkg"
            package.write_bytes(b"approved")
            manifest = {"files": {package.name: {"sha256": candidate.digest(package)}}}
            consumer.check_bytes(package, manifest, candidate.CORE, VERSION)
            package.write_bytes(b"another build")
            with self.assertRaisesRegex(ValueError, "Wrong bytes"):
                consumer.check_bytes(package, manifest, candidate.CORE, VERSION)

    def test_guide_commands_and_default(self):
        version = guide_version()
        for platform in ("Testing", "Android", "iOS"):
            text = (candidate.ROOT / f"docs/getting-started-{platform.lower()}.md").read_text()
            consumer.guide_commands(text, platform, version)
            with self.assertRaisesRegex(ValueError, "guide commands"):
                consumer.guide_commands(text.replace("dotnet ", "dotnet broken "), platform, version)
        with tempfile.TemporaryDirectory() as work:
            props = Path(work) / "Directory.Build.props"
            props.write_text("<Other>0.0.0-local</Other>")
            with self.assertRaisesRegex(ValueError, "OahuVersion"):
                consumer.set_default(props, VERSION)
            props.write_text((consumer.SAMPLE / props.name).read_text())
            consumer.set_default(props, VERSION)
            self.assertIn(f">{VERSION}</OahuVersion>", props.read_text())

    def test_platform_guide_must_document_the_candidate_version(self):
        version, other = guide_version(), "9.9.9"
        testing = (candidate.ROOT / "docs/getting-started-testing.md").read_text()
        with self.assertRaisesRegex(ValueError, "Testing guide commands"):
            consumer.guide_commands(testing, "Testing", other)
        for platform in ("iOS", "Android"):
            text = (candidate.ROOT / f"docs/getting-started-{platform.lower()}.md").read_text()
            with self.subTest(platform=platform):
                with self.assertRaisesRegex(ValueError, "OahuVersion"):
                    consumer.guide_commands(text, platform, other)
                updated = text.replace(version, other)
                consumer.guide_commands(updated, platform, other)
                with self.assertRaisesRegex(ValueError, "OahuVersion"):
                    consumer.guide_commands(text.replace("OahuVersion", "OtherVersion"), platform, version)

    def test_rejects_emulator_before_install(self):
        for serial, properties in [("emulator-5554", {}), ("localhost:5555", {"ro.kernel.qemu": "1"}),
                                   ("host:5555", {"ro.boot.qemu": "1"}), ("host:5555", {"ro.hardware": "ranchu"}),
                                   ("host:5555", {"ro.hardware": "goldfish"})]:
            with self.subTest(serial=serial, properties=properties), \
                    patch("consumer.subprocess.check_output", side_effect=lambda args, **kw: properties.get(args[-1], "")), \
                    patch("consumer.subprocess.run") as install:
                with self.assertRaisesRegex(ValueError, "phone"):
                    consumer.install_android(serial, "app.apk")
                install.assert_not_called()

    def test_launch_requires_ok_even_on_exit_zero(self):
        for reply in ("Status: timeout\n", "Complete", "Status: okay", "Starting\nStatus: ok\r\nComplete"):
            responses = ["0", "", "tensor", consumer.ANDROID_ID + "/Main", reply]
            with self.subTest(reply=reply), patch("consumer.subprocess.check_output", side_effect=responses), \
                    patch("consumer.subprocess.run"):
                if "ok\r" in reply:
                    consumer.install_android("phone", "app.apk")
                else:
                    with self.assertRaisesRegex(ValueError, "launch failed"):
                        consumer.install_android("phone", "app.apk")


if __name__ == "__main__":
    unittest.main()

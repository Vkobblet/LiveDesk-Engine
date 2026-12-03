"""Run with python -m unittest discover -s tools."""
import io
import json
from pathlib import Path
import struct
import tempfile
import unittest
import zipfile

from verify_preview import DOCS, sha256, verify

COMMIT = "abcd" * 10
VERSION = "1.5.0-alpha.13"
PACKAGE = f"LiveDeskEngine_v{VERSION}_GoogleDrive.zip"


def zip_bytes(contents):
    target = io.BytesIO()
    with zipfile.ZipFile(target, "w") as archive:
        for name, value in contents.items():
            archive.writestr(name, value)
    return target.getvalue()


class VerifyPreviewTests(unittest.TestCase):
    def artifact(self, *, ref="refs/heads/develop", inner_digest=None, extra_path=None,
                 installer_commit=COMMIT, report="PASS SQLite restores library metadata\nPASS 100 browser bridge cycles\n"):
        setup = bytearray(76)
        setup[:2] = b"MZ"
        struct.pack_into("<I", setup, 0x3C, 64)
        setup[64:68] = b"PE\0\0"
        setup += (f"{VERSION}\0Source commit: {installer_commit}").encode("utf-16le")
        fixture = {
            "Setup.exe": setup,
            "Portable.cmd": "Setup.exe /PORTABLE",
            "BUILD_INFO.json": json.dumps({"version": VERSION, "commit": COMMIT, "ref": ref}),
            **{f"Source/{name}": b"Synthetic doc" for name in DOCS},
        }
        if extra_path:
            fixture[extra_path] = b"Synthetic fixture"
        package = zip_bytes(fixture)
        artifact = zip_bytes({f"dist/{PACKAGE}": package,
                              f"dist/{PACKAGE}.sha256": f"{inner_digest or sha256(package)}  {PACKAGE}\n",
                              "tests-report.txt": report})
        self.path.write_bytes(artifact)
        return sha256(artifact)

    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.path = Path(directory.name) / "artifact.zip"

    def test_valid(self):
        result = verify(self.path, "sha256:" + self.artifact(), COMMIT, VERSION)
        self.assertEqual(result["commit"], COMMIT)
        self.assertEqual(result["automated_playback_checks"], "passed")

    def test_outer_digest_mismatch(self):
        self.artifact()
        with self.assertRaisesRegex(ValueError, "artifact SHA-256 mismatch"):
            verify(self.path, "0" * 64, COMMIT, VERSION)

    def test_inner_digest_mismatch(self):
        with self.assertRaisesRegex(ValueError, "release ZIP SHA-256 mismatch"):
            verify(self.path, self.artifact(inner_digest="0" * 64), COMMIT, VERSION)

    def test_wrong_ref(self):
        with self.assertRaisesRegex(ValueError, "develop checkout"):
            verify(self.path, self.artifact(ref="refs/heads/main"), COMMIT, VERSION)

    def test_wrong_setup_sha(self):
        with self.assertRaisesRegex(ValueError, "installer resources"):
            verify(self.path, self.artifact(installer_commit="1" * 40), COMMIT, VERSION)

    def test_zip_entry_rejected(self):
        with self.assertRaisesRegex(ValueError, "unsafe ZIP"):
            verify(self.path, self.artifact(extra_path="../not-allowed.txt"), COMMIT, VERSION)

    def test_failed_checks(self):
        with self.assertRaisesRegex(ValueError, "library/browser checks"):
            verify(self.path, self.artifact(report="PASS library\nPASS browser bridge\n  FAIL startup\n"), COMMIT, VERSION)

    def test_browser_only_is_incomplete(self):
        with self.assertRaisesRegex(ValueError, "library/browser checks"):
            verify(self.path, self.artifact(report="PASS browser bridge\n"), COMMIT, VERSION)

    def test_library_only_is_incomplete(self):
        with self.assertRaisesRegex(ValueError, "library/browser checks"):
            verify(self.path, self.artifact(report="PASS library\n"), COMMIT, VERSION)

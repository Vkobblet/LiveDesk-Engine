import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

import test_verify_preview as fixtures


class RecordCommandTests(unittest.TestCase):
    def test_private_record(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            scripts = root / "tools"
            scripts.mkdir()
            (root / "docs").mkdir()
            for name in ("record_25h2.py", "verify_preview.py"):
                shutil.copy(Path(__file__).with_name(name), scripts)
            fixture = fixtures.VerifyPreviewTests()
            fixture.path = root / "artifact.zip"
            ref = "refs/pull/16/merge"
            digest = fixture.artifact(ref=ref)
            manifest = {"checkout": fixtures.COMMIT, "version": fixtures.VERSION,
                        "ref": ref, "artifact_sha256": digest}
            (root / "docs/windows-25h2-candidate.json").write_text(json.dumps(manifest))
            output = root / "private.json"
            command = [sys.executable, scripts / "record_25h2.py", fixture.path, output]
            subprocess.run(command, check=True)
            original = output.read_bytes()
            platforms = json.loads(original)["platforms"]
            self.assertEqual(set(platforms), {"Windows 11 25H2", "Windows 11 later stable",
                                              "Windows 11 earlier", "Windows 10"})
            for runs in platforms.values():
                run, = runs
                for category in ("compatibility", "stability", "performance"):
                    self.assertEqual(run[category]["status"], "not run")
                self.assertEqual(run["environment"]["selected API path"], "")
                checks = run["compatibility"]["checks"]
                self.assertEqual(len(checks), 41)
                self.assertEqual({row["status"] for row in checks}, {"not run"})
            self.assertNotEqual(subprocess.run(command, capture_output=True).returncode, 0)
            self.assertEqual(output.read_bytes(), original)
            output.unlink()
            fixture.path.write_bytes(fixture.path.read_bytes() + b"changed")
            rejected = subprocess.run(command, capture_output=True, text=True)
            self.assertNotEqual(rejected.returncode, 0)
            self.assertIn("SHA-256 mismatch", rejected.stderr)
            self.assertFalse(output.exists())

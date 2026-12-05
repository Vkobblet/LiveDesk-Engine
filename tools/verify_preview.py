"""Verify the output of the LiveDesk Windows preview workflow before distribution.

Usage: python tools/verify_preview.py artifact.zip PLATFORM_SHA256 COMMIT VERSION
"""
import argparse
import hashlib
import io
import json
from pathlib import Path, PurePosixPath
import re
import struct
import zipfile


MAX_ARCHIVE_BYTES = 500 * 1024 * 1024
MAX_SMALL_FILE_BYTES = 2 * 1024 * 1024
MAX_ENTRIES = 20_000
DOCS = (
    "AGENTS.md", "CHANGELOG.md", "DEVELOPMENT_STATUS.md",
    "EFFECTS_COMPATIBILITY.md", "ROADMAP.md",
)


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def archive_members(archive):
    entries = archive.infolist()
    require(len(entries) <= MAX_ENTRIES, "too many ZIP entries")
    require(sum(entry.file_size for entry in entries) <= MAX_ARCHIVE_BYTES,
            "ZIP expands beyond the verification limit")
    names = set()
    for entry in entries:
        name = entry.filename
        path = PurePosixPath(name.replace(chr(92), "/"))
        require(not path.is_absolute() and ".." not in path.parts and ":" not in name
                and chr(92) not in name, "unsafe ZIP entry path")
        key = str(path).casefold()
        require(key not in names, "duplicate ZIP entry")
        names.add(key)
    require(archive.testzip() is None, "ZIP CRC check failed")
    return [entry.filename for entry in entries]


def small_file(archive, name):
    require(archive.getinfo(name).file_size <= MAX_SMALL_FILE_BYTES, "metadata file too large")
    return archive.read(name)


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def verify(path, platform_digest, commit, version, *, expected_ref="refs/heads/develop"):
    digest = platform_digest.removeprefix("sha256:").lower()
    require(bool(re.fullmatch(r"[a-f0-9]{64}", digest)), "invalid platform SHA-256")
    require(bool(re.fullmatch(r"[a-f0-9]{40}", commit)), "invalid full commit SHA")
    require(bool(re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+-(?:alpha|beta|rc)\.[0-9]+", version)),
            "invalid preview version")
    require(path.stat().st_size <= MAX_ARCHIVE_BYTES, "artifact exceeds verification limit")
    release = f"LiveDeskEngine_v{version}_GoogleDrive.zip"
    with path.open("rb") as stream:
        require(hashlib.file_digest(stream, "sha256").hexdigest() == digest,
                "GitHub Actions artifact SHA-256 mismatch")
        with zipfile.ZipFile(stream) as artifact:
            names = archive_members(artifact)
            matches = [name for name in names if PurePosixPath(name).name == release]
            require(len(matches) == 1, "expected exactly one release ZIP")
            name = matches[0]
            package = artifact.read(name)
            checksum = small_file(artifact, name + ".sha256").decode("ascii").split()
            require(checksum == [sha256(package), release], "release ZIP SHA-256 mismatch")
            reports = [name for name in names if PurePosixPath(name).name == "tests-report.txt"]
            require(len(reports) == 1, "expected one test report")
            report = small_file(artifact, reports[0]).decode("utf-8-sig")
            lines = [line.strip() for line in report.splitlines()]
            browser = [line for line in lines if line.startswith("PASS ") and "browser bridge" in line]
            library = [line for line in lines if line.startswith("PASS ") and "browser bridge" not in line]
            require(bool(browser) and bool(library)
                    and not any(re.match(r"^FAIL\b", line) for line in lines),
                    "missing or failed library/browser checks")
    with zipfile.ZipFile(io.BytesIO(package)) as archive:
        names = archive_members(archive)
        info = json.loads(small_file(archive, "BUILD_INFO.json").decode("utf-8-sig"))
        require(info == {"version": version, "commit": commit, "ref": expected_ref},
                f"build metadata does not identify the expected {expected_ref} checkout")
        require(all(f"Source/{name}" in names for name in DOCS), "source documentation is incomplete")
        require(b"/PORTABLE" in small_file(archive, "Portable.cmd"), "portable launcher is missing")
        setup = archive.read("Setup.exe")
        require(len(setup) >= 64 and setup[:2] == b"MZ", "invalid installer DOS header")
        pe_offset, = struct.unpack_from("<I", setup, 0x3C)
        require(setup[pe_offset:pe_offset + 4] == b"PE\0\0", "invalid installer PE signature")
        require(version.encode("utf-16le") in setup
                and f"Source commit: {commit}".encode("utf-16le") in setup,
                "installer resources do not match the build metadata")
    return {"version": version, "commit": commit, "package_sha256": sha256(package),
            "setup_sha256": sha256(setup), "automated_playback_checks": "passed"}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("artifact", type=Path)
    parser.add_argument("artifact_sha256")
    parser.add_argument("commit")
    parser.add_argument("version")
    args = parser.parse_args()
    try:
        result = verify(args.artifact, args.artifact_sha256, args.commit, args.version)
    except (OSError, ValueError, KeyError, zipfile.BadZipFile, RuntimeError) as error:
        parser.exit(1, f"Preview verification failed: {error}\n")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()

"""Create a private Windows desktop acceptance record for the pinned candidate."""
import argparse
import json
from pathlib import Path
import zipfile

from verify_preview import verify


MANIFEST = Path(__file__).resolve().parents[1] / "docs/windows-25h2-candidate.json"
EFFECTS = (
    "fog", "rain", "splashes", "leaves", "birds", "lightning", "dynamic light",
    "rain audio", "thunder sync", "12/24-hour clock", "frosted glass", "colors",
    "original shaders", "multipass",
)


PLATFORMS = ("Windows 11 25H2", "Windows 11 later stable", "Windows 11 earlier", "Windows 10")


def manual_run(checks):
    return {
        "environment": dict.fromkeys(("edition", "version", "OS build", "GPU/driver", "display/DPI",
                                      "detected capabilities", "selected API path", "selection evidence"), ""),
        "compatibility": {"status": "not run", "checks": [
            {"check": name, "status": "not run", "observation": ""} for name in checks
        ]},
        "stability": {"status": "not run", "cycles attempted/completed": "", "failures": ""},
        "performance": {"status": "not run", "workload/duration": "", "CPU %": "",
                        "RAM MiB": "", "GPU %": "", "VRAM MiB": "", "frame time ms": ""},
    }


def record(artifact, manifest):
    identity = verify(artifact, manifest["artifact_sha256"], manifest["checkout"],
                      manifest["version"], expected_ref=manifest["ref"])
    checks = ["Automatic OS and API capability detection and path selection",
              "DesktopDiagnostic: color changes behind clickable icons (record method)"]
    for media in ("MP4", "GIF", "HTML"):
        for step in ("animated behind clickable icons", "Win+D", "restored after Explorer restart"):
            checks.append(f"{media}: {step}")
    for mode in ("native preview", "desktop behind clickable icons"):
        for effect in ("whole scene playback", *EFFECTS):
            checks.append(f"Asian Temple / {mode}: {effect}")
    return {
        "candidate": manifest, "verified": identity,
        "platforms": {platform: [manual_run(checks)] for platform in PLATFORMS},
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("artifact", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    try:
        result = record(args.artifact, json.loads(MANIFEST.read_text(encoding="utf-8")))
        with args.output.open("x", encoding="utf-8") as output:
            json.dump(result, output, indent=2)
            output.write("\n")
    except (OSError, ValueError, KeyError, zipfile.BadZipFile, RuntimeError) as error:
        parser.exit(1, f"Acceptance record failed: {error}\n")


if __name__ == "__main__":
    main()

"""Verify the released binary against both language editions before any import."""
import argparse
import hashlib
import json
from pathlib import Path
import re
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[2]
NOTES = ("docs/release-notes-0.x.md", "docs/release-notes-0.x.en.md")
PREFIX = "BepInEx/plugins/DD2Advisor/"
EXTENSION = "python/dd2trainer/_sim.pyd"
MARKER = re.compile(r"^_sim\.pyd SHA-256: ([0-9a-f]{64})$", re.MULTILINE)


def expected_digest(read):
    values = [MARKER.findall(read(name).decode("utf-8").replace("\r\n", "\n")) for name in NOTES]
    if len(values[0]) != 1 or values[0] != values[1]:
        raise ValueError("Missing, repeated or inconsistent _sim.pyd SHA-256 in release notes")
    return values[0][0]


def verify(archive, expected, *, stage=False):
    with ZipFile(archive) as package:
        names = package.namelist()
        if len(names) != len({n.casefold() for n in names}):
            raise ValueError("Duplicate ZIP paths")
        manifest = json.loads(package.read(PREFIX + "manifest.json"))
        receipt = manifest["strategy"]
        slot = f"{PREFIX}strategies/{receipt['version']}-{receipt['sha256'][:16]}/"
        entries = [n for n in names if n.casefold().endswith("/_sim.pyd")]
        if entries != [slot + EXTENSION] or not package.read(PREFIX + "SIMULATOR-LICENSE.txt").strip():
            raise ValueError("Unexpected simulator layout or missing license")
        data = package.read(entries[0])
        if hashlib.sha256(data).hexdigest() != expected or manifest["extension"] != expected:
            raise ValueError("Simulator SHA-256 differs from release notes or manifest")
    if stage:
        with (ROOT / EXTENSION).open("xb") as output:
            output.write(data)
    print("Verified _sim.pyd SHA-256:", expected)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--zip", type=Path)
    parser.add_argument("--stage", action="store_true", help="Copy only the verified extension for local tests")
    args = parser.parse_args()
    if args.stage and not args.zip:
        parser.error("--stage requires --zip")
    expected = expected_digest(lambda name: (ROOT / name).read_bytes())
    if args.zip:
        verify(args.zip, expected, stage=args.stage)
    else:
        print("Release notes agree on _sim.pyd SHA-256:", expected)

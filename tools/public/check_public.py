"""Check the public commit against the allowlist and optionally run its Python suite."""

import argparse
import hashlib
import json
import os
import re
import subprocess
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

PUBLIC_AUTHOR = "jameshen17"
PUBLIC_REPO = PUBLIC_AUTHOR + "/dd2-advisor-mod"
RELEASE_URL = "https://github.com/" + PUBLIC_REPO + "/releases"
CREDENTIAL = re.compile(
    r"-----BEGIN [A-Z ]*PRIVATE KEY-----|\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{25,}|sk-[A-Za-z0-9_-]{20,}|AKIA[A-Z0-9]{16})(?![A-Za-z0-9_])"
)

# Exact bytes of the reviewed, metadata-free screenshots and the original animation.
MEDIA = {
    "docs/public/screenshots/01-combat-panel.jpg": (400_000,
        "c6963a0c2abb856308f152f8e7c0e2f86ab6154c851b2ef0de2f989db7000a0d"),
    "docs/public/screenshots/02-details-history.jpg": (400_000,
        "fa0631a5de7e44f2d89cd0f44949a0221c6191380c3f3b332703b71da3226de7"),
    "docs/public/screenshots/03-skill-target.jpg": (400_000,
        "605ed18bc79b6f73a58f948a485519f6a35abe7cab7ce098ff88bc49b6357971"),
    "docs/public/screenshots/05-stopped.jpg": (400_000,
        "33cdc578af968dbda4fb3772d41327bb17e053bac5d9a7ab78892266851f271c"),
    "docs/public/screenshots/06-settings.jpg": (400_000,
        "59b1ed21e2af0d0fce7a51da86be656a9b31ddf2ef47b16180790ed7e5ac3751"),
    "docs/public/screenshots/07-post-battle.jpg": (400_000,
        "024c928b19cdd928263392bd9d7116b1c3aec24f6437bac66ad3973e723a6b90"),
    "docs/public/screenshots/combat.gif": (1_700_000,
        "282bd233874ae7d7b2aacbf614b3cb60e978430c3e40f98d58e7fd370d7f5c81"),
}


def check_media(name, data):
    if name not in MEDIA:
        raise ValueError(f"Unregistered image: {name}")
    limit, expected = MEDIA[name]
    if len(data) > limit:
        raise ValueError(f"Image exceeds size limit: {name}")
    if hashlib.sha256(data).hexdigest() != expected:
        raise ValueError(f"Image digest mismatch: {name}")


ROOT = Path(__file__).resolve().parents[2]


def git(root, *args):
    return subprocess.check_output(["git", "-C", str(root), *args])


def resolve(root, revision):
    return git(root, "rev-parse", "--verify", "--end-of-options", revision + "^{commit}").decode().strip()


def check_tree(root, revision):
    commit = resolve(root, revision)
    tree = {}
    for row in git(root, "ls-tree", "-rlz", commit).split(b"\0"):
        if not row:
            continue
        header, name = row.split(b"\t", 1)
        mode, kind, oid, size = header.split()
        path = name.decode()
        limit = 3_000_000 if name.endswith(b".png") else 1_000_000
        if Path(path).suffix.lower() in {".gif", ".jpeg", ".jpg"}:
            if path not in MEDIA:
                raise ValueError(f"Unregistered image: {path}")
            limit = MEDIA[path][0]
        if kind != b"blob" or mode not in (b"100644", b"100755") or int(size) > limit:
            raise ValueError("Unexpected entry or size: " + name.decode())
        if path in MEDIA:
            check_media(path, git(root, "cat-file", "blob", oid.decode()))
        tree[path] = oid
    files = json.loads(git(root, "show", commit + ":tools/public/source-allowlist.json"))["files"]
    if len(set(map(str.casefold, files))) != len(files) or set(files) != set(tree):
        raise ValueError("Public allowlist mismatch: " + str(set(files) ^ set(tree)))
    blobs = subprocess.check_output(["git", "-C", str(root), "cat-file", "--batch"],
                                    input=b"\n".join(tree.values()) + b"\n")
    if CREDENTIAL.search(blobs.decode("utf-8", errors="replace")):
        raise ValueError("Possible credential in public commit")
    print(f"Public commit contains {len(files)} reviewed files")


def public_tests(root):
    for folder in ("tests", "tests/advisor", "advisor-service", "windows-mcp", "native-combat-action", "python"):
        sys.path.insert(0, str(root / folder))
    # A real path matters to tests that reject redirected Windows and macOS directories.
    with tempfile.TemporaryDirectory(prefix="advisor-public-tests-",
                                     dir=Path(tempfile.gettempdir()).resolve()) as folder:
        base = Path(folder).resolve()
        old_temp = tempfile.tempdir
        tempfile.tempdir = str(base)
        with patch.dict(os.environ, {"DD2_TRAINER_RUNS": str(base / "runs"),
                                     "DD2_DATA_DIR": str(base / "no-game-rules"),
                                     "LOCALAPPDATA": str(base / "appdata"),
                                     "DD2_PRIVATE_REPLAYS": "0"}):
            try:
                import fake_simulator
                paths = json.loads((root / "tools/public/source-allowlist.json").read_bytes())["files"]
                modules = [Path(p).stem for p in paths if p.startswith("tests/") and Path(p).match("test_*.py")]
                if "test_battle_policy" not in modules:
                    raise ValueError("Missing public policy tests")
                with patch.dict(sys.modules, {"dd2trainer._sim": fake_simulator}):
                    suite = unittest.TestLoader().loadTestsFromNames(modules)
                    return unittest.TextTestRunner().run(suite).wasSuccessful()
            finally:
                tempfile.tempdir = old_temp


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("commit")
    parser.add_argument("--tests", action="store_true")
    args = parser.parse_args()
    if args.tests and resolve(ROOT, args.commit) != resolve(ROOT, "HEAD"):
        parser.error("Tests must run in a checkout of the checked commit")
    check_tree(ROOT, args.commit)
    if args.tests and not public_tests(ROOT):
        sys.exit(1)


if __name__ == "__main__":
    main()

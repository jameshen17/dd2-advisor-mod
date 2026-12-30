"""Create a path-free, deterministic portable mod ZIP or one compatible policy directory."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
from tempfile import TemporaryDirectory
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED

from build import build, copy_lf, SOURCE, HERE
from strategy_contract import (active_strategy, check_strategy, digest, receipt_slot, INTERFACES, EXTENSION,
                               MANIFEST, CHECKSUM, RECEIPT, VERSION)

PLUGINS = ("DD2CombatProbe.dll", "DD2NativeCombatAction.dll", "DD2Advisor.dll")
SUITE = "DD2Suite.sha256"
PREFIX = "BepInEx/plugins/DD2Advisor/"


def encoded(data):
    return (json.dumps(data, sort_keys=True, indent=2) + "\n").encode("ascii")


def version(text):
    if not VERSION.fullmatch(text) or "-" in text or len(text) > 32:
        raise ValueError("Use a numeric x.y.z version")
    return tuple(map(int, text.split(".")))


def pack(root, output):
    files = {PREFIX + p.relative_to(root).as_posix(): p for p in root.rglob("*") if p.is_file()}
    if len(set(n.casefold() for n in files)) != len(files):
        raise ValueError("Duplicate entry")
    temporary = root.parent / "payload.zip"
    with ZipFile(temporary, "x") as z:
        for name in sorted(files):
            path = files[name]
            data = path.read_bytes()
            if path.suffix.lower() in {".csv", ".po", ".jsonl", ".pdb", ".sav", ".cmd", ".ps1", ".bat", ".msi"} or (
                    path.suffix.lower() == ".exe" and path.name not in {"python.exe", "pythonw.exe"}) or re.search(
                    rb"(?i)(?:[a-z]:[\\/](?:users|[a-z]+_[a-z]+|steamlibrary)[\\/]|/(?:Users|home)/|runneradmin|\b[a-z][a-z0-9_-]* +runs/)",
                    data.replace(b"\0", b"")):
                raise ValueError("Unexpected content: " + name)
            entry = ZipInfo(name, (1980, 1, 1, 0, 0, 0))
            entry.create_system = 0
            entry.external_attr = 0x20
            z.writestr(entry, data, compress_type=ZIP_DEFLATED, compresslevel=7)
    with ZipFile(temporary) as z:
        if z.testzip() or z.namelist() != sorted(files):
            raise ValueError("Invalid ZIP")
    listing = output.with_suffix(".zip.files.txt")
    summary = output.with_suffix(".zip.sha256")
    if any(p.exists() for p in (output, listing, summary)):
        raise FileExistsError(output)
    temporary.rename(output)
    key = digest(output)
    summary.write_text(f"{key}  {output.name}\n", encoding="utf8", newline="\n")
    listing.write_text("".join(f"{digest(files[n])}  {n}\n" for n in sorted(files)), encoding="utf8")
    print(output, len(files), output.stat().st_size, key)


def patch(stage, policy, base, output):
    old = json.loads(base.read_bytes())
    info = json.loads((policy / MANIFEST).read_bytes())
    if (old["layout"] != "portable-v1" or old["interfaces"] != INTERFACES
            or version(info["version"]) <= version(old["strategy"]["version"])
            or sorted(info["files"]) != old["strategyFiles"]
            or info["files"][EXTENSION] != old["extension"]):
        raise ValueError("Requires newer policy with matching entry points, ABI and native extension")
    info["forRelease"] = digest(base)
    data = encoded(info)
    receipt = dict(version=info["version"], sha256=hashlib.sha256(data).hexdigest())
    (policy / MANIFEST).write_bytes(data)
    (policy / CHECKSUM).write_bytes((receipt["sha256"] + "\n").encode())
    root = stage.parent / "patch"
    slot = receipt_slot(root, receipt)
    slot.parent.mkdir(parents=True)
    policy.rename(slot)
    check_strategy(slot, receipt)
    pack(root, output)


def assemble(args):
    version(args.version)
    version(args.strategy_version)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=args.output.parent, prefix=".portable-") as work:
        stage = Path(work) / "mod"
        build(stage, args.simulator, args.simulator_sha256, args.strategy_version, args.python_zip)
        policy, receipt = active_strategy(stage)
        if args.patch_for:
            return patch(stage, policy, args.patch_for, args.output)
        rules = (SOURCE / "combat-probe/compatibility/approved.txt").read_text(encoding="utf8")
        pins = {row[0] + "/" + row[1]: row[2] for line in rules.splitlines()
                if (row := line.split("|"))[0] in ("game", "plugin", "protocol")}
        if any(pins["plugin/" + plugin] != args.version for plugin in ("probe", "advisor", "native")):
            raise ValueError("Release version differs from the reviewed suite")
        for name in (*PLUGINS, SUITE):
            shutil.copyfile(args.suite / name, stage / name)
        rows = (stage / SUITE).read_text(encoding="ascii").splitlines()
        if len(rows) != 4 or not re.fullmatch(r"suite\|[0-9a-f]{64}", rows[0]):
            raise ValueError("Invalid suite header")
        modules = {}
        for name, row in zip(PLUGINS, rows[1:]):
            n, checksum, mvid = row.split("|")
            if n != name or digest(stage / name) != checksum or not re.fullmatch(
                    r"[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}", mvid):
                raise ValueError("Mixed plugin suite")
            modules[n] = mvid
        for name in ("README.zh-CN.txt", "README.en.txt"):
            copy_lf(HERE / name, stage / name)
        (stage / RECEIPT).unlink()
        (stage / "stable-files.json").unlink()
        files = {p.relative_to(stage).as_posix(): digest(p) for p in stage.rglob("*")
                 if p.is_file() and not p.is_relative_to(stage / "strategies")}
        policy_files = check_strategy(policy, receipt)["files"]
        manifest = dict(layout="portable-v1", version=args.version, files=files,
                        suite=rows[0].split("|")[1], modules=modules, strategy=receipt,
                        strategyFiles=sorted(policy_files), extension=policy_files[EXTENSION],
                        interfaces=INTERFACES, ironCrownSha256=pins["game/sha256"],
                        nativeActionVersion=pins["plugin/native"], probeMvid=modules[PLUGINS[0]],
                        protocol=int(pins["protocol/advisor"]))
        (stage / MANIFEST).write_bytes(encoded(manifest))
        if active_strategy(stage)[1] != receipt:
            raise ValueError("Bundled policy was not selected")
        pack(stage, args.output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    sources = parser.add_mutually_exclusive_group(required=True)
    sources.add_argument("--suite", type=Path)
    sources.add_argument("--patch-for", type=Path)
    parser.add_argument("--simulator", type=Path, required=True)
    parser.add_argument("--simulator-sha256", required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--strategy-version", default="1.0.0")
    parser.add_argument("--python-zip", type=Path)
    assemble(parser.parse_args())

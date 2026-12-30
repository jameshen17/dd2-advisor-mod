"""Assemble the isolated Windows x64 Advisor runtime from verified inputs."""
import argparse
from hashlib import sha256
import json
import os
import re
from pathlib import Path, PurePosixPath
import shutil
import struct
import tempfile
from urllib.request import urlopen
from zipfile import ZipFile

from strategy_contract import CHECKSUM, EXTENSION, MANIFEST, WEIGHTS, digest, manifest_bytes, publish_strategy

HERE = Path(__file__).resolve().parent
SOURCE = HERE.parents[1]
LOCK = json.loads((HERE / "inputs.json").read_bytes())
LIBRARIES = (
    "runtime/python.exe", "runtime/python3.dll", "runtime/python314.dll", "runtime/vcruntime140.dll",
    "runtime/vcruntime140_1.dll",
)
# Relative to python.exe. No import site, registry lookup, PYTHONPATH or current directory.
SEARCH_PATHS = ("python314.zip", ".", "../advisor-service", "../windows-mcp")


def verified(path, expected):
    if digest(path) != expected:
        raise ValueError(f"SHA-256 mismatch: {path.name}")
    return path


def obtain(name, supplied, directory):
    spec = LOCK[name]
    if supplied is not None:
        return verified(supplied, spec["sha256"])
    path = directory / spec["filename"]
    with urlopen(spec["url"], timeout=60) as response, path.open("xb") as stream:
        shutil.copyfileobj(response, stream)
    return verified(path, spec["sha256"])


def extract(archive, destination):
    seen = set()
    with ZipFile(archive) as bundle:
        for entry in bundle.infolist():
            if entry.is_dir():
                continue
            name = entry.filename
            relative = PurePosixPath(name)
            if (relative.is_absolute() or relative.as_posix() != name or ".." in relative.parts
                    or "\\" in name or ":" in name or name.casefold() in seen):
                raise ValueError(f"Unexpected archive path: {name}")
            seen.add(name.casefold())
            path = destination.joinpath(*relative.parts)
            path.parent.mkdir(parents=True, exist_ok=True)
            with bundle.open(entry) as source, path.open("xb") as target:
                shutil.copyfileobj(source, target)


def verify_x64(path):
    with path.open("rb") as stream:
        if stream.read(2) != b"MZ":
            raise ValueError(f"Invalid Windows binary: {path.name}")
        stream.seek(60)
        (header,) = struct.unpack("<I", stream.read(4))
        stream.seek(header)
        if stream.read(6) != b"PE\0\0\x64\x86":
            raise ValueError(f"Windows x64 binary required: {path.name}")


def verify_simulator(path):
    """Reject native images with symbols, debug directories, build paths or replay exports."""
    verify_x64(path)
    image = path.read_bytes()
    header = struct.unpack_from("<I", image, 60)[0]
    optional = header + 24
    if (len(image) < optional + 168 or struct.unpack_from("<H", image, optional)[0] != 0x20B
            or struct.unpack_from("<H", image, header + 20)[0] < 168
            or struct.unpack_from("<I", image, optional + 108)[0] < 7):
        raise ValueError("Invalid simulator image")
    if (any(image[header + 12:header + 20]) or any(image[optional + 160:optional + 168])
            or b"RSDS" in image or b"NB10" in image):
        raise ValueError("Simulator contains debug information")
    for text in (image, image.replace(b"\0", b"")):
        if (b"element_start," in text.lower() or b".group.csv" in text.lower()
                or re.search(rb"(?i)[a-z]:[\\/](?:[a-z0-9_. -]+[\\/])|[\\/](users|home|volumes|private|tmp|builds)[\\/]"
                      rb"|crates[\\/]dd2-|dd2-(?:py|data|sim)[\\/]src[\\/]|\.pdb\b", text)
                or re.search(rb"replay[_]archived_transition", text)):
            raise ValueError("Simulator contains a build path or a private binding")


def copy_lf(source, target):
    # Match the Git export before hashing the stable files and binding patches.
    Path(target).write_bytes(Path(source).read_bytes().replace(b"\r\n", b"\n"))


def copy_source(stage):
    for line in (HERE / "sources.txt").read_text(encoding="utf8").splitlines():
        if not line or line.startswith("#"):
            continue
        compartment = stage if line.startswith(("advisor-service/", "windows-mcp/")) else stage / "strategy"
        target = compartment / line
        target.parent.mkdir(parents=True, exist_ok=True)
        source = SOURCE / line
        if source.suffix == ".py":
            # Match the Windows checkout even if a developer edited a file with LF.
            target.write_bytes(source.read_bytes().replace(b"\r\n", b"\n").replace(b"\n", b"\r\n"))
        else:
            shutil.copyfile(source, target)


def build(output, simulator, simulator_hash, strategy_version, python_zip=None):
    if not os.name == "nt":
        raise ValueError("Build on Windows with Python 3.11 or newer")
    output = output.resolve()
    if output.exists():
        raise FileExistsError(output)
    if len(simulator_hash) != 64 or any(c not in "0123456789abcdef" for c in simulator_hash):
        raise ValueError("Supply the expected lowercase SHA-256 from the native build")
    verify_simulator(verified(simulator, simulator_hash))
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".advisor-runtime-", dir=output.parent) as name:
        work = Path(name)
        stage = work / "release"
        runtime = stage / "runtime"
        runtime.mkdir(parents=True)
        extract(obtain("python", python_zip, work), runtime)
        (runtime / "python314._pth").write_text("\n".join(SEARCH_PATHS) + "\n", encoding="ascii")
        copy_source(stage)
        strategy = stage / "strategy"
        shutil.copyfile(simulator, strategy / EXTENSION)
        verified(strategy / EXTENSION, simulator_hash)
        verified(strategy / WEIGHTS, LOCK["weightsSha256"])
        for name in LIBRARIES:
            verify_x64(stage / name)
        for path in runtime.rglob("*.pyd"):
            verify_x64(path)
        data = manifest_bytes(strategy, strategy_version)
        (strategy / MANIFEST).write_bytes(data)
        (strategy / CHECKSUM).write_text(sha256(data).hexdigest() + "\n", encoding="ascii")
        source_strategy = work / "source-strategy"
        strategy.rename(source_strategy)
        publish_strategy(stage, source_strategy, dict(version=strategy_version, sha256=sha256(data).hexdigest()))
        copy_lf(HERE / "strategy_contract.py", runtime / "strategy_contract.py")
        dependencies = {k: LOCK[k] for k in ("python",)}
        (runtime / "inputs.json").write_text(json.dumps(dependencies, indent=2) + "\n", encoding="utf8")
        for license_file in ("LICENSE", "SIMULATOR-LICENSE.txt"):
            copy_lf(SOURCE / license_file, stage / license_file)
        for notice in ("THIRD_PARTY.md", "THIRD_PARTY.en.md"):
            # The project license is one level above runtime in the portable ZIP.
            text = (HERE / notice).read_text(encoding="utf8")
            for license_file in ("LICENSE", "SIMULATOR-LICENSE.txt"):
                text = text.replace(f"](../../{license_file})", f"](../{license_file})")
            (runtime / notice).write_text(text, encoding="utf8", newline="\n")
        shutil.copytree(HERE / "licenses", runtime / "licenses", copy_function=copy_lf)
        stable = {p.relative_to(stage).as_posix(): digest(p) for p in sorted(stage.rglob("*"))
                  if p.is_file() and "strategies" not in p.relative_to(stage).parts
                  and p.name != "strategy-receipt.json"}
        (stage / "stable-files.json").write_text(json.dumps(stable, indent=2) + "\n", encoding="utf8")
        stage.rename(output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--simulator", type=Path, required=True)
    parser.add_argument("--simulator-sha256", required=True)
    parser.add_argument("--strategy-version", required=True)
    parser.add_argument("--python-zip", type=Path)
    args = parser.parse_args()
    build(args.output, args.simulator, args.simulator_sha256, args.strategy_version, args.python_zip)

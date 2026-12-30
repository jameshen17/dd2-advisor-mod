
"""Validate a strategy directory before the Advisor adds it to the import path."""
from hashlib import file_digest, sha256
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
from tempfile import TemporaryDirectory

MANIFEST = "manifest.json"
CHECKSUM = "manifest.sha256"
EXTENSION = "python/dd2trainer/_sim.pyd"
WEIGHTS = "python/dd2trainer/data/live_weights.json"
INTERFACES = {"advisorPolicy": 1, "combatRules": 3, "orderedRollout": 2, "python": "3.14", "platform": "win_amd64"}
DIGEST = re.compile(r"[a-f0-9]{64}")
VERSION = re.compile(r"(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)"
                     r"(?:-[a-zA-Z0-9]+(?:[.-][a-zA-Z0-9]+)*)?")
RECEIPT = "strategy-receipt.json"
REQUIRED = {EXTENSION, WEIGHTS, "native-combat-action/simulator_policy.py",
            "native-combat-action/combat_preflight.py", "native-combat-action/combat_reservations.py",
            "python/dd2trainer/combat_policy.py", "python/dd2trainer/combat_data.py",
            "python/dd2trainer/__init__.py", "python/dd2trainer/tactics.py",
            "python/dd2trainer/finals_scoring.py"}


class StrategyError(ValueError):
    pass


def digest(path):
    with path.open("rb") as stream:
        return file_digest(stream, "sha256").hexdigest()


def manifest_bytes(root, version):
    if len(version) > 32 or not VERSION.fullmatch(version):
        raise ValueError("Expected a strategy version such as 0.1.0")
    files = {p.relative_to(root).as_posix(): digest(p)
             for p in sorted(root.rglob("*")) if p.is_file() and p.name not in (MANIFEST, CHECKSUM)}
    manifest = dict(schema=1, version=version, requires=INTERFACES, files=files)
    return (json.dumps(manifest, sort_keys=True, indent=2) + "\n").encode("ascii")


def check_strategy(root, receipt=None):
    """Return a verified manifest. This checks integrity, so ship the checksum via a trusted channel."""
    root = Path(root).absolute()
    try:
        if root.resolve() != root:
            raise StrategyError("策略目录经过重定向，请重新安装策略。")
        for name in (MANIFEST, CHECKSUM):
            if (root / name).resolve() != root / name:
                raise StrategyError("策略清单经过重定向，请重新安装策略。")
        data = (root / MANIFEST).read_bytes()
        expected = (root / CHECKSUM).read_text(encoding="ascii").strip()
        actual = sha256(data).hexdigest()
        if actual != expected:
            raise StrategyError("策略清单校验失败，请重新安装策略。")
        manifest = json.loads(data)
        if (type(manifest["schema"]) is not int or manifest["schema"] != 1
                or len(manifest["version"]) > 32 or not VERSION.fullmatch(manifest["version"])):
            raise StrategyError("此策略清单格式与当前顾问不兼容。")
        if receipt is not None:
            if manifest["version"] != receipt["version"]:
                raise StrategyError(f"策略版本与当前收据不符（应为 {receipt['version']}，实际为 {manifest['version']}）。")
            if actual != receipt["sha256"]:
                raise StrategyError(f"策略清单摘要与当前收据不符（应为 {receipt['sha256']}，实际为 {actual}）。")
        requirements = manifest["requires"]
        if not isinstance(requirements, dict) or requirements.keys() != INTERFACES.keys():
            raise StrategyError("此策略需要当前顾问不支持的接口。")
        for name, supported in INTERFACES.items():
            required = requirements[name]
            if type(required) is not type(supported) or required != supported:
                raise StrategyError(f"策略 {manifest['version']} 的 {name} 接口不兼容（当前支持 {supported}）。")
        files = manifest["files"]
        if not isinstance(files, dict) or not REQUIRED <= files.keys():
            raise StrategyError("策略缺少必需入口，请重新安装策略。")
        paths = set()
        for name, checksum in files.items():
            path = PurePosixPath(name)
            if (path.is_absolute() or path.as_posix() != name or ".." in path.parts or "\\" in name
                    or ":" in name or not DIGEST.fullmatch(checksum) or name.casefold() in paths):
                raise StrategyError("策略文件清单无效，请重新安装策略。")
            paths.add(name.casefold())
        observed = set()
        for path in root.rglob("*"):
            if path.resolve() != path:
                raise StrategyError("策略文件经过重定向，请重新安装策略。")
            if path.is_file():
                observed.add(path.relative_to(root).as_posix())
        if observed != {*files, MANIFEST, CHECKSUM}:
            raise StrategyError("策略文件有缺失或多余，请重新安装策略。")
        if any(digest(root / name) != checksum for name, checksum in files.items()):
            raise StrategyError("策略文件校验失败，请重新安装策略。")
    except (OSError, RuntimeError, KeyError, TypeError, UnicodeError, json.JSONDecodeError, RecursionError) as error:
        raise StrategyError("无法读取策略清单，请重新安装策略。") from error
    return manifest

def receipt_slot(release, receipt):
    version, checksum = receipt["version"], receipt["sha256"]
    if (not isinstance(version, str) or len(version) > 32 or not VERSION.fullmatch(version)
            or not isinstance(checksum, str) or not DIGEST.fullmatch(checksum)):
        raise StrategyError("当前策略收据无效。")
    return release / "strategies" / f"{version}-{checksum[:16]}"


def portable_strategy(release, package):
    """Never write a selector. Validate the bundled floor and only patches for this exact distribution."""
    directory = release / "strategies"
    if directory.resolve() != directory:
        raise StrategyError("策略目录经过重定向，请重新解压。")
    expected = package["strategy"]
    base = receipt_slot(release, expected)
    base_files = check_strategy(base, expected)["files"]
    if (package.get("interfaces") != INTERFACES or package.get("extension") != base_files[EXTENSION] or
            package.get("strategyFiles") != sorted(base_files)):
        raise StrategyError("基础策略与扩展不匹配，请重新解压完整发行包。")
    release_id = digest(release / MANIFEST)
    available = {}
    for slot in directory.iterdir():
        if not slot.is_dir() or slot.resolve() != slot:
            raise StrategyError("策略目录含旧文件或链接，请移除后重新解压。")
        entry = slot / MANIFEST
        if not entry.is_file() or entry.resolve() != entry:
            raise StrategyError("策略包不完整，请移除补丁后重试。")
        info = json.loads(entry.read_bytes())
        version = info["version"]
        if not VERSION.fullmatch(version) or "-" in version or len(version) > 32:
            raise StrategyError("策略版本号无效，请移除补丁。")
        receipt = dict(version=version, sha256=digest(entry))
        if receipt_slot(release, receipt) != slot:
            raise StrategyError("策略目录名与清单不符，请重新解压。")
        if slot != base and info.get("forRelease") != release_id:
            # A well-formed patch meant for a different stable release cannot override this one.
            if not DIGEST.fullmatch(info.get("forRelease", "")):
                raise StrategyError("发现旧版策略残留，请清空顾问目录后重新解压。")
            continue
        key = tuple(map(int, version.split(".")))
        if key in available:
            raise StrategyError("发现同版本的多套策略，请只保留一份。")
        if (info["files"].keys() != base_files.keys() or
                info["files"][EXTENSION] != base_files[EXTENSION]):
            raise StrategyError("策略与扩展不匹配，请移除补丁并使用整包更新。")
        check_strategy(slot, receipt)
        available[key] = (slot, receipt)
    if not available:
        raise StrategyError("找不到匹配的策略，请重新解压。")
    return available[max(available)]


def active_strategy(release):
    try:
        release = Path(release).resolve(strict=True)
        if (release / MANIFEST).is_file():
            package = json.loads((release / MANIFEST).read_bytes())
            if package.get("layout") == "portable-v1":
                return portable_strategy(release, package)
        path = release / RECEIPT
        if path.resolve() != path:
            raise StrategyError("当前策略收据经过重定向。")
        receipt = json.loads(path.read_bytes())
        slot = receipt_slot(release, receipt)
        check_strategy(slot, receipt)
        return slot, receipt
    except (OSError, RuntimeError, KeyError, TypeError, AttributeError, UnicodeError, json.JSONDecodeError, RecursionError) as error:
        raise StrategyError("找不到或无法读取当前策略收据。") from error


def publish_strategy(release, source, receipt):
    """Stage verified files and switch the receipt last in an exclusive build directory."""
    release = Path(release).resolve(strict=True)
    source = Path(source).resolve(strict=True)
    path = release / RECEIPT
    slot = receipt_slot(release, receipt)
    if slot.resolve() != slot or path.resolve() != path:
        raise StrategyError("策略安装位置经过重定向。")
    check_strategy(source, receipt)
    slot.parent.mkdir(exist_ok=True)
    with TemporaryDirectory(prefix=".strategy-", dir=slot.parent) as directory:
        work = Path(directory)
        if not slot.exists():
            staged = work / "payload"
            shutil.copytree(source, staged)
            check_strategy(staged, receipt)
            staged.rename(slot)
        check_strategy(slot, receipt)
        scratch = work / RECEIPT
        with scratch.open("w", encoding="ascii") as stream:
            json.dump(receipt, stream, sort_keys=True)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(scratch, path)
    return slot

"""Local turn summaries omit raw frames and game instance IDs."""
import json
from io import BytesIO
from pathlib import Path
import re
import stat
from time import monotonic, time

REASONS = {"phase_arms", "phase_body", "phase_cherub", "phase_phantom", "phase_lungs", "phase_eyes",
           "initial", "reviewed", "sole_candidate", "policy", "unsupported_action", "unmapped",
           "incomplete_state", "timeout", "worker_unavailable", "target_at_door", "item", "forced",
           "unclear", "rescue", "cleanse", "protect", "finish", "relief", "mechanism", "control",
           "formation", "item_gain", "dot", "metric", "damage", "buff", "no_evidenced_choice"}
MAX_RECORD_BYTES = 4 * 1024 * 1024
MAX_BATTLE_BYTES = 32 * 1024 * 1024
MAX_FORECAST_SAMPLES = 100_000
SUMMARY_MAX_AGE = 30 * 24 * 60 * 60
SUMMARY_NAME = re.compile(r"[0-9a-f]{32}\.events\.jsonl")
SUMMARY_SESSION = re.compile(r"[0-9]+-[0-9]+")
RECORDING_MODES = {"off", "summary", "detailed"}


def battle_path(path):
    path = Path(path)
    return path.with_name(path.stem + ".battles.jsonl")


def delete_recordings(path, expected=None):
    """Delete the two files belonging to a recording after closing its writers."""
    files = (Path(path), battle_path(path))
    if expected is not None:
        for file, owned in zip(files, expected, strict=True):
            if recording_identity(file) not in (None, owned):
                raise ValueError("recording files changed")
    # Keep the event file until last so a partial failure can still be marked.
    for i in (1, 0):
        if expected is not None:
            actual = recording_identity(files[i])
            if actual is None:
                continue
            if actual != expected[i]:
                raise ValueError("recording files changed")
        files[i].unlink(missing_ok=True)


def plain_stat(path, *, directory=False):
    info = path.lstat()
    if getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
        raise ValueError("redirected recording path")
    plain = stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode) and info.st_nlink == 1
    if not plain:
        raise ValueError("unexpected recording file type")
    return info


def summary_location(root, path):
    root = Path(root).absolute()
    path = Path(path).absolute()
    if (path.parent.parent != root / "summary" or not SUMMARY_SESSION.fullmatch(path.parent.name)
            or not SUMMARY_NAME.fullmatch(path.name) or root.resolve() != root):
        raise ValueError("outside the managed summary folder")
    for directory in (root, root / "summary", path.parent):
        plain_stat(directory, directory=True)
    return path


def closed_marker(path):
    return path.with_suffix(".closed")


def recording_identity(path):
    try:
        info = plain_stat(path)
    except FileNotFoundError:
        return None
    return [info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns]


def verify_recordings(path, events, battles):
    actual = [recording_identity(path), recording_identity(battle_path(path))]
    if actual != [events, battles]:
        raise ValueError("recording files changed")
    return actual


def mark_summary_closed(root, path, events, battles):
    """Record ownership after the broker has joined and closed both writers."""
    try:
        path = summary_location(root, path)
        files = verify_recordings(path, events, battles)
        if files[0] is not None:
            with closed_marker(path).open("x", encoding="ascii") as marker:
                json.dump(files, marker)
    except (OSError, ValueError):
        pass


def prune_summaries(root, current, *, now=None):
    """Expire closed, unchanged summaries with an ownership marker after 30 days."""
    now = time() if now is None else now
    base = Path(root).absolute() / "summary"
    for marker in base.glob("*/*.events.closed"):
        try:
            path = summary_location(root, marker.with_suffix(".jsonl"))
            if current is not None and path.parent == Path(current).absolute().parent:
                continue
            info = plain_stat(marker)
            if info.st_size > 512 or now - info.st_mtime <= SUMMARY_MAX_AGE:
                continue
            with marker.open(encoding="ascii") as source:
                expected = json.loads(source.read(513))
            files = (path, battle_path(path))
            if (not isinstance(expected, list) or len(expected) != len(files)
                    or not any(expected) or any(recording_identity(file) not in (None, identity)
                                                for file, identity in zip(files, expected))):
                continue
            for file, identity in zip(files, expected):
                if identity is not None and recording_identity(file) == identity:
                    file.unlink()
            marker.unlink()
        except (OSError, ValueError, RecursionError):
            continue


def forecast_summary(value):
    if not isinstance(value, dict):
        return {}
    result = {key: value[key] for key in ("win", "clean", "anyDeath", "hp", "stress")
              if type(value.get(key)) in (int, float) and 0 <= value[key] <= 1}
    if type(value.get("samples")) is int and 0 < value["samples"] <= MAX_FORECAST_SAMPLES:
        result["samples"] = value["samples"]
    if type(value.get("rounds")) in (int, float) and 0 <= value["rounds"] <= 400:
        result["rounds"] = value["rounds"]
    return result


class Record:
    def __init__(self, path, *, mode="summary"):
        if mode not in RECORDING_MODES:
            raise ValueError("invalid recording mode")
        self.path = Path(path) if path is not None else None
        self.start = monotonic()
        self.number = 0
        self.size = 0
        self.identity = None
        self.handle = BytesIO()
        self.handle.close()
        if self.path is not None and mode != "off":
            try:
                self.handle = self.path.open("xb")
            except OSError:
                pass

    @property
    def closed(self):
        return self.handle.closed

    def note(self, generation, row):
        if self.handle.closed:
            return
        self.number += 1
        kind = row["type"]
        summary = dict(v=1, event=self.number, ms=int((monotonic() - self.start) * 1000),
                       generation=generation, type=kind)
        if kind in ("advice", "blocked"):
            summary["reason"] = row.get("reason") if row.get("reason") in REASONS else "unknown"
        if kind == "advice":
            # Skill is a game resource ID. Never include a display name or controller payload.
            skill = row["skill"]
            valid = skill.isascii() and all(c.isalnum() or c in "_-" for c in skill)
            summary.update(stage=row["stage"], skill=skill if valid else "skill_unknown",
                           actor=11, target=22)
            if (chapter := row.get("nativeChapter")) and chapter.isascii() and chapter.replace("_", "").isalnum():
                summary["nativeChapter"] = chapter
            if "forecast" in row:
                summary["forecast"] = forecast_summary(row["forecast"])
        data = (json.dumps(summary, separators=(",", ":")) + "\n").encode("ascii")
        if self.size + len(data) > MAX_RECORD_BYTES:
            self.close()
            return
        try:
            self.handle.write(data)
            self.handle.flush()
            self.size += len(data)
        except OSError:
            self.close()

    def close(self):
        try:
            if not self.handle.closed:
                with self.handle:
                    self.handle.flush()
                    info = recording_identity(self.path)
                closed = recording_identity(self.path)
                if info and closed and info[:3] == closed[:3] and closed[2] == self.size:
                    self.identity = closed
        except (OSError, ValueError):
            self.identity = None


def read_battle(path, number):
    """Read one 1-based battle, including legacy version-2 records."""
    if number < 1:
        raise ValueError("战斗编号须大于零")
    with path.open("rb") as source:
        used = 0
        for index in range(1, number + 1):
            line = source.readline(MAX_BATTLE_BYTES - used + 1)
            used += len(line)
            if not line or used > MAX_BATTLE_BYTES or not line.endswith(b"\n"):
                raise ValueError("战斗不存在、超出读取上限或末行截断")
            if index == number:
                row = json.loads(line.decode("utf-8-sig"))
                if not isinstance(row, dict) or row.get("recording_version") != 2:
                    raise ValueError("未知战报版本")
                return row

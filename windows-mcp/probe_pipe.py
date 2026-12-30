"""Read complete lines from the local combat probe and retain its newest state."""

import json
from hashlib import sha256
import os
from pathlib import Path
import re
import tempfile
from uuid import uuid4
from threading import Lock
from time import monotonic, sleep, time
from contextlib import contextmanager

PIPE = Path(r"\\.\pipe\dd2trainer-combat-v1")
MAX_LINE = 512 * 1024
VERSION = 1
# Single release version for the probe, native actions, HUD, service and package.
PROBE_VERSION = "0.2.0"
HEARTBEAT_PROBE_VERSIONS = ("0.1.2", "0.1.3", PROBE_VERSION)
MAX_AGE_S = 45
HEARTBEAT_AGE_S = 4
HEX32 = re.compile(r"[a-f0-9]{32}")
HEX64 = re.compile(r"[a-f0-9]{64}")


@contextmanager
def reader_slot(name=r"Local\DD2CombatProbeReader-v1"):
    """Share the single probe reader with other updated local processes."""
    if os.name != "nt":
        yield True
        return
    import ctypes
    from ctypes import wintypes

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateMutexW.argtypes = (ctypes.c_void_p, wintypes.BOOL, wintypes.LPCWSTR)
    kernel.CreateMutexW.restype = wintypes.HANDLE
    for api in ("CloseHandle", "ReleaseMutex"):
        getattr(kernel, api).argtypes = (wintypes.HANDLE,)
    kernel.WaitForSingleObject.argtypes = (wintypes.HANDLE, wintypes.DWORD)
    kernel.WaitForSingleObject.restype = wintypes.DWORD
    handle = kernel.CreateMutexW(None, False, name)
    if not handle:
        yield False
        return
    acquired = kernel.WaitForSingleObject(handle, 0) in (0, 0x80)
    try:
        yield acquired
    finally:
        if acquired:
            kernel.ReleaseMutex(handle)
        kernel.CloseHandle(handle)


def shared_read(path):
    """Open read-only and permit writers to rename our open file on Windows."""
    if os.name != "nt":
        return Path(path).open("rb")
    import ctypes
    from ctypes import wintypes
    import msvcrt

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    create = kernel.CreateFileW
    create.argtypes = (wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p,
                       wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE)
    create.restype = wintypes.HANDLE
    handle = create(os.fspath(path), 0x80000000, 7, None, 3, 0x80, None)
    if handle == ctypes.c_void_p(-1).value:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        fd = msvcrt.open_osfhandle(handle, os.O_RDONLY | os.O_BINARY)
    except OSError:
        kernel.CloseHandle.argtypes = (wintypes.HANDLE,)
        kernel.CloseHandle(handle)
        raise
    return os.fdopen(fd, "rb")


def newest_packet(path, prefix):
    """Prefer the latest instance advertisement. Ignore absent or unrelated names."""
    path = Path(path)
    newest = 0, path
    for candidate in path.parent.glob(prefix + "-*.json"):
        if not HEX32.fullmatch(candidate.stem[len(prefix) + 1:]) or candidate.is_symlink():
            continue
        try:
            newest = max(newest, (candidate.stat().st_mtime_ns, candidate))
        except FileNotFoundError:
            continue
    return newest[1]


def fingerprint(path):
    if path.is_symlink() or not path.is_file():
        raise FileNotFoundError(path)
    with shared_read(path) as stream:
        s = os.fstat(stream.fileno())
        if s.st_size > 16 * 1024 * 1024:
            raise ValueError("file too large to verify ownership")
        data = stream.read(16 * 1024 * 1024 + 1)
    return s.st_dev, s.st_ino, len(data), sha256(data).digest()


def restore_file(staged, path):
    """Restore without replacing an object that arrived during the transaction."""
    os.link(staged, path, follow_symlinks=False)
    staged.unlink()
    staged.parent.rmdir()


def isolate_file(path, expected):
    """Move to a newly-owned directory, verify the actual moved object, then allow commit."""
    if fingerprint(path) != expected:
        raise FileExistsError(f"ownership changed: {path}")
    stash = Path(tempfile.mkdtemp(prefix=".dd2-advisor-isolate-", dir=path.parent))
    staged = stash / (path.name + ".hold")
    try:
        os.rename(path, staged)
    except OSError:
        stash.rmdir()
        raise
    try:
        matches = fingerprint(staged) == expected
    except (OSError, ValueError):
        matches = False
    if not matches:
        try:
            restore_file(staged, path)
        except OSError as exc:
            raise FileExistsError(f"ownership changed; preserved object at {staged}") from exc
        raise FileExistsError(f"ownership changed: {path}")
    return staged


def discard_file(staged, expected):
    if fingerprint(staged) != expected:
        raise FileExistsError(f"changed object preserved at {staged}")
    staged.unlink()
    staged.parent.rmdir()


def replace_packet(source, destination, expected):
    """Windows may briefly refuse replacement while the old packet is open."""
    deadline = monotonic() + .25
    while True:
        if fingerprint(destination) != expected:
            raise FileExistsError(f"ownership changed: {destination}")
        try:
            os.replace(source, destination)
            return
        except PermissionError as error:
            if getattr(error, "winerror", None) not in (5, 32, 33) or monotonic() >= deadline:
                raise
            sleep(.002)


class OwnedFile:
    """Advertise with a no-clobber first write, then replace only our own file."""
    def __init__(self, path, *, atomic_replace=False):
        self.path = Path(path)
        self.atomic_replace = atomic_replace
        self.identity = None

    def publish(self, data):
        parent = self.path.absolute().parent
        if parent.resolve() != parent:
            raise OSError("redirected output directory")
        descriptor, name = tempfile.mkstemp(prefix=".dd2-advisor-", dir=parent)
        staged = None
        try:
            with os.fdopen(descriptor, "wb") as out:
                out.write(data)
            new_identity = fingerprint(Path(name))
            if self.atomic_replace and self.identity is not None:
                try:
                    replace_packet(name, self.path, self.identity)
                except FileNotFoundError:
                    self.identity = None
                else:
                    self.identity = new_identity
                    return
            if self.identity is not None:
                try:
                    staged = isolate_file(self.path, self.identity)
                except FileNotFoundError:
                    self.identity = None
            try:
                os.link(name, self.path)
            except OSError:
                if staged is not None:
                    try:
                        restore_file(staged, self.path)
                    except OSError as exc:
                        raise FileExistsError(f"concurrent publication; previous file preserved at {staged}") from exc
                raise
            previous, self.identity = self.identity, new_identity
            if staged is not None:
                discard_file(staged, previous)
        finally:
            Path(name).unlink(missing_ok=True)

    def clear(self):
        try:
            if self.identity is not None:
                if fingerprint(self.path) == self.identity:
                    staged = isolate_file(self.path, self.identity)
                    try:
                        discard_file(staged, self.identity)
                    except OSError:
                        restore_file(staged, self.path)
                        raise
                self.identity = None
        except FileNotFoundError:
            self.identity = None


def is_observation_output(path):
    path = Path(path)
    return (path.name == "observation.json" and re.fullmatch(r"\d+(?:-\d+)?", path.parent.name)
            and path.parent.parent.name == "live" and path.parent.parent.parent.name == "DD2Advisor")


class ProbeCache:
    def __init__(self, clock=time):
        self.clock = clock
        self.lock = Lock()
        self.latest = None
        self.identity = None
        self.mirror = os.environ.get("DD2_ADVISOR_OBSERVATION")
        self.mirror_file = None
        self.mirror_lock = Lock()
        self.mirror_closed = False
        self.retired_mirrors = []

    def publish_mirror(self):
        with self.mirror_lock:
            if self.mirror_closed or not self.mirror or not is_observation_output(self.mirror):
                return
            try:
                next_file = None
                if self.latest is not None:
                    next_file = OwnedFile(Path(self.mirror).with_name(f"observation-{uuid4().hex}.json"))
                    next_file.publish(json.dumps(self.latest, allow_nan=False).encode("utf-8"))
                if self.mirror_file:
                    self.retired_mirrors.append(self.mirror_file)
                self.mirror_file = next_file
                self.retire_mirrors()
            except (OSError, ValueError) as error:
                self.report_mirror_error(error)

    def close_mirror(self):
        with self.mirror_lock:
            self.mirror_closed = True
            if self.mirror_file:
                self.retired_mirrors.append(self.mirror_file)
                self.mirror_file = None
            for _ in range(3):
                self.retire_mirrors()

    def retire_mirrors(self):
        pending = []
        for previous in self.retired_mirrors:
            try:
                previous.clear()
            except (OSError, ValueError) as error:
                pending.append(previous)
                self.report_mirror_error(error)
        self.retired_mirrors = pending

    def report_mirror_error(self, error):
        if not getattr(self, "mirror_warned", False):
            import warnings
            warnings.warn(f"Advisor mirror ownership or I/O error: {error}", stacklevel=2)
            self.mirror_warned = True

    def clear(self):
        with self.lock:
            self.latest = self.identity = None

    def ingest(self, snapshot):
        kind = snapshot.get("kind")
        stream, seq = snapshot.get("stream"), snapshot.get("seq")
        captured = snapshot.get("captured_at_ms")
        identity_fields = ((stream, HEX32), (snapshot.get("battle"), HEX32),
                           (snapshot.get("assembly_sha256"), HEX64))
        if (type(snapshot.get("version")) is not int or snapshot["version"] != VERSION
                or kind not in ("state", "inactive", "battle_end", "selection")
                or type(seq) is not int or seq <= 0 or type(captured) is not int or not 0 <= captured < 2**53
                or any(not isinstance(value, str) or not rx.fullmatch(value) for value, rx in identity_fields)):
            raise ValueError("invalid combat probe header")
        with self.lock:
            previous = self.identity
            identity = (stream, snapshot["assembly_sha256"], seq)
            heartbeat = snapshot.get("heartbeat_at_ms")
            if heartbeat is not None:
                wire_seq = snapshot.get("wire_seq", seq)
                if (snapshot.get("plugin_version") not in HEARTBEAT_PROBE_VERSIONS or kind == "selection"
                        or type(heartbeat) is not int or heartbeat < captured
                        or type(wire_seq) is not int or wire_seq < seq):
                    raise ValueError("invalid combat probe heartbeat")
                if previous and previous[:2] == identity[:2]:
                    ordered = snapshot.get("plugin_version") in ("0.1.3", PROBE_VERSION) and "wire_seq" in snapshot
                    if wire_seq < previous[2] or (ordered and wire_seq == previous[2]):
                        return
                self.identity = (*identity[:2], wire_seq)
                self.latest = dict(snapshot, received_at_ms=int(self.clock() * 1000))
                return
            if previous and previous[:2] == identity[:2] and seq <= previous[2]:
                self.latest = None
                raise ValueError("combat probe sequence went backwards")
            continuous = previous is None or previous == (*identity[:2], seq - 1)
            self.identity = identity
            if kind == "selection":
                turn = self.latest
                skill = snapshot.get("selected_skill")
                if not continuous or turn is None:
                    self.latest = None
                    return
                if not (turn["kind"] == "state"
                        and type(snapshot.get("turn_seq")) is int and snapshot["turn_seq"] == turn["seq"]
                        and type(snapshot.get("actor")) is int and snapshot["actor"] == turn.get("actor")
                        and all(turn[field] == snapshot[field] for field in ("stream", "battle", "assembly_sha256"))
                        and "selected_skill" in snapshot and (skill is None or isinstance(skill, str))):
                    self.latest = None
                    raise ValueError("invalid combat probe selection")
                self.latest = dict(turn, selected_skill=skill, heartbeat_at_ms=captured)
            else:
                self.latest = (dict(snapshot, received_at_ms=int(self.clock() * 1000))
                               if continuous else None)

    def read(self, *, coach=False, include_inactive=False, fresh=False):
        with self.lock:
            snapshot = self.latest
            if snapshot is None:
                return None
            age = self.clock() - snapshot["captured_at_ms"] / 1000
            active_age = self.clock() - snapshot.get("heartbeat_at_ms", snapshot["captured_at_ms"]) / 1000
            if (age < -1 or (snapshot.get("plugin_version") in HEARTBEAT_PROBE_VERSIONS and not -1 <= active_age <= HEARTBEAT_AGE_S)
                    or ((fresh or not coach) and age > MAX_AGE_S)):
                return None
            if snapshot["kind"] != "state" and not (coach and include_inactive):
                return None
            if coach:
                return {key: value for key, value in snapshot.items() if key != "rng"}
            return snapshot

    def show_if_current(self, key, show):
        # Check and enqueue under the same lock, so an inactive event cannot race the advice.
        with self.lock:
            snapshot = self.latest
            fields = ("stream", "battle", "assembly_sha256", "seq", "round", "turn",
                      "actor", "captured_at_ms")
            if (snapshot is None or snapshot["kind"] != "state"
                    or list(key) != [snapshot.get(field) for field in fields]):
                return None
            return show()

    def consume(self, source, stop):
        while not stop.is_set():
            line = source.readline(MAX_LINE + 1)
            if not line:
                return
            if len(line) > MAX_LINE or not line.endswith(b"\n"):
                raise ValueError("incomplete combat probe message")
            snapshot = json.loads(line)
            if not isinstance(snapshot, dict):
                raise ValueError("invalid combat probe message")
            self.ingest(snapshot)
            self.publish_mirror()

    def watch(self, stop, opener=PIPE.open, connected=None, disconnected=None):
        while not stop.is_set():
            with reader_slot() as acquired:
                if acquired:
                    self._watch_owned(stop, opener, connected, disconnected)
                    return
            stop.wait(.5)

    def _watch_owned(self, stop, opener, connected, disconnected=None):
        while not stop.is_set():
            try:
                with opener("rb") as source:
                    if connected:
                        connected(source)
                    self.consume(source, stop)
            except (OSError, ValueError, RecursionError):
                pass
            finally:
                if disconnected:
                    disconnected()
                self.clear()
                self.publish_mirror()
            stop.wait(.05)

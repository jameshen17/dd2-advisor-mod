
"""Handle one local settings request at a time with expiring export previews."""
import json
import re
from time import monotonic, time
from uuid import uuid4

from issue_export import catalogue_skill_ids, prepare_export
from probe_pipe import OwnedFile, shared_read
from record import MAX_BATTLE_BYTES, battle_path, delete_recordings

ID = re.compile(r"[a-f0-9]{32}")


class EvidenceBridge:
    def __init__(self, folder, record, exports, fallback, stop_writing, *, archive_root=None, localization=None):
        self.folder, self.record = folder, record
        self.exports, self.fallback = exports, fallback
        self.stop_writing = stop_writing
        self.archive_root = archive_root
        self.localization = localization
        self.pending = None
        self.responses = []

    def latest_battle(self):
        candidates = {battle_path(self.record)} if self.record else set()
        if self.archive_root is not None:
            root = self.archive_root.resolve()
            for path in root.glob("*/*/*.events.battles.jsonl"):
                mode, session, name = path.relative_to(root).parts
                if (mode in ("summary", "detailed") and re.fullmatch(r"\d+-\d+", session)
                        and re.fullmatch(r"[a-f0-9]{32}\.events\.battles\.jsonl", name) and path.resolve() == path):
                    candidates.add(path)
        existing = []
        for path in candidates:
            try:
                existing.append((path.stat().st_mtime_ns, path))
            except FileNotFoundError:
                pass
        for _, path in sorted(existing, reverse=True):
            try:
                with shared_read(path) as source:
                    data = source.read(MAX_BATTLE_BYTES + 1)
            except FileNotFoundError:
                continue
            if len(data) > MAX_BATTLE_BYTES:
                raise ValueError("recording exceeds limit")
            number = data.count(b"\n")
            if number:
                return path, number
        return None

    def handle(self, message):
        now = monotonic()
        self.expire_ticket(now)
        operation = message.get("op")
        try:
            if operation == "preview" and message.get("battle") == "latest":
                self.pending = None
                latest = self.latest_battle()
                if latest is None:
                    return self.error("empty")
                path, number = latest
                try:
                    approved = catalogue_skill_ids(self.localization) if self.localization is not None else ()
                except (OSError, ValueError):
                    approved = ()
                exported = prepare_export(path, number, approved_skills=approved)
                ticket = uuid4().hex
                self.pending = (ticket, now + 120, exported)
                return dict(ok=True, number=number, ticket=ticket, files=exported.preview())
            if operation == "write":
                if self.pending is None or message.get("ticket") != self.pending[0]:
                    return self.error("ticket")
                _, _, exported = self.pending
                self.pending = None
                filename = f"DD2Advisor-{uuid4().hex}.zip"
                try:
                    self.exports.mkdir(parents=True, exist_ok=True)
                    exported.write(self.exports / filename)
                except (PermissionError, FileExistsError):
                    self.fallback.mkdir(parents=True, exist_ok=True)
                    exported.write(self.fallback / filename)
                    return dict(ok=True, location="user_logs")
                return dict(ok=True)
            if operation == "delete":
                self.pending = None
                owned = self.stop_writing()
                if self.record is not None:
                    delete_recordings(self.record, owned)
                    self.record = None
                return dict(ok=True)
            return self.error("operation")
        except OSError:
            return self.error("io")
        except (ValueError, KeyError, TypeError, RecursionError):
            return self.error("invalid")

    def expire_ticket(self, now):
        if self.pending and now >= self.pending[1]:
            self.pending = None

    @staticmethod
    def error(code):
        return dict(ok=False, error=code)

    def poll(self):
        now = monotonic()
        self.expire_ticket(now)
        self.clear_responses(now)
        request = self.folder / "advisor-evidence.request.json"
        if not request.is_file():
            return
        claimed = self.folder / f".evidence-{uuid4().hex}.tmp"
        try:
            request.rename(claimed)
        except OSError:
            return
        try:
            if claimed.resolve() != claimed or not -1 <= time() - claimed.stat().st_mtime <= 8:
                return
            with shared_read(claimed) as source:
                data = source.read(4097)
            if len(data) > 4096:
                return
            message = json.loads(data)
            identity = message.get("id") if isinstance(message, dict) else None
            if not isinstance(identity, str) or not ID.fullmatch(identity):
                return
            response = OwnedFile(self.folder / f"evidence-{identity}.result.json", atomic_replace=True)
            response.publish(json.dumps(self.handle(message), ensure_ascii=True).encode("ascii"))
            self.responses.append((now + 10, response))
        except (OSError, ValueError, RecursionError):
            pass
        finally:
            try:
                claimed.unlink(missing_ok=True)
            except OSError:
                pass

    def clear_responses(self, now):
        keep = []
        for deadline, response in self.responses:
            if deadline > now:
                keep.append((deadline, response))
            else:
                try:
                    response.clear()
                except OSError:
                    keep.append((now + 1, response))
        self.responses = keep

    def close(self):
        self.pending = None
        self.clear_responses(float("inf"))

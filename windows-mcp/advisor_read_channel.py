"""Read combat context and journal entries from the local action component."""

import json
import os
import re
import stat
from pathlib import Path
from time import monotonic, sleep, time
from uuid import uuid4


def prune_results(folder):
    """Only expire our older, explicitly identified replies."""
    try:
        if folder.resolve() != folder.absolute():
            return
        cutoff = time() - 86400
        for path in folder.glob("*.result.json"):
            if not re.fullmatch(r"[0-9a-f]{32}\.result\.json", path.name):
                continue
            try:
                info = path.lstat()
                if (not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or info.st_mtime >= cutoff
                        or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT
                        or info.st_size > 1024 * 1024):
                    continue
                row = json.loads(path.read_bytes())
                current = path.lstat()
                if (isinstance(row, dict) and row.get("advisor_request") == path.name[:32]
                        and isinstance(row.get("status"), str) and current.st_ino == info.st_ino
                        and current.st_dev == info.st_dev and current.st_size == info.st_size
                        and current.st_mtime_ns == info.st_mtime_ns):
                    path.unlink()
            except (OSError, ValueError, RecursionError):
                continue
    except OSError:
        pass


def send_request(folder: Path, filename: str, request: dict, timeout: float) -> dict:
    if (filename, request.get("operation")) not in (
            ("advisor-context.json", "combat_context"), ("advisor-journal.json", "battle_journal")):
        raise ValueError("Unknown battle read operation")
    if not folder.is_dir():
        return {"status": "plugin_unavailable"}
    request.update(id=uuid4().hex, expires_at_ms=int(time() * 1000) + 5000)
    temporary = folder / (request["id"] + ".tmp")
    pending = folder / filename
    result = folder / (request["id"] + ".result.json")
    try:
        temporary.write_text(json.dumps(request), encoding="utf-8")
        try:
            # Windows rename refuses to replace an outstanding request.
            os.rename(temporary, pending)
        except FileExistsError:
            return {"status": "request_pending"}
    except OSError as exc:
        return {"status": "request_io_error", "message": str(exc)}
    finally:
        temporary.unlink(missing_ok=True)

    deadline = monotonic() + timeout
    while monotonic() < deadline:
        try:
            ack = json.loads(result.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            sleep(0.05)
        else:
            result.unlink(missing_ok=True)
            ack.pop("advisor_request", None)
            ack["request_id"] = request["id"]
            return ack
    return {"status": "ack_timeout", "request_id": request["id"],
            "message": "Verify the current game state before retrying."}

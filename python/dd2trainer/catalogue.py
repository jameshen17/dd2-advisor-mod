"""Read translated actor and skill names from the selected installation."""
from __future__ import annotations

import os
from functools import lru_cache
from pathlib import Path


def parse_po(path: Path) -> dict[str, tuple[str, str]]:
    """msgctxt -> (msgid, msgstr). Handles multi-line strings."""
    out: dict[str, tuple[str, str]] = {}
    ctxt = mid = mstr = None
    cur = None

    def unq(s: str) -> str:
        s = s.strip()
        if s.startswith('"') and s.endswith('"'):
            s = s[1:-1]
        return s.replace('\\n', "\n").replace('\\"', '"').replace("\\\\", "\\")

    def flush():
        if ctxt is not None and mid is not None:
            out[ctxt] = (mid, mstr or "")

    with open(path, encoding="utf-8") as fh:
        for line in fh:
            line = line.rstrip("\n")
            if line.startswith("msgctxt "):
                flush()
                ctxt, mid, mstr, cur = unq(line[8:]), None, None, "ctxt"
            elif line.startswith("msgid "):
                mid, cur = unq(line[6:]), "id"
            elif line.startswith("msgstr "):
                mstr, cur = unq(line[7:]), "str"
            elif line.startswith('"') and cur:
                if cur == "ctxt":
                    ctxt += unq(line)
                elif cur == "id":
                    mid += unq(line)
                else:
                    mstr = (mstr or "") + unq(line)
        flush()
    return out


class Catalogue:
    def __init__(self, entries):
        self.entries = entries

    def text(self, key: str) -> str | None:
        e = self.entries.get(key)
        return (e[1] or e[0]) if e else None

    def skill_name(self, skill_id: str) -> str | None:
        return self.text(f"skill_name_{skill_id}")

    def actor_name(self, actor_id: str) -> str | None:
        return self.text(actor_id)


@lru_cache(maxsize=4)
def load_localization(lang: str = "zh_CN", root: str | None = None) -> Catalogue:
    folder = root or os.environ.get("DD2_LOC_DIR")
    if not folder:
        raise FileNotFoundError("No localization folder configured")
    return Catalogue(parse_po(Path(folder) / f"{lang}.po"))

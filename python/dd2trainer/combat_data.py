"""Combat facts from the selected installation."""
from __future__ import annotations

import os
from functools import lru_cache
from pathlib import Path


def _elements(path: Path):
    """(id, class, {key: [values]}) per element_start..element_end block."""
    cur = None
    for line in path.read_text(encoding="utf-8", errors="replace").splitlines():
        parts = line.rstrip("\r").split(",")
        if parts[0] == "element_start" and len(parts) >= 3:
            cur = (parts[1], parts[2], {})
        elif parts[0] == "element_end":
            if cur:
                yield cur
            cur = None
        elif cur is not None and parts[0]:
            cur[2].setdefault(parts[0], []).append([v for v in parts[1:] if v != ""])


def _first(d: dict, key: str) -> str | None:
    v = d.get(key)
    return v[0][0] if v and v[0] else None


ITEM_FILES = ("item_data_export.Group.csv", "trinkets_data_export.Group.csv", "stagecoach_upgrades_export.Group.csv",
              "stagecoach_upgrades_hardcoded_export.Group.csv")


@lru_cache(maxsize=1)
def _tables(root: str | None = None) -> tuple[dict, dict]:
    base = Path(root or os.environ["DD2_DATA_DIR"])
    items: dict[str, dict] = {}
    for f in ITEM_FILES:
        p = base / f
        if not p.exists():
            continue
        for eid, cls, d in _elements(p):
            items.setdefault(eid, {})[cls] = d
    buffs: dict = {}
    for filename in ("buff_data_export.Group.csv", "trinkets_actor_effect_trigger_data_export.Group.csv"):
        p = base / filename
        if p.exists():
            for eid, cls, d in _elements(p):
                buffs[(cls, eid)] = d
    return items, buffs


@lru_cache(maxsize=1)
def _class_tags(root: str | None = None) -> dict:
    """Index path, quirk and item tags, preferring base definitions."""
    base = Path(root or os.environ["DD2_DATA_DIR"])
    out: dict = {}
    base_definitions = set()
    for p in sorted(base.rglob("*.csv"), key=lambda p: p.relative_to(base).parts):
        secondary = p.relative_to(base).as_posix().startswith(("kingdom", "infernal_flame"))
        for eid, cls, d in _elements(p):
            if cls not in ("ActorDataPath", "Quirk", "Item"):
                continue
            key = (cls, eid)
            if secondary and key in base_definitions:
                continue
            rows = d.get("m_Tags") or d.get("m_tags") or []
            out[key] = list(dict.fromkeys(t for r in rows for t in r if t))
            if not secondary:
                base_definitions.add(key)
    return out


def actor_path_id(path) -> str | None:
    if isinstance(path, dict):
        path = path.get("m_Id") or path.get("id")
    return path if isinstance(path, str) and path else None


def hero_ext_facts(actor: dict, root: str | None = None, *, coach_items=None) -> list[list[str]]:
    """Path, quirk and equipped-item facts for condition evaluation."""
    tags = _class_tags(root)
    out = []
    path = actor_path_id(actor.get("actor_path"))
    if path:
        if ("ActorDataPath", path) not in tags:
            out.append(["unknown", "path_tag_amount"])
        out += [["path_tag_amount", t] for t in tags.get(("ActorDataPath", path), [])]
    elif "actor_path" not in actor:
        out.append(["unknown", "path_tag_amount"])
    if not isinstance(actor.get("QuirkContainer"), list):
        out.extend([["unknown", "quirk"], ["unknown", "quirk_tag_amount"]])
    for q in actor.get("QuirkContainer") or []:
        qid = q.get("m_Definition") if isinstance(q, dict) else None
        if qid:
            out.append(["quirk", qid])
            if ("Quirk", qid) not in tags:
                out.append(["unknown", "quirk_tag_amount"])
            out += [["quirk_tag_amount", t] for t in tags.get(("Quirk", qid), [])]
    for inventory, tag_kind in (("trinket_inventory", "trinket_equipped_tag"),
                                ("combat_inventory", "combat_item_equipped_tag")):
        items = actor.get(inventory)
        if isinstance(items, dict):
            items = items.get("m_items")
        if not isinstance(items, list):
            out.extend([["unknown", tag_kind], ["unknown", "item_equipped_tag"]])
            if inventory == "combat_inventory":
                out.append(["unknown", "combat_item_equipped"])
            continue
        out.append(["known", tag_kind])
        if inventory == "combat_inventory":
            out.append(["known", "combat_item_equipped"])
        for item in items:
            if not isinstance(item, dict) or not item.get("def"):
                continue
            item_id = item["def"]
            quantity = max(0, int(item.get("qty", 1)))
            if inventory == "combat_inventory":
                out += [["combat_item_equipped", item_id]] * quantity
            item_tags = tags.get(("Item", item_id))
            if item_tags is None and quantity:
                out.extend([["unknown", tag_kind], ["unknown", "item_equipped_tag"]])
                continue
            for t in item_tags or []:
                out += [[tag_kind, t], ["item_equipped_tag", t]] * quantity
    if coach_items is not None:
        out.append(["known", "stagecoach_equipment"])
        for item in coach_items:
            item_tags = tags.get(("Item", item))
            if item_tags is None:
                out.append(["unknown", "item_equipped_tag"])
            else:
                out += [["item_equipped_tag", tag] for tag in item_tags]
    return out

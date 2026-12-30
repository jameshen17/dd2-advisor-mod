"""Reserve equipped actions using only the observed party and supplies."""
from collections import Counter
from functools import lru_cache
import json
import os


@lru_cache(maxsize=512)
def is_heal(root, item, db):
    from dd2trainer.combat_data import _first, _tables

    facts = _tables(root)[0].get(item, {}).get("Item", {})
    if not facts and db.combat_item_skill(item):
        raise ValueError("状态资料不完整，无法读取战斗道具类别")
    if _first(facts, "m_type") != "combat":
        return False
    skill = db.skill_info(item)
    if not skill:
        raise ValueError("状态资料不完整，无法读取战斗道具效果")
    info = json.loads(skill) if isinstance(skill, str) else skill
    return ("heal" in (info.get("tags") or ())
            or any(effect.startswith("heal_amount") for effect in (info.get("effects") or ())))


def quantities(state):
    inv = Counter(state["inventory"])
    for hero in state["party"]:
        for slot in hero["combat_items"]:
            if slot["id"]:
                inv[slot["id"]] += slot["quantity"]
    return inv


def combat_reservations(world, frame, *, db=None, root=None, reserve=2):
    """Return each held action and the rule that reserves it."""
    from dd2trainer.eyes import held_item_reason

    scenario = frame["simulation"]["scenario"]
    configs = scenario["m_BattleConfigurations"]
    index = scenario["m_CurrentBattleConfigurationIndex"]
    if type(index) is not int or not 0 <= index < len(configs):
        raise ValueError("无法确认当前战斗配置索引")
    config = configs[index]
    held_items = {slot["id"] for hero in world["party"] for slot in hero.get("combat_items", ()) if slot["id"]}
    items = {row["action"]: row["action"].removeprefix("item:") for row in frame["legal_actions"]
             if row["action"].startswith("item:") or row["action"] in held_items}
    result = {}
    enemies = {kind for team in frame.get("teams", ()) if team["team"] == 1
               for actor in team["actors"] if actor["alive"] for kind in actor["type_ids"]}
    if world.get("boss") == "eyes":
        for action, item in items.items():
            if reason := held_item_reason(world.get("boss"), config, enemies, item):
                result[action] = reason
    if ("dungeon" in config or config.startswith("mountain") or
            any(h["hp"] <= .4 * h["max_hp"] or h["stress"] >= 8 for h in world["party"])):
        return result
    if not items:
        return result
    if db is None:
        from dd2trainer import load_db
        db = load_db()
    root = root or os.environ["DD2_DATA_DIR"]
    want = max(2, reserve)
    have = sum(q for item, q in quantities(world).items() if is_heal(root, item, db))
    if have <= want:
        result.update((action, "combat_reservations.boss_heal_reserve") for action, item in items.items()
                      if is_heal(root, item, db))
    return result

"""Adapt observations to the pinned formal controller without choosing independently."""
from collections import defaultdict
import os
from pathlib import Path
import sys


def load(root, rules=None, *, strategy_receipt=None):
    root = Path(root).resolve()
    approved = None
    if strategy_receipt is not None:
        from strategy_contract import EXTENSION, check_strategy
        if rules is None:
            raise ValueError("独立运行时需要指定游戏规则目录。")
        approved = check_strategy(root, strategy_receipt)
    if rules is None:
        raise ValueError("状态资料不完整，未指定游戏规则目录")
    rules = Path(rules).resolve()
    sys.path.insert(0, str(root / "native-combat-action"))
    if not rules.is_dir():
        raise ValueError("状态资料不完整，找不到游戏规则目录")
    os.environ["DD2_DATA_DIR"] = str(rules)
    import simulator_policy
    from simulator_policy import Simulator, map_actions

    sim = Simulator(root, threads=1)
    sim.verify_live_runtime()
    from dd2trainer import _sim, tactics
    from simulator_policy import NeedReview

    if approved is not None and (
            Path(_sim.__file__).resolve() != root / EXTENSION
            or sim.extension_sha256 != approved["files"][EXTENSION]
            or getattr(simulator_policy, "COMBAT_RULES_REVISION", None) != approved["requires"]["combatRules"]
            or type(getattr(_sim, "COMBAT_RULES_REVISION", None)) is not int
            or _sim.COMBAT_RULES_REVISION != approved["requires"]["combatRules"]
            or type(getattr(_sim, "ORDERED_ROLLOUT_ABI", None)) is not int
            or _sim.ORDERED_ROLLOUT_ABI != approved["requires"]["orderedRollout"]):
        raise NeedReview("策略的模拟器路径、校验值或并行接口不兼容。")
    if tactics.HOLD_STRESS != 5 or _sim.hold_stress() != 5:
        raise NeedReview("Advisor requires stress line 5 in both Python and the loaded extension")
    print(f"Advisor simulator SHA-256 {sim.extension_sha256}; stress line 5", flush=True)
    return sim, map_actions


class UnsupportedChapter(ValueError):
    pass


# Both ExtendedBoss rows in the installed rules derive from these confessions.
EXTENDED_CHAPTERS = {"brain_extended": "brain", "lungs_extended": "lungs"}
VERIFIED_CHAPTERS = {"eyes", "brain_extended"}


def chapter_family(chapter):
    from combat_preflight import CONFESSION_IDS

    family = EXTENDED_CHAPTERS.get(chapter, chapter)
    if family not in CONFESSION_IDS:
        raise UnsupportedChapter(chapter)
    return family


def reservation_world(frame, *, conservative=False):
    from simulator_policy import inventory_rows

    context = frame["simulation"]["context"]
    supplies = defaultdict(int)
    items = None if conservative else context.get("items")
    if isinstance(items, list):
        for item_id, count in items:
            supplies[item_id] += count
    party = next(team["actors"] for team in frame["teams"] if team["team"] == 0)
    return {
        "boss": context["ctx"]["boss"],
        # Missing inventory is treated as no spare supplies. Equipped items still count.
        "inventory": dict(supplies),
        "party": [
            dict(hp=hero["hp"], max_hp=hero["max_hp"], stress=hero["stress"],
                 combat_items=[dict(id=item["def"], quantity=item["qty"])
                               for item in inventory_rows(hero["simulation"], "combat_inventory") if item])
            for hero in party if hero["alive"]
        ],
    }


def resolve(sim, frame, choices=None, map_actions=None, *, confirmed_memory=None, world=None, on_pick=None, on_preview=None):
    from combat_reservations import combat_reservations
    from simulator_policy import inventory_rows, NeedReview

    state = reservation_world(frame) if world is None else world
    native_chapter = state["boss"]
    chapter = chapter_family(native_chapter)

    if getattr(sim, "rules_root", None):
        from dd2trainer.combat_data import _tables
        known, _ = _tables(sim.rules_root)
        for side in frame["teams"]:
            for actor in side["actors"]:
                if actor["alive"] and actor["rank"] is not None:
                    equipped = inventory_rows(actor["simulation"], "trinket_inventory")
                    if unknown := [item["def"] for item in equipped if item and item["def"] not in known]:
                        raise NeedReview(f"Unknown equipped trinkets: {unknown}")

    held = set(combat_reservations(state, frame, db=getattr(sim, "db", None),
                                   root=getattr(sim, "rules_root", None)))
    if not any(row["action"] not in held for row in frame["legal_actions"]):
        held.clear()
    context = frame["simulation"]["context"]
    observed = context["ctx"]["boss"]
    if observed != native_chapter:
        raise NeedReview(f"Confession disagrees with native observation: {observed!r}, {native_chapter!r}")
    fallback = not isinstance(context.get("items"), list)
    if native_chapter != chapter:
        group = context.get("torch_group")
        if group not in {native_chapter, chapter}:
            raise NeedReview(f"Invalid torch group for {native_chapter!r}: {group!r}")
        context = {**context, "ctx": {**context["ctx"], "boss": chapter}, "torch_group": chapter}
    if fallback:
        context = {**context, "items": [], "inventory_unavailable": True}
    adapted = frame if not fallback and native_chapter == chapter else {
        **frame, "simulation": {**frame["simulation"], "context": context}
    }
    plan = sim.plan(adapted, memory={} if confirmed_memory is None else confirmed_memory, live=True,
                    excluded_actions=held, chapter=chapter, on_pick=on_pick, on_preview=on_preview,
                    include_immediate=True, allow_action_gaps=True)
    plan["advisor_native_chapter"] = native_chapter
    if fallback and held:
        plan["advisor_reservation_fallback"] = True
    return plan

"""Check the reachable part of the current encounter before starting any rollout."""
from functools import lru_cache
import json
from pathlib import Path
import sys


@lru_cache(maxsize=2)
def phantom_classes(root):
    """Use the local summon effects to find which heroes can bring in a phantom."""
    from dd2trainer.combat_data import _elements, _first

    classes = {}
    for _, kind, fields in _elements(Path(root) / "effect_data_export.Group.csv"):
        target = _first(fields, "m_ChangeClassActorId")
        if kind != "Effect" or not target or not target.startswith("boss_body_failure_"):
            continue
        conditions = {c for row in fields.get("all_conditions", ()) for c in row}
        for key in conditions:
            if key.startswith("performer_is_"):
                hero = key.removeprefix("performer_is_")
                if "hero_party_has_" + hero in conditions:
                    classes.setdefault(hero, set()).add(target)
    return classes


def checked_frame(sim, frame):
    """Return a scoped input, or a non-actionable reason. Never infer a successor."""
    sides = {side["team"]: side["actors"] for side in frame["teams"]}
    enemies = {actor["type_ids"][-1] for actor in sides[1]
               if actor["alive"] and actor["rank"] is not None and actor["type_ids"]}
    simulation = frame["simulation"]
    supplied = simulation.get("death_phases")
    observed = supplied if isinstance(supplied, dict) else {}
    used, missing = {}, set()

    @lru_cache(maxsize=128)
    def actor(name):
        try:
            info = json.loads(sim.db.actor_info(name) or "null")
            return info if isinstance(info, dict) else None
        except (ValueError, TypeError, RuntimeError):
            return None

    def check(source, category, accepts):
        info = actor(source)
        local = info.get("death_phase") if info else None
        target = local or observed.get(source)
        if not (info and isinstance(target, str) and target != source and accepts(target) and actor(target)):
            missing.add(category)
            return None
        if not local:
            used[source] = target
        return target

    for name in enemies:
        if name in ("boss_lungs_front", "boss_lungs_back"):
            check(name, "lungs", lambda target: target.endswith("_corpse") and target[:-7] == name)
        if name.startswith("boss_eyes_stalk_") and not name.endswith("_corpse"):
            stalk = name
            sizes = ("l", "m", "s")
            size = name.rsplit("_", 1)[-1]
            if size not in sizes:
                missing.add("eyes")
                continue
            for successor in (*sizes[sizes.index(size) + 1:], "s_corpse"):
                stalk = check(stalk, "eyes", lambda target: target.startswith("boss_eyes_stalk_")
                              and target.removeprefix("boss_eyes_stalk_") == successor)
                if not stalk:
                    break
        for family in ("arms", "body"):
            prefix = f"boss_{family}_phase"
            if not name.startswith(prefix):
                continue
            phase = name[len(prefix):]
            if phase not in ("1", "2", "3"):
                missing.add(family)
                continue
            current = name
            for ordinal in range(int(phase) + 1, 4):
                current = check(current, family, lambda target: target.startswith(prefix)
                                and target[len(prefix):] == str(ordinal))
                if not current:
                    break

    if any(name.startswith("boss_body_") for name in enemies):
        from dd2trainer.cowardice import ANGEL, FAILURE, SPACER

        check(ANGEL, "cherub", lambda target: target == SPACER)
        phantoms = {name for name in enemies if name.startswith(FAILURE)}
        try:
            options = phantom_classes(getattr(sim, "rules_root", None))
            for hero in sides[0]:
                if hero["alive"] and hero["rank"] is not None:
                    matches = {target for ident in hero["type_ids"] for target in options.get(ident, ())}
                    if not matches:
                        missing.add("phantom")
                    phantoms.update(matches)
        except (OSError, TypeError, ValueError):
            missing.add("phantom")
        for name in phantoms:
            check(name, "phantom", lambda target: target == SPACER)

    if missing:
        categories = sorted(missing)
        print("Advisor missing phase links: " + ", ".join(categories), file=sys.stderr, flush=True)
        return None, "phase_" + categories[0]
    if supplied is not None:
        frame = {**frame, "simulation": {**simulation, "death_phases": used}}
    return frame, None

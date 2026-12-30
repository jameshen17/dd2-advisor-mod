"""Score legal actions in a lair or its approach waves."""
from __future__ import annotations

import json

from . import GameDb

TABLE = "plague_eater_harvest_table"
GENERAL = "lost_battalion_boss_dreaming_general"
ROOT = "lost_battalion_boss_taproot"
LEVI = "coastal_boss_leviathan"
BOOK = "fanatic_librarian"
BOSSES = {TABLE, GENERAL, LEVI, BOOK, BOOK + "_ignited"}
ITEM, PASS = 128, 255


def approach(config):
    """Recognize the two fights before a boss in the four supported regions."""
    return config.startswith(("farm_dungeon_", "forest_dungeon_", "coast_dungeon_", "city_dungeon_")) and (
        "_dungeon_1" in config or "_dungeon_2" in config)


def mode_for(config, enemies):
    if approach(config):
        return "lair_approach"
    if BOSSES.intersection(enemies):
        return "lair"
    if any(enemy == "boss_eyes" or enemy.startswith("boss_eyes_stalk_") for enemy in enemies):
        return "eyes"
    return None

_ALLY_HEALS = ("pd_battlefield_medicine", "pd_indiscriminate_science", "occ_wyrd_reconstruction",
               "ves_divine_grace", "flg_deathless", "cru_battle_heal", "run_cauterize")


def _harvest_recovery(alive):
    """A longer fight needs two independent sources of direct healing.

    Count heroes, not skills. Losing a healer or dropping to two survivors
    ends the detour: meat no longer applies new hunger to a pair.
    """
    heroes = [u for u in alive if u["team"] == "heroes"]
    return len(heroes) > 2 and sum(any(s.startswith(_ALLY_HEALS) for s in u["skills"]) for u in heroes) >= 2


def _harvest_score(skill, target, unit, hero, boss):
    """Override only the sustain line. The ordinary boss race handles the rest."""
    if skill.startswith("occ_daemons_pull"):
        return -4  # Do not give the table an early front-rank double hit.
    if skill.startswith(_ALLY_HEALS) and unit["hp"] <= unit["max_hp"] * .40:
        return 9 - unit["hp"] / unit["max_hp"]
    if target == TABLE:
        if skill.startswith("occ_vulnerability_hex") and not boss["tokens"].get("vulnerable"):
            return 6
        if skill.startswith("occ_weakening_curse") and not boss["tokens"].get("weak"):
            return 5
        if skill.startswith("hwm_duelists_advance") and not hero["tokens"].get("riposte"):
            return 8
    # Putrid attacks ranks 1+2. Leave fetid alive so the table still has
    # somewhere to retreat. Once the table is low, finish it instead.
    if (target == "plague_eater_harvest_putrid_meat" and boss["hp"] > boss["max_hp"] / 3
            and not skill.startswith(("occ_vulnerability", "occ_weakening", "hwm_tracking"))):
        return 11 if skill.startswith(("hwm_duelists_advance", "hwm_open_vein", "hel_bleed_out")) else 8
    return None


def pick(battle, allowed=None, *, state=None, reserve=False, region="", scored=None):
    """Requires bossplan.configure at battle start. No draws from the battle RNG."""
    state = state or json.loads(battle.state_json())
    actors = state["actors"]
    labels = {a: label for a, label in zip(battle.legal_actions(), battle.action_labels(), strict=True)
              if allowed is None or a in allowed}
    if region:
        from .lair_items import restrict
        labels = restrict(state, labels, region)
    if reserve:
        ordinary = {a: name for a, name in labels.items() if not name.startswith("item:fire_bomb ->")}
        labels = ordinary or labels
    if not labels:
        raise ValueError("no executable lair move")
    if len(labels) == 1:
        return next(iter(labels))
    alive = [u for u in actors if u["alive"] and not u["corpse"]]
    boss = next((u for u in alive if u["id"] in BOSSES), None)
    key = boss["id"] if boss else ""
    # Two independent damage dealers covering ranks 3+4 can clear tangles
    # as a side effect. With only one, spend utility actions on the root.
    if key == GENERAL and sum(
        any(s.startswith(("pd_plague_grenade", "flg_rain_of_sorrows")) for s in u["skills"])
        for u in actors if u["team"] == "heroes"
    ) >= 2:
        scores = {move: value for move, value in battle.heuristic_scores(GameDb.default_weights(), 1, 42)
                  if move in labels}
        if scored is not None:
            scored.update(scores)
        return max(scores, key=scores.get)
    recover = key == TABLE and _harvest_recovery(alive)
    hero = actors[battle.current]
    # A speculative step is useful for free items, multi-target effects, rescue
    # and unfamiliar paths. The same private seed is used by every caller.
    raw = dict(battle.heuristic_scores(GameDb.default_weights(), 2, 733))
    best = max(raw[a] for a in labels)
    tangles = sum(bool(u["tokens"].get("taproot_tangle_b") or u["tokens"].get("taproot_tangle_c"))
                  for u in alive if u["team"] == "heroes")

    def score(a):
        skill, _, target = labels[a].partition(" -> ")
        unit = actors[a[1]] if a[1] < len(actors) else hero
        if a[0] == PASS:
            if skill == "harvest_hunger":
                return 100 + int(target.endswith("putrid_meat"))
            return raw[a] - best - .5
        if not key:
            return raw[a] - best
        if ITEM <= a[0] < PASS:
            if unit["team"] == "heroes":
                if unit["hp"] == 0 and any(x in skill for x in ("salve", "healing", "spring_water")):
                    return 20
                if (("bandage" in skill and any("bleed" in d[0] for d in unit["dots"]))
                        or ("antivenom" in skill and any("blight" in d[0] for d in unit["dots"]))
                        or ("laudanum" in skill and unit["stress"] >= 6)
                        or ("milk_soaked" in skill and unit["tokens"].get("blind"))):
                    return 15
            if target == key or (target == ROOT and tangles) or skill.startswith(("item:crows_feet", "item:fire_grenade", "item:scrap_grenade")):
                return 12
            return raw[a] - best - .2
        if "battlefield_medicine" in skill or "deathless" in skill or "divine_grace" in skill:
            if unit["hp"] == 0 or (unit["hp"] <= unit["max_hp"] * .25 and unit["dots"]):
                return 11 - unit["hp"] / unit["max_hp"]
        # Let expected health and effects break ties. One lucky enemy miss
        # cannot displace an available bleed or a deathblow.
        v = max(-1.2, raw[a] - best)
        if key == GENERAL:
            if target == ROOT:
                return v + (3 if tangles else -1)
            if tangles and skill.startswith(("pd_plague_grenade", "pd_blinding_gas", "maa_bellow",
                                              "pd_magnesium_rain", "hwm_grapeshot")):
                return v + 4
            return v + (2 if target == key else 0)
        if key == LEVI and target == LEVI + "_hand":
            return v + (5 if any(u["team"] == "heroes" and not u["alive"] and not u["corpse"] and u["hp"] > 0 for u in actors) else 2)
        if key == TABLE:
            if recover:
                bonus = _harvest_score(skill, target, unit, hero, boss)
                if bonus is not None:
                    return v + bonus
            if skill.startswith("maa_retribution") and not hero["tokens"].get("riposte"):
                return v + (6 if boss["hp"] > 12 else 0)
            if skill.startswith("pd_magnesium_rain") and boss["hp"] > 0:
                return v + 6
            if target.startswith("plague_eater_harvest_") and target != key:
                return v - 2
        if target == key:
            if skill.startswith(("jes_slice_off", "pd_incision", "hwm_open_vein")):
                return v + (7 if key == TABLE else 4)
            if skill.startswith("hwm_duelists_advance") and not hero["tokens"].get("riposte"):
                return v + 5
            if skill.startswith(("hwm_tracking_shot", "maa_bellow", "pd_blinding_gas")):
                return v + (4 if boss["tokens"].get("dodge") else .3)
            if skill.startswith(("pd_noxious_blast", "pd_plague_grenade")) and key != TABLE:
                return v + 5
            return v + 3
        if key.startswith(BOOK) and target.startswith(BOOK + "_stack"):
            return v + (4 if skill.startswith("pd_plague_grenade") else -2)
        return v

    if region:
        from .lair_items import adjustment

        scores = {move: score(move) + adjustment(state, labels[move], move, region, key) for move in labels}
    else:
        scores = {move: score(move) for move in labels}
    if scored is not None:
        scored.update(scores)
    return max(scores, key=scores.get)

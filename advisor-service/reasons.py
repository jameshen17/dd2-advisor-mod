"""Reason codes tied to evidence from the exact candidate."""
from math import isfinite
from collections import Counter
import json

from labels import Copy

# Match the upstream rule diagnostic independently of the display language.
_BREAK_PREFIX = "打散"


def attrition_explanation(plan):
    audit = plan.get("attrition")
    if not audit or len(audit.get("refined", ())) != 2:
        return None
    first, second = audit["refined"]
    if first["action"] != audit["initial"] or first["action"] == second["action"]:
        return None
    baseline, chosen = first["rollouts"], second["rollouts"]
    evidence = []
    improved = False
    for key, sign, wording in (("hp", 1, Copy.hp), ("stress", -1, Copy.stress)):
        left, right = baseline.get(key), chosen.get(key)
        if not all(type(x) in (int, float) and isfinite(x) and 0 <= x <= 1 for x in (left, right)):
            continue
        points = round((right - left) * 100, 1)
        if points:
            improved |= sign * points > 0
            direction = "+" if points > 0 else "−"
            value = f"{abs(points):g}%" if key == "hp" else f"{abs(points) / 10:.2f}".rstrip("0").rstrip(".")
            evidence.append(f"{wording} {direction}{value}")
    risks = audit.get("risks", ())
    risk_lower = (len(risks) == 2 and all(type(x) in (int, float) and isfinite(x) for x in risks)
                  and round(risks[0] - risks[1], 3) > 0)
    if risk_lower:
        summary = Copy.safer
    else:
        summary = Copy.better_after
    if improved or risk_lower:
        detail = Copy.after + "、".join(evidence) if evidence else Copy.compare_risk
        return summary, detail


def explanation_for(db, frame, row, target, plan, estimate, labels):
    if row["forced"]:
        if row["skill"].startswith("failure_ult_"):
            return "forced", Copy.duel_reward
        if row["skill"] == "harvest_hunger":
            return "forced", Copy.hunger
        return "forced", Copy.forced
    chapter = frame.get("simulation", {}).get("context", {}).get("ctx", {}).get("boss")
    if chapter in ("arms", "body") and target == frame.get("active_actor") and any(
            side["team"] == 0 and any(actor["id"] == target for actor in side["actors"])
            for side in frame.get("teams", ())):
        skill_id = row.get("skill", "")
        info = getattr(db, "skill_info", lambda _: None)(skill_id)
        if info and json.loads(info).get("friendly"):
            profile = getattr(db, "skill_profile", lambda _: None)(skill_id)
            groups = json.loads(profile).get("lists", {}) if profile else {}
            if any(effect.get("heal_amount") or effect.get("heal_percent")
                   for name, group in groups.items()
                   if name == "target_effects" or (name.startswith("performer_") and not name.startswith("performer_team"))
                   for effect in group):
                return "heal", Copy.prepare_heal
    if plan.get("mode") == "finals" and any(
            rule in {"arms", "blam", "item", "duel_choice", "exultation", "phantom", "cherubs", "reserve"}
            for rule, _, _ in plan.get("rules", ())):
        action = row.get("action", row["skill"])
        if action == "pass":
            return "policy", Copy.pass_turn
        if row["skill"].endswith("_move"):
            return "formation", Copy.reposition
        if action.startswith("item:") or any(rule == "item" for rule, _, _ in plan["rules"]):
            if "bandages" in (action.removeprefix("item:"), row["skill"]):
                return "cleanse", Copy.bandage
            return "item_gain", Copy.free_item
        side, unit = next(((team["team"], actor) for team in frame.get("teams", ())
                           for actor in team["actors"] if actor["id"] == target), (None, {}))
        if side == 1:
            types = unit.get("type_ids", ())
            raw = getattr(db, "skill_info", lambda _: None)(row["skill"])
            skill = json.loads(raw) if raw else {}
            raw = getattr(db, "skill_profile", lambda _: None)(row["skill"])
            effects = json.loads(raw).get("lists", {}).get("target_effects", ()) if raw else ()
            damaging = any(skill.get("damage", ())) or any(
                e.get("health_damage", 0) > 0 or e.get("dot_add") for e in effects)
            if not damaging:
                return "mechanism", Copy.enemy_support
            if any(t.startswith("boss_body_failure_") for t in types):
                return "damage", Copy.phantom
            if any(t == "boss_body_cherub" for t in types):
                return "damage", Copy.angel
            if any(t.startswith(("boss_body_phase", "boss_arms_phase", "boss_lungs_core")) for t in types):
                return "damage", Copy.focus_boss
            return "damage", Copy.attack
        if side == 0:
            raw = getattr(db, "skill_profile", lambda _: None)(row["skill"])
            groups = json.loads(raw).get("lists", {}) if raw else {}
            if any(e.get("heal_amount") or e.get("heal_percent")
                   for e in groups.get("target_effects", ())):
                who = Copy.self_target if target == frame.get("active_actor") else Copy.ally
                return "heal", Copy.heal_first.format(who)
            return "mechanism", Copy.support
        return "unclear", Copy.fallback
    if plan.get("mode") == "finals":
        for rule, _, _ in plan.get("rules", ()):
            if rule == "vent":
                return "mechanism", Copy.breath
            if rule == "core":
                return "damage", Copy.core
    units = {unit["id"]: (team["team"], unit) for team in frame["teams"] for unit in team["actors"]}
    actor = frame["active_actor"]
    samples = plan.get("immediate", [])
    profile = getattr(db, "skill_profile", lambda _: None)
    raw = profile(row["skill"])
    groups = json.loads(raw).get("lists", {}) if raw else {}
    effects = [effect for group in groups.values() for effect in group]
    data = getattr(db, "skill_info", lambda _: None)(row["skill"])
    skill = json.loads(data) if data else {}
    names = {uid: (labels.enemy(unit) if team == 1 and hasattr(labels, "enemy") else labels.actor(unit))
             for uid, (team, unit) in units.items()} if labels else {}
    name_counts = Counter(name.split("（")[0] for name in names.values())

    def describe(uid):
        if uid not in names:
            return Copy.self_target if uid == actor else Copy.target
        full = names[uid]
        short = full.split("（")[0]
        return full if name_counts[short] > 1 else short
    view = lambda uid: ("" if uid == target else describe(uid))

    def majority(uid, predicate):
        n = sum(str(uid) in state and predicate(state[str(uid)]) for state in samples)
        return n if samples and n * 2 > len(samples) else 0

    def added(uid, field, old):
        old = set(old)
        return majority(uid, lambda after: any(value not in old for value in field(after)))

    def applicable(uid):
        side, unit = units[uid]
        for name, group in groups.items():
            if name.startswith("performer_team") or name.startswith("friendly_team"):
                if side == 0: yield from group
            elif name.startswith("enemy_team"):
                if side == 1: yield from group
            elif name.startswith("performer") or "to_performer" in name:
                if uid == actor: yield from group
            elif uid == target or (skill.get("multi") and side == units[target][0] and
                                   unit["rank"] in skill.get("target", [])):
                yield from group

    friends = [uid for uid in dict.fromkeys((target, actor, *units)) if units[uid][0] == 0]
    foes = [uid for uid in dict.fromkeys((target, *units)) if units[uid][0] == 1]
    item = plan.get("policy") == "combat.battle_item_choice"
    gains = plan.get("item_gains") or {}
    rules = plan.get("rules", [])
    for uid in friends:
        relevant = list(applicable(uid))
        unit = units[uid][1]
        hp, max_hp = unit["hp"], unit["max_hp"]
        dots = plan.get("before", {}).get(str(uid), {}).get("dot_damage", [])
        hazard = (Copy.deaths_door if unit["deaths_door"] else Copy.low_hp if hp is not None and 0 < hp <= max_hp * .3
                  else Copy.dot if dots else None)
        if not hazard or hp is None:
            continue
        name = view(uid)
        if (any(e.get("heal_amount") or e.get("heal_percent") for e in relevant) and
                majority(uid, lambda a: a["alive"] and a["hp"] is not None and a["hp"] > hp)):
            return "rescue", name + hazard + Copy.heal_now
        if (dots and any(e.get("dot_remove") for e in relevant) and
                majority(uid, lambda a: a.get("dot_damage") is not None and len(a["dot_damage"]) < len(dots))):
            return "cleanse", name + Copy.cleanse_dot
        if ("guard" not in unit.get("tokens", []) and any(
                e.get("token_add", [None])[0] == "guard" for e in relevant)
                and majority(uid, lambda a: "guard" in a["tokens"])):
            return "protect", name + hazard + Copy.protect_now
    if item and gains.get("deaths", 0) < 0:
        return "item_gain", Copy.fewer_deaths.format(-gains["deaths"])

    for uid in foes:
        unit = units[uid][1]
        if not unit["alive"] or any(t.endswith("_corpse") for t in unit.get("type_ids", [])[-1:]):
            continue
        if uid != target and not skill.get("multi"):
            continue
        killed = majority(uid, lambda a: not a["alive"] or a.get("corpse", False))
        if killed and killed / len(samples) >= .7:
            return "finish", Copy.finish.format(chance(killed, len(samples))) + describe(uid)

    relief = {}
    for uid in friends:
        stress = units[uid][1]["stress"]
        if not any(e.get("stress_heal") for e in applicable(uid)):
            continue
        after = Counter(state[str(uid)].get("stress") for state in samples if str(uid) in state)
        if after:
            value, count = after.most_common(1)[0]
            if value is not None and value < stress and count * 2 > len(samples):
                relief[uid] = stress, value
    for uid, (before, after) in relief.items():
        if before < 3:
            continue
        if uid == target:
            return "relief", Copy.relief.format(before, after) + (Copy.group_relief if len(relief) > 1 else "")
        subject = describe(uid)
        return "relief", Copy.named_relief.format(subject, before, after) + (Copy.group_relief if len(relief) > 1 else "")

    mechanism = {"guard": Copy.guard, "guarded": Copy.guard, "block": Copy.block, "block_plus": Copy.block_plus}
    for rule, score, text in rules:
        if score > 0 and rule == "boss_break":
            return "mechanism", Copy.interrupt if text.startswith(_BREAK_PREFIX) else Copy.build_damage
        if score > 0 and rule == "boss_retract":
            return "mechanism", Copy.roots
        if score > 0 and rule == "boss_harvest_pos":
            for uid in (target, actor):
                before = units[uid][1]["rank"]
                ranks = Counter(a[str(uid)].get("rank") for a in samples if str(uid) in a)
                if before in (1, 2) and ranks:
                    after, count = ranks.most_common(1)[0]
                    if after in (3, 4) and count * 2 > len(samples):
                        return "mechanism", Copy.escape.format(describe(uid), after)
    if units[target][0] == 1:
        for effect in effects:
            token = effect.get("token_remove", [None])[0]
            if token in mechanism and token in units[target][1].get("tokens", []) and majority(
                    target, lambda a: token not in a["tokens"]):
                return "mechanism", Copy.remove.format(mechanism[token])

    movement = None
    if row["skill"].endswith("_move") or any(e.get("move_by") for e in effects):
        for uid in dict.fromkeys((actor, *friends)):
            unit = units[uid][1]
            ranks = Counter(a[str(uid)]["rank"] for a in samples if str(uid) in a)
            if not ranks:
                continue
            rank, count = ranks.most_common(1)[0]
            if not rank or rank == unit["rank"] or count * 2 <= len(samples):
                continue
            runtime = unit.get("simulation", {})
            cooldowns = {c["m_SkillCooldownId"] for c in runtime.get("m_SkillCooldowns", [])
                         if c.get("m_CooldownDurationAmountRemaining", 0) > 0}
            for skill in runtime.get("m_CombatSkills", []):
                sid = skill["m_SkillId"]
                if not skill["m_IsEquipped"] or sid in cooldowns or sid.endswith("_move"):
                    continue
                info = db.skill_info(sid)
                if info and (launch := json.loads(info).get("launch", [])) and rank in launch and unit["rank"] not in launch:
                    title = labels.skill(sid) if labels else Copy.equipped_skill
                    who = describe(uid)
                    return "formation", Copy.enable_skill.format(who, rank, title)
            if uid == actor:
                movement = Copy.change_rank.format(unit['rank'], rank)

    controls = {"stun": Copy.stun, "blind": Copy.blind, "daze": Copy.daze, "immobilize": Copy.immobilize, "combo": Copy.combo}
    for uid in foes:
        before = units[uid][1]
        relevant = list(applicable(uid))
        for effect in relevant:
            token = effect.get("token_add", [None])[0]
            count = majority(uid, lambda a: a["tokens"].get(token, 0) > before.get("tokens", []).count(token)) if token in controls else 0
            if count:
                return "control", Copy.chance.format(chance(count, len(samples))) + (Copy.recipient.format(view(uid)) if uid != target else "") + Copy.apply.format(controls[token])
        damaging = {e["dot_add"][0] for e in relevant if len(e.get("dot_add", [])) >= 4 and e["dot_add"][3] > 0}
        if damaging and added(uid, lambda a: (d[0] for d in a["dots"] if d[0] in damaging),
                               (d["id"] for d in before.get("dots", []))):
            return "dot", Copy.splash_dot.format(describe(uid)) if uid != target else Copy.add_dot

    if (effects or any(skill.get("damage", []))) and units[target][0] == 1:
        unit = units[target][1]
        hits = [a[str(target)] for a in samples if str(target) in a]
        drops = [unit["hp"] - h["hp"] for h in hits if unit["hp"] is not None and h["hp"] is not None]
        if hits and len(drops) == len(samples) and sum(drops) > 0 and majority(target, lambda h: h["hp"] < unit["hp"]):
            return "damage", Copy.damage.format(sum(drops) / len(drops))

    if movement:
        return "formation", movement

    buffs = {"crit": Copy.crit, "dodge": Copy.dodge, "dodge_plus": Copy.dodge_plus, "strength": Copy.strength, "speed": Copy.speed}
    if target == actor:
        for effect in applicable(actor):
            token = effect.get("token_add", [None])[0]
            if token in buffs and majority(actor, lambda a: a["tokens"].get(token, 0) >
                                        units[actor][1].get("tokens", []).count(token)):
                return "buff", Copy.gain.format(buffs[token])

    if item and gains.get("clean", 0) > 0:
        return "item_gain", Copy.clean_gain.format(gains["clean"] * 100)
    if item and gains.get("torch", 0) > 0:
        return "item_gain", Copy.torch_gain.format(gains["torch"])

    # Use the selected variant's rule data when a sample cannot demonstrate an
    # immediate gain. These descriptions describe intent, without promising a hit
    # or asserting that a conditional effect already happened.
    side, recipient = units[target]
    tags = set(skill.get("tags", ()))
    target_effects = groups.get("target_effects", ())
    effects_by_id = {effect["id"] for effect in effects if "id" in effect}
    can_heal = any(effect.get("heal_amount") or effect.get("heal_percent") for effect in target_effects)
    if side == 0:
        if "flg_lash_gift" in tags and "add_1_strength" in effects_by_id:
            return "buff", Copy.lash_gift
        if "hel_raucous_revelry" in tags and "add_1_winded" in effects_by_id:
            return "relief", Copy.revelry
        if "flg_endure" in tags and "stress_damage_2" in effects_by_id:
            if actor != target:
                return "relief", Copy.endure
            return "relief", Copy.endure_self
        if "flg_reclaim" in tags and any(effect.get("dot_add", ())[2:3] == ["hot"] for effect in target_effects):
            return "heal", Copy.reclaim
        if row["skill"] == "pass_heal" and effects_by_id >= {"heal_20pct", "stress_damage_2"}:
            return "heal", Copy.pass_heal
        if effects_by_id >= {"item_effect_neutralizing_powders", "neutralizing_powders_aet_e"}:
            return "buff", Copy.powders
        if effects_by_id >= {"remove_all_bleed", "remove_all_blight", "remove_all_burn"}:
            return "cleanse", Copy.medicine
    if side == 0 and can_heal and recipient["alive"]:
        who = Copy.self_target if actor == target else Copy.ally
        if "flg_redeem" in tags and "health_damage_20pct" in effects_by_id:
            return "heal", Copy.redeem.format(who)
        if "pd_battlefield_medicine" in tags and any(effect.get("dot_remove") for effect in effects):
            return "heal", Copy.first_aid.format(who) if recipient.get("dots") else Copy.heal.format(who)
        if recipient["hp"] is not None and recipient["max_hp"] is not None and recipient["hp"] < recipient["max_hp"]:
            return "heal", Copy.heal.format(who)
    if side == 1:
        if "pd_magnesium_rain" in tags and "clear_corpse" in effects_by_id:
            return "dot", Copy.burn
        if "pouch_of_lye" in tags and "clear_corpse" in effects_by_id:
            return "mechanism", Copy.clear_and_relieve
        if "hwm_highway_robbery" in tags:
            if "steal_2_positive_tokens" in effects_by_id:
                return "control", Copy.steal
            if "destroy_2_positive_token" in effects_by_id:
                return "control", Copy.remove_buff
        corpse = any(name.endswith("_corpse") for name in recipient.get("type_ids", ()))
        if not corpse and any(effect.get("dot_add", ())[2:3] == ["blight"]
                              for effect in target_effects):
            if "flg_punish" in tags and "health_damage_10pct" in effects_by_id:
                return "dot", Copy.punish
            return "dot", Copy.blight
        if any(skill.get("damage", ())):
            if corpse:
                return "damage", Copy.corpse
            if row["skill"] in ("hel_wicked_hack", "hel_wicked_hack_u") and "combo" in recipient.get("tokens", ()):
                return "damage", Copy.combo_damage
            return "damage", Copy.direct_damage
    if row["action"] == "pass" or row["skill"].endswith("_move") or item:
        return "unclear", Copy.fallback
    return "unclear", Copy.fallback


def forecast(plan, forced):
    if forced:
        return None
    row = plan.get("rollouts")
    if not isinstance(row, dict):
        return None

    def rate(value):
        return type(value) in (int, float) and 0 <= value <= 1 and isfinite(value)

    n, win = row.get("n"), row.get("win")
    if type(n) not in (int, float) or not 1 <= n <= 100000 or n != int(n) or not rate(win):
        return None
    result = dict(samples=int(n), win=win)
    if rate(row.get("clean")) and row["clean"] <= win:
        result["clean"] = row["clean"]
    if rate(row.get("any_death")):
        result["anyDeath"] = row["any_death"]
    rounds = row.get("rounds")
    if type(rounds) in (int, float) and 0 <= rounds <= 400:
        result["rounds"] = rounds
    return result


def chance(successes, total):
    return min(99 if successes < total else 100, round(100 * successes / total))

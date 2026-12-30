"""Render the formal policy decision and its available simulation evidence."""
import json
from functools import lru_cache
from pathlib import Path
from time import perf_counter

from decision_entry import resolve, VERIFIED_CHAPTERS
from observation import validate
from phase_guard import checked_frame
from reasons import attrition_explanation, explanation_for, forecast


def descriptor(sim, frame, choices, command, stage, plan=None, labels=None):
    if not command or command["expected_turn"] != frame["turn_key"] or command["actor"] != frame["active_actor"]:
        return None
    action, target = command["skill"], command["target"]
    row = choices.get((action, target))
    if not row:
        return None
    data = sim.db.skill_info(action) if not row["forced"] and action == row["skill"] and action != "pass" else None
    skill = json.loads(data) if data else None
    is_item = action.startswith("item:") or bool(plan and (plan.get("mode") == "item" or plan.get("item")))
    markable = not is_item and skill and not (skill["multi"] or skill["move"] or not skill["selectable"])
    units = {unit["id"]: (team["team"], unit) for team in frame["teams"] for unit in team["actors"]}
    team, recipient = units[target]
    rank = recipient.get("rank")
    targets = [target]
    area = bool(skill and skill["multi"])
    if area:
        # Probe lists describe the visible legal targets, not a random target draw.
        # Only an uncapped group with multiple explicit native targets can be pinned.
        rules = getattr(sim, "rules_root", None)
        explicit = next((entry["targets"] for entry in frame["legal_actions"]
                         if entry["action"] == action and target in entry["targets"]), ())
        targets = list(explicit) if rules and len(explicit) > 1 and action not in capped_group_skills(rules) else []
    target_ranks = sorted({units[uid][1]["rank"] for uid in targets if units[uid][1].get("rank")})
    if area:
        kind = ("enemies" if team == 1 else "area_allies") if len(targets) > 1 else "area"
    elif action == "pass":
        kind = "pass"
    elif action.endswith("_move"):
        kind = "move"
    elif is_item:
        kind = "item"
    elif target == command["actor"]:
        kind = "self"
    else:
        kind = "enemy" if team == 1 else "ally"
    if not markable and stage == "initial" and (plan or {}).get("mode") != "lock_preview":
        return None
    result = dict(type="advice", rev=1 if stage == "initial" else 2, stage=stage,
                  actor=command["actor"], target=target, skill=row["skill"], reason="policy" if stage == "initial" else "initial")
    result.update(targetKind=kind, targetIds=targets,
                  targetRanks=target_ranks if area else [rank] if rank else [],
                  boss=boss_battle(frame, plan or {}))
    if plan and (lock_battle(plan) or plan.get("mode") == "lock_preview"):
        result["lockDecision"] = True
    if not markable:
        result["action"] = action
        if is_item:
            result["item"] = True
    estimate = forecast(plan, row["forced"]) if stage == "final" or (plan or {}).get("mode") == "lock_preview" else None
    if estimate is not None:
        if result["boss"]:
            estimate = {key: estimate[key] for key in ("samples", "win", "anyDeath") if key in estimate}
        else:
            for key in ("hp", "stress"):
                value = plan["rollouts"].get(key)
                if type(value) in (int, float) and 0 <= value <= 1:
                    estimate[key] = value
        result["forecast"] = estimate
    if stage == "final":
        elapsed = plan.get("elapsed_ms")
        if type(elapsed) in (int, float) and 0 <= elapsed <= 300_000:
            result["elapsedMs"] = int(elapsed)
        alternate = runner_up(sim, frame, choices, command, plan, labels)
        if alternate is not None:
            result["alternate"] = alternate
        attrition = None if row["forced"] else attrition_explanation(plan)
        if attrition:
            summary, detail = attrition
            result.update(reason="policy", explanation=summary)
            if detail:
                result["explanationDetail"] = detail
        else:
            result["reason"], result["explanation"] = explanation_for(
                sim.db, frame, row, target, plan, estimate, labels)
        if plan.get("item_reason"):
            result["explanation"] = ("用道具胜率更高"
                                     if lock_battle(plan) else "这一手用道具更好")
        elif result["reason"] == "unclear" and not row["forced"] and not plan.get("attrition"):
            strategy = ("按胜率选出" if plan.get("boss_tactic") or boss_battle(frame, plan)
                        else "综合胜率、血量和压力选出")
            result["explanation"] = strategy if estimate else "按当前局面选出"
    verified = {("hellion", "hel_ravager"), ("highwayman", "hwy_yellowhand"),
                ("jester", "wanderer"), ("plague_doctor", "wanderer")}
    party = [unit for side in frame["teams"] if side["team"] == 0 for unit in side["actors"]]
    actual = {(unit["type_ids"][0], unit["path"]) for unit in party if unit["type_ids"]}
    native_chapter = frame.get("simulation", {}).get("context", {}).get("ctx", {}).get("boss")
    if native_chapter:
        result["nativeChapter"] = native_chapter
    result.update(partyVerified=len(party) == 4 and actual == verified and native_chapter in VERIFIED_CHAPTERS,
                  partialMemory=bool(frame.get("advisor_memory_incomplete")),
                  inventoryFallback=bool(plan and plan.get("advisor_reservation_fallback")))
    if plan and plan.get("advisor_partial_actions"):
        result["partialActions"] = True
    if result.get("explanation"):
        result["explanation"] = result["explanation"][:180]
    if labels:
        units = {unit["id"]: unit for team in frame["teams"] for unit in team["actors"]}
        result.update(actorName=labels.actor(units[command["actor"]]), targetName=(labels.enemy(units[target]) if team == 1 and hasattr(labels, "enemy") else labels.actor(units[target])),
                      skillName=labels.skill(row["skill"], is_item))
    return result


@lru_cache(maxsize=1)
def capped_group_skills(root):
    """Read multi-hit caps from the same local exports used by the simulator."""
    from dd2trainer.combat_data import _elements

    marker = b"m_MultiHitTargetLimit,"
    capped = set()
    for path in Path(root).rglob("*.csv"):
        if marker not in path.read_bytes():
            continue
        for name, kind, fields in _elements(path):
            if kind == "ActorDataSkill" and any(float(limit) > 0 for row in fields.get("m_MultiHitTargetLimit", ()) for limit in row):
                capped.add(name)
    return capped


def runner_up(sim, frame, choices, preferred, plan, labels):
    alternative = plan.get("advisor_runner_up")
    if not alternative or labels is None:
        return None
    command = alternative["arguments"]
    if (command["skill"], command["target"]) == (preferred["skill"], preferred["target"]):
        return None
    view = descriptor(sim, frame, choices, command, "final", {}, labels)
    if view is None:
        return None
    kind = view["targetKind"]
    if kind == "pass":
        skill, target = "\u8df3\u8fc7\u8fd9\u4e00\u624b", ""
    elif kind == "move":
        skill = "\u6362\u4f4d"
        target = f"{view['targetRanks'][0]} 号位" if view["targetRanks"] else ""
    else:
        skill = ("\u7528 " if view.get("item") else "") + view["skillName"]
        target = view["targetName"].split("\uff08")[0]
        if kind == "self" or command["target"] == command["actor"]:
            target = "\u81ea\u5df1"
        elif kind == "enemies":
            target = "\u3001".join(map(str, view["targetRanks"])) + " \u53f7"
        elif kind == "area":
            team = next((side["team"] for side in frame["teams"]
                         if any(unit["id"] == command["target"] for unit in side["actors"])), None)
            target = "范围内队友" if team == 0 else "范围内敌人" if team == 1 else "范围内目标"
        elif kind == "area_allies":
            target = "\u591a\u540d\u961f\u53cb"
        elif kind == "enemy" and view["targetRanks"]:
            target = f"{view['targetRanks'][0]} \u53f7 {target}"
    return {"skillName": skill, "targetName": target, "win": alternative["win"]}


def lock_battle(plan):
    return (plan.get("configuration") or "").startswith("mountain_boss_brain")


def boss_battle(frame, plan):
    config = plan.get("configuration", "") or ""
    enemies = {kind for side in frame["teams"] if side["team"] == 1
               for unit in side["actors"] for kind in unit["type_ids"]}
    return config.startswith("mountain") or bool(enemies & {
        "plague_eater_harvest_table", "lost_battalion_boss_dreaming_general",
        "coastal_boss_leviathan", "fanatic_librarian", "fanatic_librarian_ignited",
    })


def stages(sim, frame, map_actions, labels=None, early=None, evidence=None):
    choices = validate(frame)
    frame, blocked = checked_frame(sim, frame)
    if blocked:
        yield {"type": "blocked", "reason": blocked}
        return
    started = perf_counter()
    preview_shown = False

    def on_pick(plan):
        nonlocal preview_shown
        if early and not preview_shown:
            row = descriptor(sim, frame, choices, plan.get("arguments"), "initial", plan, labels)
            if row:
                preview_shown = True
                early(row)

    plan = resolve(sim, frame, choices, map_actions, confirmed_memory=frame.get("advisor_memory"),
                   on_pick=on_pick if early else None, on_preview=on_pick if early else None)
    if plan is None:
        yield {"type": "blocked", "reason": "unmapped"}
        return
    plan.setdefault("elapsed_ms", (perf_counter() - started) * 1000)
    if evidence is not None:
        evidence(plan)
    yield (descriptor(sim, frame, choices, plan.get("arguments"), "final", plan, labels) or
           {"type": "blocked", "reason": "unsupported_action"})

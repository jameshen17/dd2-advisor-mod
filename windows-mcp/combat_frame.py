"""Shared projection of pinned probe packets into formal combat frames."""
import math
from time import time


def turn_key(snapshot: dict) -> str:
    return f'{snapshot["stream"]}:{snapshot["battle"]}:{snapshot["seq"]}'



def current_hp(actor):
    if "current_hp" in actor:
        return actor["current_hp"]
    hp = actor.get("m_Hp")
    if type(hp) is not float or not math.isfinite(hp):
        return hp
    # The game picks the nearest integer and chooses the ceiling on ties.
    lower = math.floor(hp)
    return lower + (hp - lower >= 0.5)


def describe_actor(actor_id, actors, risk):
    actor = actors.get(f"ActorGUID{actor_id}", {})
    rank = actor.get("front_rank")
    return {
        "id": actor_id,
        "type_ids": actor.get("m_ActorDataIds"),
        "path": actor.get("actor_path"),
        "rank": rank + 1 if type(rank) is int and rank >= 0 else None,
        "size": actor.get("size"),
        "hp": current_hp(actor),
        "max_hp": actor.get("max_hp"),
        "stress": actor.get("m_Stress"),
        "alive": actor.get("m_IsLiving"),
        "deaths_door": risk.get(actor_id, {}).get("deaths_door"),
        "tokens": [
            token.get("m_Definition") for token in actor.get("TokenContainer", [])
            if not token.get("m_IsHidden")
        ],
        "dots": [
            {"id": dot.get("m_Definition"), "duration": dot.get("m_DurationAmountRemaining")}
            for dot in actor.get("DotContainer", [])
        ],
        "simulation": {key: actor[key] for key in (
            "m_CombatSkills", "m_SkillCooldowns", "m_SkillUseHistory", "m_RoundCount",
            "TokenContainer", "DotContainer", "BuffContainer", "QuirkContainer",
            "trinket_inventory", "combat_inventory", "boss_modifier",
        ) if key in actor},
    }


def project_combat(snapshot, read_context, clock=time):
    if snapshot["kind"] != "state":
        return {"status": snapshot["kind"], "game_version": snapshot.get("game_version"),
                "last_action": snapshot.get("last_action"), "turn_key": turn_key(snapshot),
                "battle": snapshot.get("battle")}

    combat = snapshot.get("combat", {})
    actors = snapshot.get("actors", {})
    context = dict(snapshot.get("context") or {})
    missing_context = any(not isinstance(context.get(key), list) for key in ("equipped_stagecoach_items", "items"))
    missing_age = any(str(actor.get("m_ActorDataIds", [""])[-1]).endswith("_corpse")
                      and actor.get("front_rank", -1) >= 0 and "m_RoundCount" not in actor
                      for actor in actors.values() if actor.get("m_ActorDataIds"))
    if missing_context or missing_age:
        extension = read_context(snapshot)
        if extension.get("status") == "turn_changed":
            return {"status": "no_live_snapshot", "message": "Combat turn changed during the read-only context check."}
        for key, shape in (("equipped_stagecoach_items", list), ("items", list), ("currency", dict),
                           ("stagecoach_slots", dict)):
            if not isinstance(context.get(key), shape) and isinstance(extension.get(key), shape):
                context[key] = extension[key]
        ages = extension.get("round_counts", {})
        actors = {key: (dict(actor, m_RoundCount=ages[key]) if key in ages and "m_RoundCount" not in actor else actor)
                  for key, actor in actors.items()}
    risk = {hero["actor"]: hero for hero in snapshot.get("coach_risk", {}).get("heroes", [])}
    return {
        "status": "in_combat",
        "game_version": snapshot.get("game_version"),
        "round": snapshot.get("round"),
        "turn_index": snapshot.get("turn"),
        "active_actor": snapshot.get("actor"),
        "battle": snapshot.get("battle"),
        "turn_key": turn_key(snapshot),
        "last_action": snapshot.get("last_action"),
        "battle_sequence": snapshot["seq"],
        "heartbeat_age_ms": max(0, int(clock() * 1000) - snapshot.get(
            "heartbeat_at_ms", snapshot["captured_at_ms"])),
        "teams": [
            {"team": team.get("m_TeamIndex"),
             "actors": [describe_actor(actor_id, actors, risk) for actor_id in team.get("actors", [])]}
            for team in combat.get("teams", {}).get("teams", [])
        ],
        "turn_order": combat.get("turn_order", {}).get("m_TurnOrder", []),
        "legal_actions": snapshot.get("legal", []),
        "selected_skill": snapshot.get("selected_skill"),
        "simulation": {
            **({"death_phases": snapshot["death_phases"]} if snapshot.get("death_phases") else {}),
            "context": {key: context[key] for key in (
                            "ctx", "torch", "torch_group", "equipped_stagecoach_items", "items", "currency",
                            "stagecoach_slots")
                        if key in context},
            "modifier": combat.get("m_BattleModifier"),
            "scenario": {key: snapshot["scenario"][key] for key in (
                "m_BattleConfigurations", "m_CurrentBattleConfigurationIndex",
                "m_AdditionalBattleConfiguration",
            ) if key in (snapshot.get("scenario") or {})},
        },
    }

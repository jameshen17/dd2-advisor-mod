"""Check that the observed turn has the fields needed for combat advice."""

import math


def integer(value):
    return type(value) is int


def number(value):
    return type(value) in (int, float) and math.isfinite(value)


def text(value):
    return isinstance(value, str) and bool(value)


def nullable(check):
    return lambda value: value is None or check(value)


def inventory(value):
    if isinstance(value, dict):
        value = value.get("m_items")
    return isinstance(value, list) and all(item is None or (
        isinstance(item, dict) and text(item.get("def")) and integer(item.get("qty"))
        and item["qty"] > 0) for item in value)


def quantities(value):
    return isinstance(value, list) and all(isinstance(row, list) and len(row) == 2
                                          and text(row[0]) and integer(row[1]) and row[1] > 0 for row in value)


ACTOR = {
    "id": integer, "type_ids": [text], "path": nullable(text), "rank": nullable(integer),
    "size": integer, "hp": number, "max_hp": number, "stress": number, "alive": bool,
    "deaths_door": nullable(lambda value: type(value) is bool), "tokens": [text],
    "dots": [{"id": text, "duration": integer}],
    "simulation": {
        "m_CombatSkills": [{"m_SkillId": text, "m_IsEquipped": bool,
                           "m_SkillModifier": nullable(lambda value: isinstance(value, dict))}],
        "m_SkillCooldowns": [{"m_SkillCooldownId": text, "m_CooldownDurationType": text,
                             "m_CooldownDurationAmountRemaining": integer}],
        "m_SkillUseHistory": [text],
        "TokenContainer": [{"m_Definition": text, "m_DurationAmountRemaining": integer,
                            "m_SourceActorGuid": integer}],
        "DotContainer": [{"m_Definition": text, "m_DurationAmountRemaining": integer,
                          "m_EffectValueChange": number, "m_EffectValueMultiplier": number}],
        "BuffContainer": [{"m_Definition": text, "m_DurationAmountRemaining": integer}],
        "QuirkContainer": [{"m_Definition": text}], "boss_modifier": nullable(text),
        "combat_inventory": inventory, "trinket_inventory": inventory,
    },
}

COMBAT_FRAME = {
    "status": lambda value: value == "in_combat",
    "game_version": text, "battle": text, "turn_key": text, "battle_sequence": integer,
    "active_actor": integer, "round": integer, "turn_index": integer, "last_action": nullable(
        lambda value: isinstance(value, dict) and integer(value.get("turn_seq"))
        and integer(value.get("actor")) and text(value.get("skill")) and integer(value.get("target"))),
    "teams": [{"team": integer, "actors": [ACTOR]}],
    "turn_order": [{"m_ActorGuid": integer, "m_TurnType": text}],
    "legal_actions": [{"action": text, "skill": text, "targets": [integer], "forced": bool}],
    "simulation": {
        "modifier": nullable(text),
        "context": {
            "torch": number, "torch_group": text, "equipped_stagecoach_items": [text], "items": quantities,
            "ctx": {"biome": text, "typical": integer, "boss": text, "node": text,
                    "doom_reset_count": nullable(integer)},
        },
        "scenario": {"m_BattleConfigurations": [text], "m_CurrentBattleConfigurationIndex": integer,
                     "m_AdditionalBattleConfiguration": nullable(text)},
    },
}


def _issues(value, schema, path):
    if isinstance(schema, dict):
        if not isinstance(value, dict):
            yield f"{path} (invalid)"
            return
        for name, child in schema.items():
            key = f"{path}.{name}" if path else name
            if name not in value:
                yield f"{key} (missing)"
            else:
                yield from _issues(value[name], child, key)
    elif isinstance(schema, list):
        if not isinstance(value, list):
            yield f"{path} (invalid)"
            return
        for index, item in enumerate(value):
            yield from _issues(item, schema[0], f"{path}[{index}]")
    elif (schema is bool and type(value) is not bool) or (schema is not bool and not schema(value)):
        yield f"{path} (invalid)"


def combat_field_issues(frame):
    """Return every missing or malformed required path, with array indices."""
    issues = list(_issues(frame, COMBAT_FRAME, ""))
    teams = frame.get("teams") if isinstance(frame, dict) else None
    for i, team in enumerate(teams if isinstance(teams, list) else []):
        actors = team.get("actors") if isinstance(team, dict) else None
        for j, actor in enumerate(actors if isinstance(actors, list) else []):
            if not isinstance(actor, dict):
                continue
            raw, names = actor.get("simulation"), actor.get("type_ids")
            if (isinstance(raw, dict) and isinstance(names, list) and actor.get("rank") is not None
                    and any(isinstance(name, str) and name.endswith("_corpse") for name in names)
                    and not integer(raw.get("m_RoundCount"))):
                issues.append(f"teams[{i}].actors[{j}].simulation.m_RoundCount (corpse age unavailable)")
            skills = raw.get("m_CombatSkills") if isinstance(raw, dict) else None
            for k, skill in enumerate(skills if isinstance(skills, list) else []):
                modifier = skill.get("m_SkillModifier") if isinstance(skill, dict) else None
                if not isinstance(modifier, dict):
                    continue
                path = f"teams[{i}].actors[{j}].simulation.m_CombatSkills[{k}].m_SkillModifier"
                yield_fields = {"m_SourceType": text}
                if modifier.get("m_SourceType") == "relationship":
                    yield_fields.update(m_SourceActorGuid=integer, m_SkillModifierDefinition=text)
                issues.extend(_issues(modifier, yield_fields, path))
    return issues

CONFESSION_IDS = frozenset(("brain", "lungs", "eyes", "arms", "body"))


def combat_context_issues(frame, chapter=None):
    """Check explicit identities without requiring the initial enemy lineup to survive."""
    from dd2trainer.eyes import BODY, CONFIGS, STAGES
    from dd2trainer.lair_policy import BOOK, GENERAL, LEVI, TABLE

    simulation = frame["simulation"]
    context, scenario = simulation["context"], simulation["scenario"]
    ctx = context["ctx"]
    boss = ctx["boss"]
    group = context["torch_group"]
    issues = []
    if boss not in CONFESSION_IDS and boss != "brain_extended":
        issues.append(f"simulation.context.ctx.boss={boss!r}: unsupported confession")
    if chapter is not None and boss != chapter:
        issues.append(f"simulation.context.ctx.boss={boss!r}, world.boss={chapter!r}")
    if group != boss and not (boss == "brain_extended" and group == "brain"):
        issues.append(f"simulation.context.torch_group={group!r}, ctx.boss={boss!r}")
    configs, index = scenario["m_BattleConfigurations"], scenario["m_CurrentBattleConfigurationIndex"]
    if type(index) is not int or not 0 <= index < len(configs):
        return issues
    config = configs[index]
    if config.startswith("mountain_boss_"):
        configured_chapter = config.removeprefix("mountain_boss_").partition("_")[0]
        if configured_chapter in CONFESSION_IDS and configured_chapter != str(boss).removesuffix("_extended"):
            issues.append(f"simulation.scenario current configuration={config!r}, ctx.boss={boss!r}")
    enemies = {kind for team in frame["teams"] if team["team"] == 1
               for actor in team["actors"] if actor["alive"] for kind in actor["type_ids"]}
    eye_enemy = bool(enemies.intersection({BODY, *STAGES}))
    anchors = {TABLE: "farm_dungeon_3", GENERAL: "forest_dungeon_3",
               LEVI: "coast_dungeon_3", BOOK: "city_dungeon_3", BOOK + "_ignited": "city_dungeon_3"}
    incompatible = sorted(enemy for enemy, prefix in anchors.items()
                          if enemy in enemies and not config.startswith(prefix))
    locks = {e for e in enemies if e.startswith("boss_brain_lock_")}
    if (locks and not config.startswith("mountain_boss_brain")
            or config.startswith("mountain_boss_brain") and enemies and not locks):
        issues.append(f"simulation.scenario inconsistent lock encounter: {config!r}, {sorted(enemies)}")
    if config in CONFIGS:
        if boss != "eyes" or (enemies and not eye_enemy) or (
                config == "mountain_boss_eyes_phase_2" and BODY not in enemies and eye_enemy):
            issues.append(f"simulation.scenario current configuration={config!r}, ctx.boss={boss!r}, enemies={sorted(enemies)}")
    elif eye_enemy:
        incompatible.extend(sorted(enemies.intersection({BODY, *STAGES})))
    if incompatible:
        issues.append(f"simulation.scenario current configuration={config!r}, incompatible enemies={incompatible}")
    region, _, _ = config.partition("_dungeon_")
    if "_dungeon_" in config and region in {"farm", "forest", "coast", "city"} and ctx["biome"].lower() != region:
        issues.append(f"simulation.context.ctx.biome={ctx['biome']!r}, current configuration={config!r}")
    return issues

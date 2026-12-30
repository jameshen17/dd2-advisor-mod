"""Build a simulator snapshot from an MCP combat frame and plan one legal action."""

from collections import Counter
import hashlib
import json
import math
import os
from pathlib import Path
import sys
from time import perf_counter

from combat_preflight import combat_field_issues


BASELINE_WEIGHTS = [3, -4, 6, -5, -2.5, -1, .3, -.3, -.3, .3, .05, -.05, 1,
           50, -50, 0, -.02, .02]
COMBAT_RULES_REVISION = 3
LIVE_WEIGHTS_SHA256 = "b24c66539319fe6f13a47bedb0e6d7ae8a813d84f5528074f211337a4e757cdc"
EYES_CONFIGS = {"mountain_boss_eyes", "mountain_boss_eyes_phase_2"}
TANGLE = "taproot_tangle_c"
TOOL = "play_combat_skill"
LIVE_PROFILES = ("simplified", "trained", "combo")
DEFAULT_LIVE_PROFILE = "combo"


class NeedReview(RuntimeError):
    pass


class PendingBossPhase(NeedReview):
    pass


def battle_key(frame):
    return frame["turn_key"].rsplit(":", 1)[0]


def expected_receipt(command, actual_skill=None):
    return {"turn_seq": int(command["expected_turn"].rsplit(":", 1)[1]),
            "actor": command["actor"], "skill": actual_skill or command["skill"],
            "target": 0 if command["skill"] == "pass" else command["target"]}


def combat_rows(frame):
    return [unit for team in frame["teams"] for unit in team["actors"]]


def inventory_rows(raw, key):
    rows = raw.get(key)
    if isinstance(rows, dict):
        rows = rows.get("m_items")
    if not isinstance(rows, list):
        raise NeedReview(f"Missing or invalid {key}")
    return rows


def hero_condition_facts(raw, path, db, rules_root, *, buffs=None, coach_items=None):
    """Build the condition facts and external buff layers shared by live and fresh combat."""
    from dd2trainer.combat_data import actor_path_id, hero_ext_facts

    ext = hero_ext_facts({**raw, "actor_path": path}, rules_root, coach_items=coach_items)
    if buffs is None:
        return ext
    loaded = {buff if isinstance(buff, str) else buff[0] for buff in buffs}
    sources = [ident for kind, ident in ext if kind == "quirk"]
    if path_id := actor_path_id(path):
        sources.append(path_id)
    items = raw.get("trinket_inventory")
    if isinstance(items, dict):
        items = items.get("m_items")
    sources.extend(item["def"] for item in (items or []) if item is not None)
    sources.extend(coach_items or ())
    for ident in sources:
        for buff in db.external_buffs(ident):
            if buff not in loaded:
                buffs.append([buff, 0])
                loaded.add(buff)
    return ext


def equipped_combat_items(rows):
    return [(item["def"], item["qty"]) for item in rows if item is not None]


def equipped_combat_skills(raw):
    return [row["m_SkillId"] for row in raw["m_CombatSkills"]
            if row.get("m_IsEquipped") or row.get("m_IsAlwaysEquipped")]


def eyes_first_phase(frame):
    enemies = [actor for team in frame["teams"] if team["team"] == 1 for actor in team["actors"]]
    names = [actor["type_ids"][-1] for actor in enemies if actor["type_ids"]]
    return "boss_eyes" not in names and any(name.startswith("boss_eyes_stalk_") for name in names)


def eyes_phase_handoff(frame, previous, receipt):
    """Accept a key change only for the matching in-stream receipt and configured eye body."""
    if frame.get("status") != "in_combat" or frame.get("last_action") != receipt:
        return False
    if not frame.get("turn_key") or battle_key(frame).rsplit(":", 1)[0] != previous.rsplit(":", 1)[0]:
        return False
    scenario = frame.get("simulation", {}).get("scenario", {})
    configs = scenario.get("m_BattleConfigurations", [])
    index = scenario.get("m_CurrentBattleConfigurationIndex")
    return type(index) is int and 0 <= index < len(configs) and configs[index] in EYES_CONFIGS and any(
        unit.get("alive") and "boss_eyes" in unit.get("type_ids", [])
        for team in frame["teams"] if team["team"] == 1 for unit in team["actors"])


def observed_unit(actor, healthless=False):
    raw = actor.get("simulation", {})
    tokens = ([token["m_Definition"] for token in raw["TokenContainer"]]
              if "TokenContainer" in raw else actor["tokens"])
    return {
        "hp": None if healthless else actor["hp"],
        "max_hp": None if healthless else actor.get("max_hp"),
        "stress": actor["stress"],
        "rank": actor["rank"],
        "alive": actor["alive"],
        "deaths_door": actor["deaths_door"],
        "tokens": dict(Counter(tokens)),
        "dots": sorted([dot["id"], dot["duration"]] for dot in actor["dots"]),
    }


class Simulator:
    def __init__(self, root, samples=16, threads=2, profile=DEFAULT_LIVE_PROFILE):
        root = Path(root).resolve()
        sys.path.insert(0, str(root / "python"))
        from dd2trainer import Battle, load_db, NUM_FEATURES
        from dd2trainer.bossplan import derive

        if len(BASELINE_WEIGHTS) != NUM_FEATURES:
            raise NeedReview("Simulator feature count does not match the planner")
        if not os.environ.get("DD2_DATA_DIR"):
            raise NeedReview("状态资料不完整，未指定游戏规则目录")
        rules = Path(os.environ["DD2_DATA_DIR"])
        if not rules.is_dir():
            raise NeedReview("状态资料不完整，找不到游戏规则目录")
        weights_file = root / "python/dd2trainer/data/live_weights.json"
        data = weights_file.read_bytes()
        weight_data = json.loads(data)
        self.weights = weight_data["weights"]
        self.weights_source = weight_data["source"]
        if len(self.weights) != NUM_FEATURES or not all(
                type(w) in (int, float) and math.isfinite(w) for w in self.weights):
            raise NeedReview("Invalid live combat weights")
        self.weights_sha256 = hashlib.sha256(data).hexdigest()
        self.db = load_db(str(rules))
        self.rules_root = str(rules)
        self.battle = Battle
        self.derive = derive
        self.samples = samples
        self.threads = threads
        if profile not in LIVE_PROFILES:
            raise ValueError(f"Unknown live combat profile: {profile}")
        self.profile = profile

    def verify_live_runtime(self):
        from dd2trainer import _sim
        from dd2trainer.bossplan import enabled

        if getattr(_sim, "COMBAT_RULES_REVISION", None) != COMBAT_RULES_REVISION:
            raise NeedReview("The simulator combat rules do not match the selected policy")
        if not getattr(_sim, "PLAYER_BUILD", False):
            raise NeedReview("Unsupported simulator build")
        if not hasattr(self.db, "validate_combat_rules"):
            raise NeedReview("状态资料不完整，模拟器缺少规则检查接口")
        self.db.validate_combat_rules()
        if self.weights_sha256 != LIVE_WEIGHTS_SHA256:
            raise NeedReview(f"python/dd2trainer/data/live_weights.json SHA-256: "
                             f"expected {LIVE_WEIGHTS_SHA256}, got {self.weights_sha256}")
        if not enabled():
            raise NeedReview("DD2_BOSS: live combat requires the configured boss tactics")
        bindings = ("set_phase_tactics", "rollout_prefixes", "set_actor_items", "probe_eyes")
        if missing := [name for name in bindings if not hasattr(self.battle, name)]:
            raise NeedReview(f"dd2trainer._sim Battle bindings missing: {missing}")
        if not hasattr(self, "extension_sha256"):
            self.extension_sha256 = hashlib.sha256(Path(_sim.__file__).read_bytes()).hexdigest()

    def check_live_inputs(self, frame, *, require_export_schema=True, chapter=None):
        self.verify_live_runtime()
        issues = combat_field_issues(frame) if require_export_schema else []
        if issues:
            raise NeedReview(", ".join(issues))
        from combat_preflight import combat_context_issues

        issues.extend(combat_context_issues(frame, chapter))
        scenario = frame["simulation"]["scenario"]
        base = "simulation.scenario"
        configs = scenario["m_BattleConfigurations"]
        index = scenario["m_CurrentBattleConfigurationIndex"]
        if type(index) is not int or not 0 <= index < len(configs):
            issues.append(f"{base}.m_CurrentBattleConfigurationIndex: {index!r}")
        for i, config in enumerate(configs):
            if config not in EYES_CONFIGS and not self.db.has_battle_config(config):
                issues.append(f"{base}.m_BattleConfigurations[{i}]: unknown config {config!r}")
        wave = scenario["m_AdditionalBattleConfiguration"]
        if wave and wave not in EYES_CONFIGS and not self.db.has_battle_config(wave):
            issues.append(f"{base}.m_AdditionalBattleConfiguration: unknown config {wave!r}")
        actors = {actor["id"]: actor for actor in combat_rows(frame)}
        for i, team in enumerate(frame["teams"]):
            for j, actor in enumerate(team["actors"]):
                if actor["rank"] is None:
                    continue
                if team["team"] == 0 and actor["alive"]:
                    rows = inventory_rows(actor["simulation"], "combat_inventory")
                    for k, item in enumerate(rows):
                        if item is not None and (item["qty"] > 255 or not self.db.combat_item_skill(item["def"])):
                            issues.append(f"teams[{i}].actors[{j}].simulation.combat_inventory[{k}]:"
                                          f" invalid equipped stack {item!r}")
                for k, token in enumerate(actor["simulation"]["TokenContainer"]):
                    source = token["m_SourceActorGuid"]
                    if source in actors:
                        continue
                    info = json.loads(self.db.token_info(token["m_Definition"]) or "{}")
                    if "guard" in info.get("consume", ()) or info.get("requires_source"):
                        issues.append(f"teams[{i}].actors[{j}].simulation.TokenContainer[{k}].m_SourceActorGuid:"
                                      f" unresolved {source!r} for {token['m_Definition']!r}")
        for i, row in enumerate(frame["legal_actions"]):
            for j, target in enumerate(row["targets"]):
                if target not in actors:
                    issues.append(f"legal_actions[{i}].targets[{j}]: unknown actor {target}")
        if issues:
            raise NeedReview(", ".join(issues))

    def prepare(self, frame, *, legacy_skills=None, public_only=False):
        if frame["status"] != "in_combat":
            raise NeedReview("No playable combat frame")
        if public_only:
            legacy_skills = {frame["active_actor"]: {
                row["skill"] for row in frame["legal_actions"]
                if not row["forced"] and row["action"] == row["skill"]
            }}
        legacy = legacy_skills is not None
        evidence = set()
        issues = set()
        approximations = set()
        if legacy:
            approximations.update((
                "historical legal skills union or class defaults",
                "visible tokens only; duration and source unavailable",
                "base DoT magnitude; buffs, cooldowns, use counts and context unavailable",
            ))
        sides = {"heroes": [], "enemies": []}
        positions, instances, healthless = {}, [], set()
        snapshot = {"round": frame["round"], "queue": [], "end_round_turns": []}
        if not legacy:
            for key in ("simulation", "turn_order", "turn_index", "legal_actions"):
                if key not in frame:
                    issues.add(f"combat frame missing {key}")
            if issues:
                raise NeedReview("; ".join(sorted(issues)))
        if sorted(team["team"] for team in frame["teams"]) != [0, 1]:
            raise NeedReview("Expected two combat teams")
        for team in sorted(frame["teams"], key=lambda row: row["team"]):
            side = "heroes" if team["team"] == 0 else "enemies"
            if any(a["alive"] and a["rank"] is None for a in team["actors"]):
                issues.add("living actor outside the reported formation")
            actors = sorted((a for a in team["actors"] if a["rank"] is not None),
                            key=lambda a: a["rank"])
            for actor in actors:
                uid = actor["id"]
                classes = actor["type_ids"] or []
                if uid in positions or not classes:
                    raise NeedReview(f"Invalid actor identity: {uid}")
                # Transformed classes (including corpses) are appended to the class history.
                class_id = classes[-1]
                if not actor["alive"] and not class_id.endswith("_corpse"):
                    continue
                info = self.db.actor_info(class_id)
                if info is None:
                    issues.add(f"unknown actor {class_id}")
                elif json.loads(info)["healthless"]:
                    healthless.add(uid)
                positions[uid] = [side, len(sides[side])]
                instances.append(uid)
                sides[side].append((actor, class_id))

        active = frame["active_actor"]
        if active not in positions or positions[active][0] != "heroes":
            raise NeedReview("Current hero has no simulator position")
        snapshot["current"] = positions[active]
        if not legacy:
            snapshot["allow_pass"] = any(row["action"] == "pass" and not row["forced"]
                                         and active in row["targets"] for row in frame["legal_actions"])
        slots = frame["turn_order"]
        turn = frame["turn_index"]
        if not (0 <= turn < len(slots) and slots[turn]["m_ActorGuid"] == active
                and slots[turn]["m_TurnType"] != "end_round"):
            raise NeedReview("Current hero does not match the indexed initiative slot")
        if public_only:
            approximations.add("remaining ordinary initiative sampled by the simulator")
        else:
            snapshot["current_extra"] = slots[turn]["m_TurnType"] in ("extra", "dynamic")
            snapshot["turn_no"] = turn + 1
            snapshot["round_first"] = positions.get(slots[0]["m_ActorGuid"])
        for slot in slots[turn + 1:]:
            if public_only and slot["m_TurnType"] not in ("roll", "end_round"):
                continue
            pos = positions.get(slot["m_ActorGuid"])
            kind = slot["m_TurnType"]
            if pos is None:
                if not any(a["id"] == slot["m_ActorGuid"] and not a["alive"]
                           for a in combat_rows(frame)):
                    issues.add(f"unresolved initiative actor {slot['m_ActorGuid']}")
            elif kind in ("roll", "extra", "dynamic", "end_round"):
                if kind in ("extra", "dynamic"):
                    snapshot.setdefault("dynamic_slots", []).append(len(snapshot["queue"]))
                bucket = "end_round_turns" if kind == "end_round" else "queue"
                snapshot[bucket].append(pos)
            else:
                issues.add(f"unsupported initiative slot {kind}")

        coach = None if legacy else frame.get("simulation", {}).get("context", {}).get("equipped_stagecoach_items")
        if coach is not None and (not isinstance(coach, list) or not all(isinstance(item, str) and item for item in coach)):
            issues.add("invalid equipped stagecoach item ids")
            coach = None
        for side, actors in sides.items():
            snapshot[side] = []
            for actor, class_id in actors:
                uid = actor["id"]
                raw = {} if public_only else actor.get("simulation", {})
                if not legacy and "path" not in actor:
                    issues.add(f"{class_id}: missing path")
                unit = {"id": class_id, "hp": actor["hp"], "max_hp": actor["max_hp"],
                        "stress": actor["stress"]}
                if uid in healthless:
                    unit["hp"] = 0
                if not all(isinstance(unit[k], (int, float)) for k in ("hp", "max_hp", "stress")):
                    issues.add(f"{class_id}: HP, max HP or stress unavailable")
                if legacy:
                    unit["skills"] = sorted(legacy_skills.get(uid, ()))
                    unit["tokens"] = [[k, n, 0, None] for k, n in Counter(actor["tokens"]).items()]
                    unit["dots"] = [[d["id"], d["duration"]] for d in actor["dots"]]
                else:
                    self.load_actor(raw, unit, positions, side, issues, evidence)
                if side == "heroes":
                    unit["ext"] = hero_condition_facts(
                        raw, actor.get("path"), self.db, self.rules_root,
                        buffs=unit.get("buffs"), coach_items=coach)
                for token in ("lung_inflate", "torso_windup"):
                    if token not in actor["tokens"]:
                        continue
                    from dd2trainer.combat_policy import saved_damage_break_line

                    line = saved_damage_break_line(actor.get("simulation", {}), token, db=self.db,
                                                  public_only=public_only)
                    if line is None:
                        approximations.add(f"{token}: remaining damage unknown")
                    else:
                        unit["damage_break_at"] = line
                        evidence.add(f"{token}: observed break threshold")
                if any(not self.db.skill_info(skill) for skill in unit.get("skills", [])):
                    issues.update(f"unknown skill {skill}" for skill in unit["skills"]
                                  if not self.db.skill_info(skill))
                snapshot[side].append(unit)
        if not legacy:
            raw = frame["simulation"]
            if raw.get("death_phases"):
                snapshot["death_phases"] = raw["death_phases"]
            if "modifier" not in raw:
                issues.add("battle modifier unavailable")
            context = raw["context"]
            snapshot.update({k: context[k] for k in ("ctx", "torch", "torch_group")})
            # Probe exports the raw boss id in both fields. Only the torch table uses the base id.
            if snapshot["torch_group"] == "brain_extended":
                snapshot["torch_group"] = "brain"
            if isinstance(context.get("items"), list) and not context.get("inventory_unavailable"):
                snapshot["bag"] = context["items"]
            if coach is None and any(row["action"] == "repair" for row in frame["legal_actions"]):
                approximations.add("equipped stagecoach items unavailable; repair extra action may differ")
            if not isinstance(snapshot["torch"], (int, float)) or not math.isfinite(snapshot["torch"]):
                issues.add("torch unavailable")
            ctx = snapshot["ctx"]
            if not isinstance(ctx, dict) or not {"biome", "typical", "boss", "node", "doom_reset_count"} <= ctx.keys():
                issues.add("incomplete run context")
            item_rows = {row["action"][5:] for row in frame["legal_actions"]
                         if row["action"].startswith("item:")}
            equipped = [equipped_combat_items(inventory_rows(hero["simulation"], "combat_inventory"))
                        for hero, _ in sides["heroes"]]
            snapshot["item_slots"] = equipped
            current_items = {item for item, quantity in equipped[positions[active][1]] if quantity > 0}
            if not item_rows.issubset(current_items):
                issues.add("legal combat item missing from equipped inventory")
            current_items_enabled = any(item_matches(row, item)
                                        for row in frame["legal_actions"] for item in current_items)
            if raw.get("modifier"):
                snapshot["modifier"] = raw["modifier"]
                evidence.add("battle modifier")
            scenario = raw["scenario"]
            index = scenario["m_CurrentBattleConfigurationIndex"]
            configs = scenario["m_BattleConfigurations"]
            if type(index) is int and 0 <= index < len(configs):
                snapshot["config"] = configs[index]
                if any(unit["id"] == "boss_eyes" for unit in snapshot["enemies"]):
                    snapshot["config"] = "mountain_boss_eyes_phase_2"
                evidence.add("current battle configuration")
            else:
                issues.add("current battle configuration unavailable")
            if (scenario["m_AdditionalBattleConfiguration"]
                    and snapshot.get("config") != "mountain_boss_eyes_phase_2"):
                snapshot["next_wave"] = scenario["m_AdditionalBattleConfiguration"]
                evidence.add("preselected reinforcement configuration")
            # The binding uses wave as a flag for how to consume next_wave, not as a
            # dungeon wave ordinal. The current encounter config is passed directly.
        if issues:
            raise NeedReview("; ".join(sorted(issues)))

        battle, warnings = self.battle.from_snapshot(
            self.db, json.dumps(snapshot), seed=1, start_turn=False,
            randomize_remaining_order=public_only)
        if warnings:
            raise NeedReview("; ".join(warnings))
        if not legacy:
            battle.set_actor_items(dict(enumerate(equipped)), current_items_enabled=current_items_enabled)
        initial = json.loads(battle.state_json())
        from dd2trainer.bossplan import LUNG_IDS, LUNGS_CORE, exhale_bounds, breath_need
        if any(a["id"] in (*LUNG_IDS, LUNGS_CORE) for a in initial["actors"]):
            exhale_bounds(self.db, len(LUNG_IDS))
            for actor in initial["actors"]:
                breath_need(actor)
        if eyes_first_phase(frame) and any(a["id"] == "boss_eyes" for a in initial["actors"]):
            raise PendingBossPhase("Waiting for the live second-phase boss instance")
        live_actors = {a["id"]: a for a in combat_rows(frame)}
        for sim, uid in zip(initial["actors"], instances, strict=True):
            live = live_actors[uid]
            if (sim["rank"] != live["rank"] or sim["size"] != live["size"]
                    or (not legacy and sim["alive"] != live["alive"])
                    or (uid not in healthless and (
                        sim["hp"] != round(live["hp"]) or sim["max_hp"] != round(live["max_hp"])
                    ))
                    or (live["deaths_door"] is not None
                        and sim["deaths_door"] != live["deaths_door"])):
                raise NeedReview(f"{sim['id']}: reconstructed formation, life, HP or max HP mismatch")

        from dd2trainer.bossplan import configure

        try:
            boss = configure(battle, self.db, state=initial)
        except ValueError as exc:
            raise NeedReview(str(exc)) from exc
        boss_index = None
        if boss:
            boss_index = next((a["index"] for a in initial["actors"] if a["id"] == boss.key), None)
        return battle, instances, healthless, sorted(evidence), sorted(approximations), boss_index, snapshot

    def load_actor(self, raw, unit, positions, side, issues, evidence):
        required = ("m_CombatSkills", "m_SkillCooldowns", "m_SkillUseHistory",
                    "TokenContainer", "DotContainer", "BuffContainer", "QuirkContainer")
        missing = [key for key in required if not isinstance(raw.get(key), list)]
        if missing:
            issues.add(f"{unit['id']}: missing {', '.join(missing)}")
            return
        unit["skills"] = equipped_combat_skills(raw)
        if side == "heroes":
            from dd2trainer.combat_policy import rel_curses, rel_curses_enabled

            if rel_curses_enabled():
                slots = {guid: index for guid, (team, index) in positions.items() if team == side}
                unit["curses"] = rel_curses(raw, slots)
                for skill, definition, slot in unit["curses"]:
                    if slot is None or not definition:
                        issues.add(f"{skill}: missing relationship source or definition")
                    elif slot < 0:
                        evidence.add(f"{skill}: relationship partner absent")
                if unit["curses"]:
                    evidence.add("relationship skill modifiers")
        if not unit["skills"] and not unit["id"].endswith("_corpse") and (
                side == "heroes" or raw["m_CombatSkills"]):
            issues.add(f"{unit['id']}: no equipped skills")
        if "boss_modifier" not in raw:
            issues.add(f"{unit['id']}: missing boss_modifier")
        inventory_rows(raw, "combat_inventory")
        unit["history"] = list(raw["m_SkillUseHistory"])
        counts = Counter(unit["history"])
        unit["uses"] = [[s, counts.get(self.db.skill_history_id(s) or s, 0)]
                        for s in unit["skills"] if self.db.skill_info(s)]
        unit["cooldowns"] = []
        for cd in raw["m_SkillCooldowns"]:
            if cd["m_CooldownDurationType"] != "skill_cooldown":
                issues.add(f"{unit['id']}: unsupported cooldown type")
                continue
            skill = cd["m_SkillCooldownId"]
            if skill not in unit["skills"]:
                # Consumed combat items and transformed actors retain their old cooldowns.
                # Only currently equipped skills can be assigned a simulator cooldown.
                continue
            unit["cooldowns"].append([skill, cd["m_CooldownDurationAmountRemaining"]])
        unit["tokens"] = [[t["m_Definition"], 1, t["m_DurationAmountRemaining"],
                           positions.get(t["m_SourceActorGuid"])] for t in raw["TokenContainer"]]
        unit["dots"] = [[d["m_Definition"], d["m_DurationAmountRemaining"],
                         d["m_EffectValueChange"], d["m_EffectValueMultiplier"],
                         positions.get(d.get("m_SourceActorGuid"))]
                        for d in raw["DotContainer"]]
        unit["buffs"] = [[b["m_Definition"], b["m_DurationAmountRemaining"]]
                         for b in raw["BuffContainer"]]
        if unit["id"].endswith("_corpse") and type(raw.get("m_RoundCount")) is int:
            unit["corpse_age"] = raw["m_RoundCount"]
            evidence.add("corpse age")
        # Null is an observed absence. Only synthetic inputs may infer a blessing.
        if "boss_modifier" in raw:
            unit["blessed"] = False
        if raw.get("boss_modifier"):
            unit["boss_modifier"] = raw["boss_modifier"]
            evidence.add("actor boss modifier")
        if any(t.get("m_IsHidden") for t in raw["TokenContainer"]):
            evidence.add("hidden tokens")
        evidence.update(("equipped skills and use history", "cooldowns", "token duration and source",
                         "DoT magnitude modifiers", "runtime buffs"))
        if raw.get("QuirkContainer") or raw.get("trinket_inventory"):
            evidence.add("quirk and trinket facts")

    def plan(self, frame, *, legacy_skills=None, observed=None, public_only=False, memory=None,
             live=False, excluded_actions=(), chapter=None, on_pick=None, on_preview=None,
             include_immediate=False, allow_action_gaps=False):
        from dd2trainer.rule_coverage import rule_coverage

        from dd2trainer.rollout_mode import rollout_mode

        with rule_coverage() as counts, rollout_mode(getattr(self, "advisor_workers", None)):
            result = self._plan(frame, legacy_skills=legacy_skills, observed=observed,
                                public_only=public_only, memory=memory, live=live,
                                excluded_actions=excluded_actions, chapter=chapter, on_pick=on_pick, on_preview=on_preview,
                                include_immediate=include_immediate, allow_action_gaps=allow_action_gaps)
        result["rule_coverage"] = dict(sorted(counts.items()))
        return result

    def live_actions(self, frame, battle, instances, *, allow_action_gaps=False):
        area_targets = getattr(battle, "area_action_targets", None)
        if allow_action_gaps and area_targets is None:
            raise NeedReview("Simulator area action targets unavailable; rebuild the simulator extension")
        mapped, gaps = map_actions(frame, self.db, instances, battle.legal_actions(), battle.action_labels(),
                                   area_targets=area_targets)
        if allow_action_gaps:
            for move, commands in list(mapped.items()):
                if commands[0]["skill"] == "pass":
                    variant = battle.pass_action_id()
                    if not any(row["action"] == "pass" and row["skill"] == variant
                               and commands[0]["target"] in row["targets"] for row in frame["legal_actions"]):
                        del mapped[move]
                        gaps["mcp_only"].append(("pass", commands[0]["target"]))
                        gaps["sim_only"].append((variant or "pass", commands[0]["target"]))
            if any(gaps.values()):
                print(f"Advisor legal action differences for {frame['turn_key']}: {gaps}", file=sys.stderr, flush=True)
            if not mapped:
                raise NeedReview("legal_actions: no verified executable action")
            return mapped, gaps
        issues = []
        missing = set(gaps["mcp_only"])
        for i, row in enumerate(frame["legal_actions"]):
            action = row["action"]
            if action in gaps["unsupported"]:
                issues.append(f"legal_actions[{i}].action: unsupported {action!r}")
            for j, target in enumerate(row["targets"]):
                if (action, target) in missing:
                    issues.append(f"legal_actions[{i}].targets[{j}]: {action!r} target {target} missing from simulator")
        if issues:
            raise NeedReview(", ".join(issues))
        if gaps["sim_only"]:
            raise NeedReview(f"legal_actions: simulator-only targets {gaps['sim_only']}")
        if not mapped:
            raise NeedReview("legal_actions: no verified executable action")
        return mapped, gaps

    def _plan(self, frame, *, legacy_skills, observed, public_only, memory, live, excluded_actions,
              chapter, on_pick, on_preview, include_immediate, allow_action_gaps):
        started = perf_counter()
        if live:
            self.check_live_inputs(frame, chapter=chapter)
        battle, instances, healthless, hidden, assumptions, boss, snapshot = self.prepare(
            frame, legacy_skills=legacy_skills, public_only=public_only)
        if live:
            mapped, gaps = self.live_actions(frame, battle, instances, allow_action_gaps=allow_action_gaps)
            if excluded_actions:
                filtered = {action: commands for action, commands in mapped.items()
                            if commands[0]["skill"] not in excluded_actions}
                mapped = filtered or mapped
        else:
            mapped, gaps = map_actions(frame, self.db, instances, battle.legal_actions(), battle.action_labels(),
                                       legacy=public_only or legacy_skills is not None)
        if (not allow_action_gaps and snapshot.get("allow_pass") and not observed
                and not any(row["forced"] for row in frame["legal_actions"])
                and not any(c["skill"] == "pass" for commands in mapped.values() for c in commands)):
            raise NeedReview("Simulator did not expose the live pass action; rebuild the simulator extension")
        if not mapped and (public_only or legacy_skills is not None or observed):
            raise NeedReview("No simulator action maps to an executable MCP action: " + repr(gaps))
        decision_log = {}
        partial_actions = live and allow_action_gaps and any(gaps.values())
        if observed:
            action_ids = {r["action"] for r in frame["legal_actions"]
                          if r["skill"] == observed["skill"]} | {observed["skill"]}
            candidates = [m for m, equivalents in mapped.items() if any(
                c["skill"] in action_ids and expected_receipt(c, observed["skill"]) == observed
                for c in equivalents)]
            if not candidates:
                raise NeedReview(f"Historical action not modeled: {observed['skill']}; {gaps}")
            chosen = candidates[0]
            command = next(c for c in mapped[chosen] if c["skill"] in action_ids
                           and expected_receipt(c, observed["skill"]) == observed)
            decision_log["receipt_skill"] = observed["skill"]
            stats = None
        elif not public_only and legacy_skills is None:
            def preview(plan):
                on_preview({**plan, "advisor_partial_actions": partial_actions})

            command, chosen, stats, decision_log = self.live_pick(
                frame, battle, instances, snapshot, mapped, memory,
                **({"on_preview": preview} if on_preview else {}))
            if live and excluded_actions:
                present = {(cmd["skill"], cmd["target"])
                           for row in decision_log["candidate_scores"] for cmd in row["commands"]}
                decision_log["candidate_scores"].extend(
                    {"label": row["action"], "commands": [{"skill": row["action"], "target": target}],
                     "selected": False, "heuristic": None, "rollouts": None,
                     "unscored_reason": "本局已核验的战斗道具保留规则"}
                    for row in frame["legal_actions"] if row["action"] in excluded_actions
                    for target in row["targets"] if (row["action"], target) not in present)
        else:
            from dd2trainer.combat_policy import choose_prepared
            from dd2trainer.search import SearchExhausted

            try:
                chosen, stats, _ = choose_prepared(
                    battle, self.db, self.weights, allowed=set(mapped), profile="simplified",
                    simplified_samples=self.samples, baseline_weights=BASELINE_WEIGHTS,
                    config=snapshot.get("config", ""))
            except SearchExhausted as exc:
                raise NeedReview(str(exc)) from exc
            command = mapped[chosen][0]
        if command["skill"] == "pass" and not observed:
            actual_skill = next(row["skill"] for row in frame["legal_actions"]
                                if row["action"] == "pass" and command["target"] in row["targets"])
            if not (public_only or legacy_skills is not None) and battle.pass_action_id() != actual_skill:
                raise NeedReview(f"Simulator pass variant disagrees with the live pass: {actual_skill}")
            decision_log["receipt_skill"] = actual_skill
        if partial_actions:
            decision_log["advisor_partial_actions"] = True
        if on_pick is not None:
            on_pick({"arguments": command, "rollouts": stats, **decision_log})
        immediate = {}
        if (include_immediate and not observed and chosen is not None and chosen[0] < 128
                and decision_log.get("mode") != "finals" and hasattr(battle, "probe_states")
                and not any(row["forced"] for row in frame["legal_actions"]
                            if row["action"] == command["skill"])):
            # Only probe the chosen skill on the prepared board, after publishing the pick.
            immediate = immediate_evidence(battle, instances, chosen)
        predictions = []
        for seed in range(1, self.samples + 1) if chosen is not None else ():
            branch = battle.copy()
            branch.reseed(seed)
            branch.step(*chosen)
            predictions.append(project(branch, instances, healthless))
        return {"turn_key": frame["turn_key"], "round": frame["round"],
                "tool": TOOL, "arguments": command, "rollouts": stats,
                # Selected-action rollouts are distinct from the live picker and
                # from single-step predictions on the observed game frame.
                "estimate_scope": ({"start": "forced",
                                    "policy": ("search" if decision_log.get("policy_path") in {"trained", "chapter"}
                                               else "heuristic"),
                                    "action": chosen, "requested": stats.get("requested")}
                                   if stats and stats.get("requested") else None),
                "hidden_inputs": hidden, "assumptions": assumptions, "action_gaps": gaps,
                "healthless": sorted(healthless), "samples": predictions, **immediate,
                "mandatory_phase_pending": eyes_first_phase(frame),
                **decision_log, "validation_samples": len(predictions),
                "elapsed_ms": round((perf_counter() - started) * 1000, 1)}

    def live_pick(self, frame, battle, instances, snapshot, mapped, memory, *, on_preview=None):
        from dd2trainer.combat_policy import choose_prepared
        from dd2trainer.search import SearchExhausted

        def preview(action, stats):
            on_preview({"arguments": mapped[action][0], "rollouts": stats,
                        "configuration": snapshot["config"], "mode": "lock_preview",
                        "item": 128 <= action[0] < 255})

        from dd2trainer.rollout_comparisons import capture_comparisons, next_option

        try:
            with capture_comparisons() as batches:
                chosen, stats, info = choose_prepared(
                    battle, self.db, self.weights, allowed=set(mapped), memory=memory,
                    config=snapshot["config"], torch=snapshot["torch"], profile=self.profile,
                    chapter=snapshot.get("torch_group", ""),
                    baseline_weights=BASELINE_WEIGHTS, simplified_samples=self.samples,
                    preview=preview if on_preview else None)
        except SearchExhausted as exc:
            raise NeedReview(f"{frame['turn_key']}: {exc}") from exc
        command = mapped[chosen][0]
        row = next(r for r in frame["legal_actions"]
                   if r["action"] == command["skill"] and command["target"] in r["targets"])
        budget = info.get("budget", {})
        telemetry = {"policy": "combat.choose_prepared", "profile": info["profile"],
                     "policy_path": info["policy_path"], "configuration": snapshot["config"],
                     "extension_sha256": getattr(self, "extension_sha256", None), "weights_sha256": self.weights_sha256,
                     "weights_source": self.weights_source, "search_level": budget.get("level", info["mode"]),
                     "search_playouts": info["playouts_used"], "playout_cap": info["playout_cap"],
                     "validation_policy": budget.get("validation"), "item_playouts": info["item_playouts"],
                     "boss_tactic": info["boss_tactic"],
                     "continuation_boss_tactics": info["continuation_boss_tactics"],
                     "mode": info["mode"], "rules": info.get("rules", []), "receipt_skill": row["skill"]}
        telemetry["combat_item_slots"] = {str(uid): battle.items(i)
                                          for i, uid in enumerate(instances[:len(snapshot["heroes"])])}
        telemetry["candidate_scores"] = [dict(candidate, commands=mapped.get(candidate["action"], ()),
                                               selected=candidate["action"] == chosen)
                                         for candidate in info.get("candidate_scores", ())]
        compared = next_option(batches, chosen, stats, {a: (score, row) for a, row, score, _ in info.get("table", ())})
        if compared and compared[0] in mapped:
            other, forecast = compared
            telemetry["advisor_runner_up"] = {
                "arguments": mapped[other][0], "win": forecast["win"],
            }
        attrition = info.get("attrition")
        if attrition and attrition["initial"] != chosen and attrition.get("refined"):
            telemetry["attrition"] = attrition
        if "lair_rules" in info:
            telemetry["lair_rules"] = info["lair_rules"]
        if info["mode"] == "item":
            telemetry.update(item_reason=info["item_reason"], item_gains=info["item_gains"])
        if "timeouts" in info:
            telemetry["search_timeouts"] = info["timeouts"]
        if info.get("extended"):
            telemetry["search_extended"] = True
        if "censoring" in info:
            telemetry["censoring"] = info["censoring"]
        return command, chosen, stats, telemetry


def item_matches(row, item):
    return row["action"] in (item, f"item:{item}")


def command_for(frame, skill, target):
    return {"expected_turn": frame["turn_key"], "actor": frame["active_actor"],
            "skill": skill, "target": target}


DUEL_REWARD_SKILLS = frozenset(f"failure_ult_{suffix}" for suffix in (
    "abm", "abm_beast", "cru", "dul", "flg", "gr", "hel", "hwm", "jes",
    "lep", "maa", "occ", "pd", "run", "ves",
))


def map_actions(frame, db, instances, moves, labels, *, legacy=False, area_targets=None):
    legal = frame["legal_actions"]
    actor = frame["active_actor"]
    authorized = {}
    unsupported = []
    for row in legal:
        action = row["action"]
        if row["forced"]:
            allowed = (len(legal) == 1 and row["skill"] == action
                       and (action == "harvest_hunger" or action in DUEL_REWARD_SKILLS or
                            (action in ((TANGLE,) if legacy else (TANGLE, "repair"))
                             and row["targets"] == [actor])))
        else:
            allowed = (action == row["skill"] or (not legacy and (
                action == "pass" or action.startswith("item:"))))
        if not allowed:
            unsupported.append(action)
            continue
        for target in row["targets"]:
            authorized[(action, target)] = {"expected_turn": frame["turn_key"], "actor": actor,
                                             "skill": action, "target": target}
    mapped = {}
    matched = set()
    sim_only = []
    for move, label in zip(moves, labels, strict=True):
        index = move[1]
        skill = label.split(" -> ", 1)[0]
        if label == "pass":
            key = ("pass", actor)
        elif skill in (TANGLE, "repair"):
            key = (skill, actor)
        else:
            key = (skill, instances[index] if 0 <= index < len(instances) else None)
        item = skill.removeprefix("item:") if skill.startswith("item:") else None
        info_id = db.combat_item_skill(item) if item is not None else skill
        info = db.skill_info(info_id) if info_id else None
        multi = bool(info and json.loads(info)["multi"])
        aliases = {row["action"] for row in legal if item_matches(row, item)} if item is not None else {key[0]}
        keys = [other for other in authorized if other[0] in aliases and (other[1] == key[1] or multi)]
        area = area_targets(*move) if multi and area_targets is not None else None
        if area is not None:
            slots, cap = area
            simulated = {instances[slot] for slot in slots}
            native = {target for _, target in keys}
            # Capped skills report the game's drawn subset. Compare the pool for
            # uncapped actions and verify membership for draws from a larger pool.
            if native != simulated and not (cap and len(native) == cap and native < simulated):
                sim_only.extend((key[0], target) for target in sorted(simulated - native))
                continue
        if not keys:
            sim_only.append(key)
            continue
        # One engine anchor represents the full area. Prefer the matching live anchor when present.
        keys.sort(key=lambda other: other[1] != key[1])
        mapped[move] = [authorized[k] for k in keys]
        matched.update(keys)
    return mapped, {"mcp_only": sorted(authorized.keys() - matched), "sim_only": sim_only,
                    "unsupported": sorted(set(unsupported))}


def immediate_evidence(battle, instances, action):
    ids = list(map(str, instances))
    try:
        states = battle.probe_states(*action, n=4, seed=42)
        return {
            "before": dict(zip(ids, json.loads(battle.state_json())["actors"])),
            "immediate": [dict(zip(ids, json.loads(state)["actors"])) for state in states],
        }
    except (ValueError, RuntimeError):
        return {}


def project(battle, instances, healthless):
    state = json.loads(battle.state_json())
    actors = {}
    for actor, uid in zip(state["actors"], instances):
        fields = {k: actor[k] for k in ("hp", "max_hp", "stress", "rank", "alive", "deaths_door", "tokens")}
        if uid in healthless:
            fields["hp"] = None
            fields["max_hp"] = None
        fields["dots"] = sorted(actor["dots"])
        actors[str(uid)] = fields
    index = state["current"]
    current = instances[index] if index is not None and index < len(instances) else None
    return {"round": state["round"], "active_actor": current, "outcome": state["outcome"],
            "actors": actors, "spawned": [a["id"] for a in state["actors"][len(instances):]]}


def compare(plan, frame):
    args = plan["arguments"]
    confirmed = frame.get("last_action") == expected_receipt(args, plan.get("receipt_skill"))
    scoped = "turn_key" in frame and battle_key(frame) == battle_key(plan)
    if not scoped and plan.get("mandatory_phase_pending"):
        scoped = eyes_phase_handoff(frame, battle_key(plan), expected_receipt(args, plan.get("receipt_skill")))
    result = {"round": plan["round"], "turn_key": plan["turn_key"], "confirmed": confirmed,
              "action": args, "hidden_inputs": plan["hidden_inputs"],
              "actual_status": frame["status"], "differences": []}
    samples = plan["samples"]
    if not scoped or not confirmed:
        return dict(result, comparison="unverified_result")
    if frame.get("combat_outcome"):
        outcome = frame["combat_outcome"]
        if outcome == "won" and plan.get("mandatory_phase_pending"):
            return dict(result, comparison="unverified_result", reason="mandatory boss phase pending")
        predicted = dict(Counter(s["outcome"] for s in samples))
        result.update(comparison="world_combat_outcome", predicted_outcomes=predicted,
                      actual_outcome=outcome)
        if outcome not in predicted:
            result["differences"].append({"field": "outcome", "actual": outcome,
                                          "predicted": sorted(predicted)})
        return result
    if frame["status"] != "in_combat":
        result.update(comparison="unverified_result",
                      reason="terminal outcome was not confirmed",
                      predicted_outcomes=dict(Counter(s["outcome"] for s in samples)))
        return result
    if not samples:
        return dict(result, comparison="receipt_only")

    joint = [True] * len(samples)

    def check(field, actual, predictions, uid=None):
        for i, value in enumerate(predictions):
            joint[i] &= actual == value
        distinct = list({json.dumps(value, sort_keys=True): value
                         for value in predictions}.values())
        if actual not in distinct:
            result["differences"].append({"actor": uid, "field": field,
                                          "actual": actual, "predicted": distinct})

    result["comparison"] = "next_player_decision"
    for field in ("round", "active_actor"):
        check(field, frame[field], [s[field] for s in samples])
    actors = combat_rows(frame)
    for actor in actors:
        uid = actor["id"]
        states = [s["actors"].get(str(uid)) for s in samples]
        if not any(states):
            joint[:] = [False] * len(samples)
            result["differences"].append({"actor": uid, "field": "new_instance",
                                          "actual": actor["type_ids"]})
            continue
        for field, value in observed_unit(actor, uid in plan["healthless"]).items():
            if value is not None and (field != "max_hp" or any(a and field in a for a in states)):
                check(field, value, [a.get(field) if a is not None else None for a in states], uid)
    actual_ids = {str(a["id"]) for a in actors}
    for uid in samples[0]["actors"].keys() - actual_ids:
        check("on_field", False, [s["actors"][uid]["rank"] is not None for s in samples], int(uid))
    result["joint_matches"] = sum(joint)
    return result

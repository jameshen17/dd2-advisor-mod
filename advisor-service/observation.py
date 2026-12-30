"""Project the probe shape into Simulator's strict MCP-compatible input shape."""
import json
import math
from pathlib import Path
import sys
from time import time

from protocol import finite_number, invalid_number, unique_pairs

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "windows-mcp"))
from probe_pipe import HEARTBEAT_PROBE_VERSIONS, newest_packet, shared_read
from combat_frame import current_hp, project_combat
from advisor_read_channel import send_request

ACTOR_LISTS = ("m_CombatSkills", "m_SkillCooldowns", "m_SkillUseHistory",
               "TokenContainer", "DotContainer", "BuffContainer", "QuirkContainer")
ACTOR_STATE = (*ACTOR_LISTS, "trinket_inventory", "combat_inventory", "boss_modifier")
SCENARIO_STATE = ("m_BattleConfigurations", "m_CurrentBattleConfigurationIndex",
                  "m_AdditionalBattleConfiguration")


def select(row, keys):
    return {key: row[key] for key in keys}


def fingerprint(raw):
    """Match the in-game stamp without including UI selection or transport clocks."""
    import hashlib
    import json

    def quantize(value):
        return -1 if value is None else round(value * 1000)

    def parts(actor, container, amount):
        return [[row.get("m_Definition") or "", quantize(row.get(amount))]
                for row in actor.get(container, ())]

    rows = [[name, int(actor.get("m_IsLiving") is True),
             -1 if actor.get("front_rank") is None else actor["front_rank"],
             quantize(actor.get("displayed_hp", actor.get("m_Hp"))), quantize(actor.get("m_Stress")),
             parts(actor, "TokenContainer", "m_DurationAmountRemaining"),
             parts(actor, "DotContainer", "m_DurationAmountRemaining")]
            for name, actor in sorted(raw.get("actors", {}).items())]
    return hashlib.sha256(json.dumps(rows, ensure_ascii=False, separators=(",", ":")).encode("utf8")).hexdigest()


def project(raw):
    if raw["kind"] != "state":
        raise ValueError("inactive probe")
    combat = raw["combat"]
    actors = raw["actors"]
    risk = {hero["actor"]: hero for hero in raw.get("coach_risk", {}).get("heroes", [])}

    def actor(uid):
        unit = actors[f"ActorGUID{uid}"]
        rank = unit["front_rank"]
        return dict(id=uid, type_ids=unit["m_ActorDataIds"], path=unit["actor_path"],
                    rank=rank + 1 if rank is not None and rank >= 0 else None,
                    size=unit["size"], hp=current_hp(unit),
                    max_hp=unit["max_hp"], stress=unit["m_Stress"], alive=unit["m_IsLiving"],
                    deaths_door=risk.get(uid, {}).get("deaths_door"),
                    tokens=[t["m_Definition"] for t in unit["TokenContainer"]],
                    dots=[dict(id=d["m_Definition"], duration=d["m_DurationAmountRemaining"],
                               source=d.get("m_SourceActorGuid")) for d in unit["DotContainer"]],
                    simulation={k: unit[k] for k in (*ACTOR_STATE, "m_RoundCount") if k in unit})

    return dict(status="in_combat", advisor_snapshot=raw, fingerprint=fingerprint(raw), turn_key=f'{raw["stream"]}:{raw["battle"]}:{raw["seq"]}',
                round=raw["round"], turn_index=raw["turn"], active_actor=raw["actor"],
                turn_order=combat["turn_order"]["m_TurnOrder"], legal_actions=raw["legal"],
                teams=[dict(team=team["m_TeamIndex"], actors=[actor(uid) for uid in team["actors"]])
                       for team in combat["teams"]["teams"]],
                selected_skill=raw.get("selected_skill"), game_version=raw.get("game_version"),
                last_action=raw.get("last_action"),
                simulation=dict(context=raw["context"],
                                **({"death_phases": raw["death_phases"]} if raw.get("death_phases") else {}),
                                modifier=combat["m_BattleModifier"],
                                scenario=select(raw["scenario"], SCENARIO_STATE)))


def formal_frame(frame, native_folder):
    snapshot = frame.get("advisor_snapshot")
    if snapshot is None:
        return frame

    def context(raw):
        if native_folder is None:
            return {}
        identity = {key: raw[key] for key in ("stream", "battle", "seq", "actor")}
        packet = send_request(native_folder, "advisor-context.json",
                              {"operation": "combat_context", **identity}, timeout=2)
        if packet.get("status") == "ok" and all(packet.get(key) == value for key, value in identity.items()):
            return packet
        return {}

    result = project_combat(snapshot, context)
    for key in ("advisor_memory", "advisor_memory_incomplete"):
        if key in frame:
            result[key] = frame[key]
    return result


class ObservationFile:
    def __init__(self, path):
        self.path = path
        self.revision = self.frame = self.captured = None
        self.latest_write = 0

    def read(self):
        try:
            path = newest_packet(self.path, "observation") if self.path.name == "observation.json" else self.path
            stamp = path.stat()
            if stamp.st_mtime_ns < self.latest_write:
                return None
            self.latest_write = stamp.st_mtime_ns
            revision = path, stamp.st_mtime_ns, stamp.st_size
            if revision != self.revision:
                self.frame = None
                self.revision = revision
                with shared_read(path) as source:
                    data = source.read(524289)
                if len(data) > 524288:
                    return None
                raw = json.loads(data, parse_constant=invalid_number, parse_float=finite_number,
                                 object_pairs_hook=unique_pairs)
                if not isinstance(raw, dict) or raw.get("plugin_version") not in HEARTBEAT_PROBE_VERSIONS:
                    return None
                self.captured = raw.get("heartbeat_at_ms", raw.get("captured_at_ms"))
                self.frame = project(raw) if raw.get("kind") == "state" else None
            if self.frame and type(self.captured) is int and -1 <= time() - self.captured / 1000 <= 1.5:
                return self.frame
        except (OSError, ValueError, KeyError, TypeError, RecursionError):
            self.frame = None
        return None


def guid(value):
    return type(value) is int and 0 < value <= 0xffffffff


def validate(frame):
    if frame["status"] != "in_combat" or not isinstance(frame["turn_key"], str):
        raise ValueError("invalid frame")
    teams = frame["teams"]
    sides = {team["team"]: team["actors"] for team in teams}
    if len(teams) != 2 or set(sides) != {0, 1}:
        raise ValueError("invalid teams")
    actors = {}
    for team in teams:
        for actor in team["actors"]:
            uid = actor["id"]
            if not guid(uid) or uid in actors or type(actor["alive"]) is not bool:
                raise ValueError("invalid actor")
            actors[uid] = actor
            if actor["rank"] is None and not actor["alive"]:
                continue
            if type(actor["rank"]) is not int or not 1 <= actor["rank"] <= 4:
                raise ValueError("invalid rank")
            for key in ("hp", "max_hp", "stress", "size"):
                if type(actor[key]) not in (int, float) or not math.isfinite(actor[key]):
                    raise ValueError(key)
            select(actor, ("path", "type_ids", "deaths_door"))
            state = actor["simulation"]
            for key in ACTOR_LISTS:
                if not isinstance(state[key], list):
                    raise ValueError(key)
            select(state, ACTOR_STATE)

    active = frame["active_actor"]
    if not guid(active) or not any(a["id"] == active and a["alive"] for a in sides[0]):
        raise ValueError("invalid actor to move")
    turn = frame["turn_index"]
    slots = frame["turn_order"]
    if type(turn) is not int or not 0 <= turn < len(slots) or slots[turn]["m_ActorGuid"] != active:
        raise ValueError("invalid current slot")
    if any(slot["m_TurnType"] not in ("roll", "extra", "dynamic", "end_round") or
           slot["m_ActorGuid"] not in actors for slot in slots[turn:]):
        raise ValueError("unknown initiative slot")
    config = frame["simulation"]
    select(config["scenario"], SCENARIO_STATE)
    select(config["context"], ("ctx", "torch", "torch_group"))
    select(config, ("modifier",))
    if type(frame["round"]) is not int or frame["round"] < 1 or not frame["legal_actions"]:
        raise ValueError("no decision")
    choices = {}
    for row in frame["legal_actions"]:
        for field in ("action", "skill"):
            if not isinstance(row[field], str) or not row[field]:
                raise ValueError(field)
        if type(row["forced"]) is not bool or not isinstance(row["targets"], list) or not row["targets"]:
            raise ValueError("malformed legal row")
        for target in row["targets"]:
            if not guid(target) or target not in actors or actors[target]["rank"] is None:
                raise ValueError("invalid target")
            key = (row["action"], target)
            if key in choices:
                raise ValueError("duplicate candidate")
            choices[key] = row
    return choices

"""Score measured effects within the survival tolerance of the selected battle style."""

from __future__ import annotations

import json
import os
from dataclasses import dataclass, field, replace

# ------------------------------------------------------------------ styles


@dataclass(frozen=True)
class Style:
    name: str
    label: str                 # Chinese name, for logs
    clean_tie: float           # P(clean win) within this of the best counts as equal
    death_tie: float           # expected deaths within this of the least count as equal
    melt_tie: float
    win_tie: float
    hp_w: float                # value weights on the rollout stats
    stress_w: float
    door_w: float
    win_w: float
    kill_w: float              # damage to the key enemy
    rounds_w: float            # penalty per expected round
    rule_w: float              # scale of the rule bonus
    recover: bool              # end-of-battle recovery (heal up before the last kill)
    recover_rounds: int        # at most this many rounds of recovery
    state_band: float = 0.02   # rules decide among safe candidates within this style value of the best


STYLES = {
    # Preserve party condition for later battles, even at the cost of extra rounds.
    "conservative": Style("conservative", "保守", 0.03, 0.05, 0.05, 0.03, 1.0, 1.5, 0.2, 0.0, 0.0, 0.0, 1.0, True, 4, 0.02),
    "balanced": Style("balanced", "均衡", 0.05, 0.08, 0.08, 0.05, 1.0, 0.8, 0.2, 0.2, 0.05, 0.004, 1.0, True, 2, 0.03),
    "aggressive": Style("aggressive", "激进", 0.08, 0.15, 0.10, 0.08, 0.6, 0.3, 0.1, 0.5, 0.15, 0.012, 1.0, False, 0, 0.04),
}
DEFAULT_STYLE = "conservative"


# End-of-battle totals can hide a single critically wounded hero.
_fh = os.environ.get("DD2_FINISH_HEAL", "off")
FINISH_HEAL = _fh not in ("", "0", "off")
FINISH_EVERYWHERE = _fh == "all"
FINISH_LOW_W = float(os.environ.get("DD2_FINISH_LOW_W", 0.5))
FINISH_STRESS_W = float(os.environ.get("DD2_FINISH_STRESS_W", 0.3))
FINISH_DMG_FRAC = float(os.environ.get("DD2_FINISH_DMG_FRAC", 0.5))


# Count time spent below the HP line or above the stress line during the fight.
STRESS_CARE = os.environ.get("DD2_STRESS_CARE", "1") not in ("", "0", "off")
HOLD_LINE = os.environ.get("DD2_HOLD_LINE", "1") not in ("", "0", "off")
HOLD_HP_W = float(os.environ.get("DD2_HOLD_HP_W", 0.3))
HOLD_STRESS = int(os.environ.get("DD2_HOLD_STRESS", 5 if STRESS_CARE else 7))
HOLD_STRESS_W = float(os.environ.get("DD2_HOLD_STRESS_W", 1.0 if STRESS_CARE else 0.3))
HOLD_GATE_HP = float(os.environ.get("DD2_HOLD_GATE_HP", 0.5))
HOLD_GATE_STRESS = int(os.environ.get("DD2_HOLD_GATE_STRESS", 4 if STRESS_CARE else 6))
HOLD_BAND = float(os.environ.get("DD2_HOLD_BAND", 0.08))  # near the line: refine also the best line-holder this close to the cleanest
HOLD_MAX_CANDS = int(os.environ.get("DD2_HOLD_MAX_CANDS", 16))  # near the line: roll out up to this many actions


def set_stress_care(on: bool) -> None:
    """Select stress priorities while preserving explicit overrides."""
    global STRESS_CARE, HOLD_STRESS, HOLD_STRESS_W, HOLD_GATE_STRESS
    STRESS_CARE = on
    HOLD_STRESS = int(os.environ.get("DD2_HOLD_STRESS", 5 if on else 7))
    HOLD_STRESS_W = float(os.environ.get("DD2_HOLD_STRESS_W", 1.0 if on else 0.3))
    HOLD_GATE_STRESS = int(os.environ.get("DD2_HOLD_GATE_STRESS", 4 if on else 6))
    from . import _sim

    _sim.set_hold_stress(HOLD_STRESS)
    _sim.set_overstress_line(on and os.environ.get("DD2_OVERSTRESS_LINE", "1") != "0")


set_stress_care(STRESS_CARE)


def near_line(state: dict) -> bool:
    """Check whether a living hero is close to either risk threshold."""
    return any(a["hp"] / max(1, a["max_hp"]) < HOLD_GATE_HP or a.get("stress", 0) >= HOLD_GATE_STRESS
               for a in state.get("actors", []) if a["team"] == "heroes" and a["alive"] and not a["corpse"])


def style_value(st: dict, s: Style, finish: bool = False, hold: bool = False, *, reinforcement=False) -> float:
    """Rank surviving alternatives by party condition and encounter progress."""
    v = (s.hp_w * st["hp"] - s.stress_w * st.get("stress", 0.0) - s.door_w * st["deaths_door"]
         + s.win_w * st["win"] + s.kill_w * st.get("key_dmg", 0.0) - s.rounds_w * st.get("rounds", 0.0))
    if not reinforcement and FINISH_HEAL and (finish or FINISH_EVERYWHERE):
        v -= FINISH_LOW_W * st.get("low_hp", 0.0) + FINISH_STRESS_W * st.get("stress_hi", 0.0)
    if hold:
        v -= HOLD_HP_W * st.get("line_hp", 0.0) + HOLD_STRESS_W * st.get("line_stress", 0.0)
    return v


def safe_set(rows: list[tuple], s: Style) -> list[tuple]:
    """rows [(act, stats)] -> rows whose survival is within the style's tolerance of the best:
    P(clean win), P(meltdown), expected deaths, win rate (policy: no deaths first)."""
    top = max(r[1]["clean"] for r in rows)
    out = [r for r in rows if r[1]["clean"] >= top - s.clean_tie]
    melt = min(r[1].get("meltdown", 0.0) for r in out)
    out = [r for r in out if r[1].get("meltdown", 0.0) <= melt + s.melt_tie]
    least = min(r[1]["deaths"] for r in out)
    out = [r for r in out if r[1]["deaths"] <= least + s.death_tie]
    win = max(r[1]["win"] for r in out)
    return [r for r in out if r[1]["win"] >= win - s.win_tie]


# ------------------------------------------------------------------ knowledge from the data

CONTROL_TOKENS = {"stun": "stun", "blind": "blind", "daze": "daze", "immobilize": "daze"}
MARK_TOKENS = {"vulnerable", "combo", "marked_for_death"}
DOT_KINDS = ("bleed", "blight", "burn")
POSITIVE_TOKENS = {"block", "block_plus", "dodge", "dodge_plus", "riposte", "guard", "stealth", "strength", "crit", "speed",
                   "deaths_door_armor", "taunt"}
NEGATIVE_TOKENS = {"blind", "weak", "vulnerable", "stun", "daze", "combo", "immobilize"}


@dataclass
class SkillCard:
    id: str
    launch: tuple
    target: tuple
    friendly: bool
    multi: bool
    dmg: tuple
    weight: float
    tags: set = field(default_factory=set)
    dots: dict = field(default_factory=dict)      # kind -> total damage (per application)
    heal: float = 0.0                              # fraction of max HP (heal_percent) or amount / 30
    stress_dmg: float = 0.0
    stress_heal: float = 0.0
    selectable: bool = True
    combo_only: set = field(default_factory=set)   # tags that need a combo mark on the target
    gated: bool = False                            # needs a team-wide token state / every target meeting a condition

    @property
    def mean_dmg(self) -> float:
        return (self.dmg[0] + self.dmg[1]) / 2


@dataclass
class ActorCard:
    id: str
    hp: int
    speed: float
    size: int
    tags: set
    resist: dict
    skills: list
    turns: int = 1


def _side(list_name: str, friendly: bool) -> str:
    """Who an effect list lands on: self, allies or foes (of the performer)."""
    n = list_name
    if n.startswith("performer_team") or n.startswith("friendly_team"):
        return "allies"
    if n.startswith("enemy_team"):
        return "foes"
    if "to_performer" in n or n.startswith("performer"):
        return "self"
    return "allies" if friendly else "foes"


class Knowledge:
    """Skill and actor cards built from the game data, cached."""

    def __init__(self, db):
        self.db = db
        self._skills: dict[str, SkillCard | None] = {}
        self._actors: dict[str, ActorCard | None] = {}

    def skill(self, sid: str) -> SkillCard | None:
        if sid in self._skills:
            return self._skills[sid]
        info = json.loads(self.db.skill_info(sid) or "null")
        prof = json.loads(self.db.skill_profile(sid) or "null")
        if not info:
            self._skills[sid] = None
            return None
        c = SkillCard(sid, tuple(info["launch"]), tuple(info["target"]), bool(info["friendly"]), bool(info["multi"]),
                      tuple(info["damage"]), float((prof or {}).get("select_weight", 1.0)), selectable=bool(info["selectable"]),
                      gated=bool((prof or {}).get("all_targets_conditions"))
                      or any(cd.get("kind") == "token_amount" and cd.get("actor") in ("Monsters", "Party") for cd in (prof or {}).get("conditions") or []))
        if info["move"]:
            c.tags.add("move_self")
        if c.dmg[1] > 0 and not c.friendly:
            c.tags.add("attack")
        for lname, effs in ((prof or {}).get("lists") or {}).items():
            side = _side(lname, c.friendly)
            for e in effs:
                p = float(e.get("chance", 1.0))
                tok = (e.get("token_add") or [None])[0]
                sign = (e.get("token_add") or [None, 0, 0])[2] if len(e.get("token_add") or []) > 2 else 0
                if e.get("change_class") or e.get("change_mode"):
                    c.tags.add("transform")
                if side == "foes":
                    if e.get("buffs") or (tok and sign < 0 and tok not in CONTROL_TOKENS and tok not in MARK_TOKENS and tok != "weak"):
                        c.tags.add("debuff")
                    if (e.get("token_remove") or [None])[0] in POSITIVE_TOKENS:
                        c.tags.add("strip")
                    if (tok and sign == 0) or e.get("token_other"):
                        c.tags.add("special")
                    if tok in CONTROL_TOKENS:
                        c.tags.add(CONTROL_TOKENS[tok])
                        if str(e.get("id", "")).startswith("combo_"):
                            c.combo_only.add(CONTROL_TOKENS[tok])
                        else:
                            c.combo_only.discard(CONTROL_TOKENS[tok])
                    elif tok in MARK_TOKENS:
                        c.tags.add("mark")
                    elif tok == "weak":
                        c.tags.add("weak")
                    if e.get("dot_add") and e["dot_add"][2] in DOT_KINDS:
                        kind, turns, dmg = e["dot_add"][2], e["dot_add"][1], e["dot_add"][3]
                        c.tags.add(f"dot_{kind}")
                        c.dots[kind] = c.dots.get(kind, 0.0) + p * turns * dmg
                    if e.get("move_by"):
                        c.tags.add("displace")
                    if e.get("stress_damage"):
                        c.stress_dmg += p * e["stress_damage"]
                        c.tags.add("stress_attack")
                    if e.get("kill"):
                        c.tags.add("kill")
                else:
                    if e.get("heal_percent") or e.get("heal_amount") or (e.get("dot_add") and e["dot_add"][2] == "hot"):
                        c.tags.add("heal" if side == "allies" or c.friendly else "self_heal")
                        c.heal += p * (e.get("heal_percent") or e.get("heal_amount", 0) / 30.0 or 0.1)
                    if e.get("stress_heal"):
                        c.tags.add("stress_heal")
                        c.stress_heal += p * e["stress_heal"]
                    if e.get("dot_remove"):
                        c.tags.add("cleanse")
                    if tok in ("guard",):
                        c.tags.add("guard")
                    if tok in ("riposte",):
                        c.tags.add("riposte")
                    if tok in ("block", "block_plus", "dodge", "dodge_plus", "stealth", "deaths_door_armor"):
                        c.tags.add("protect")
                    if tok in ("strength", "crit", "speed") or e.get("buffs") or (tok and sign > 0 and tok not in POSITIVE_TOKENS):
                        c.tags.add("buff")
                    if (tok and sign == 0) or e.get("token_other"):
                        c.tags.add("special")
                    if e.get("dot_remove") is None and (e.get("token_remove") or [None])[0] in NEGATIVE_TOKENS:
                        c.tags.add("cleanse")
                    if e.get("move_by") and side == "self":
                        c.tags.add("move_self")
                    if e.get("kill") and side == "self":
                        c.tags.add("self_destruct")
                if e.get("summon"):
                    c.tags.add("summon")
        self._skills[sid] = c
        return c

    def actor(self, aid: str) -> ActorCard | None:
        base = aid.removesuffix("_corpse")
        if base in self._actors:
            return self._actors[base]
        info = json.loads(self.db.actor_info(base) or "null")
        card = None
        if info:
            card = ActorCard(base, int(info["hp"]), float(info["speed"]), int(info["size"]), set(info["tags"]),
                             dict(info["resist"]), list(info["skills"]), int(info.get("turns") or 1))
        self._actors[base] = card
        return card

    def is_shield(self, aid: str) -> bool:
        """A unit with no skills of its own (book stacks, barricade covers): it does nothing,
        and the boss can make more of it."""
        a = self.actor(aid)
        return a is not None and not any(self.skill(s) is not None and self.skill(s).selectable for s in a.skills)


# ------------------------------------------------------------------ situation


def _fighters(st, team):
    return [a for a in st["actors"] if a["team"] == team and a["alive"] and not a["corpse"] and a["rank"]]


POTENTIAL = 0.4   # weight of what an enemy could do after moving to another rank
GATED_W = 0.25    # weight of a skill gated on every target meeting a condition
STRESS_THREAT = 2.0  # a stress point counts as this much damage in the threat score
STRESS_MAX = 10      # hero stress bar (meltdown at 10)


def threat_of(k: Knowledge, unit: dict, hero_ranks: set) -> dict:
    """Estimate current threat and discount attacks that require repositioning."""
    a = k.actor(unit["id"])
    if a is None:
        return {"dmg": 0.0, "stress": 0.0, "reach": set(), "flags": set(), "threat": 0.0, "potential": 0.0}
    now, later = [], []
    for sid in a.skills:
        c = k.skill(sid)
        if c is None or not c.selectable:
            continue
        reach = set(c.target) & hero_ranks if not c.friendly else set()
        if not c.friendly and not reach and c.target:
            continue
        hits = len(reach) if c.multi else 1
        # Discount abilities that require a team-wide condition.
        wgt = max(c.weight, 0.01) * (GATED_W if c.gated else 1.0)
        row = (wgt, hits * (c.mean_dmg + sum(c.dots.values())), hits * c.stress_dmg, c, reach)
        (now if (not c.launch or unit["rank"] in c.launch) else later).append(row)

    def score(rows):
        tw = sum(r[0] for r in rows) or 1.0
        dmg = sum(r[0] * r[1] for r in rows) / tw * max(1, a.turns)
        stress = sum(r[0] * r[2] for r in rows) / tw
        flags = {f for r in rows for f in ("stun", "blind", "heal", "summon", "kill", "self_destruct", "transform", "special") if f in r[3].tags}
        if any(r[3].friendly and "buff" in r[3].tags for r in rows):
            flags.add("buffer")
        if stress >= 0.4:
            flags.add("stress")
        # One stress point is 10% of a hero's stress bar (max 10), one HP about 3% of its HP:
        t = (dmg + STRESS_THREAT * stress + 3.0 * ("heal" in flags) + 4.0 * ("summon" in flags) + 2.5 * ("stun" in flags)
             + 6.0 * ("kill" in flags) + 3.0 * ("self_destruct" in flags) + 1.5 * ("buffer" in flags)
             + 1.5 * ("transform" in flags) + 1.0 * ("special" in flags))
        return dmg, stress, flags, t

    d, sv, fl, t = score(now)
    _d2, _s2, fl2, t2 = score(later) if later else (0.0, 0.0, set(), 0.0)
    return {"dmg": d, "stress": sv, "reach": set().union(*(r[4] for r in now)) if now else set(),
            "flags": fl | fl2, "threat": t + POTENTIAL * t2, "potential": t2}


@dataclass
class Situation:
    st: dict
    me: dict
    heroes: list
    foes: list
    threats: dict           # enemy index -> threat_of(...)
    max_threat: float
    next_enemies: list      # enemy indices still to act this round, in order
    usable: dict            # hero index -> (usable now, best possible, total)
    est_rounds: float       # rough rounds left
    key: int | None
    recovery: bool          # end-of-battle recovery conditions hold
    last_enemy: int | None
    finish: bool = False
    pre_boss_recovery: bool = False


def _usable(k: Knowledge, hero: dict, rank: int, foe_ranks: set) -> int:
    n = 0
    for sid in hero["skills"]:
        if sid.startswith("pass_"):
            continue
        c = k.skill(sid)
        if c is None or not c.selectable or c.tags == {"move_self"}:
            continue
        if c.launch and rank not in c.launch:
            continue
        if not c.friendly and c.target and not set(c.target) & foe_ranks:
            continue
        n += 1
    return n


def situation(k: Knowledge, st: dict, memory: dict | None = None, style: Style | None = None,
              *, pre_boss=False, finish_recovery=False) -> Situation:
    me = st["actors"][st["current"]]
    heroes = _fighters(st, "heroes")
    foes = _fighters(st, "enemies")
    hero_ranks = {r for h in heroes for r in range(h["rank"], h["rank"] + int(h.get("size") or 1))}
    foe_ranks = {r for f in foes for r in range(f["rank"], f["rank"] + int(f.get("size") or 1))}
    threats = {f["index"]: threat_of(k, f, hero_ranks) for f in foes}
    max_t = max((t["threat"] for t in threats.values()), default=0.0)
    queue = st.get("queue") or []
    nxt = [i for i in queue if st["actors"][i]["team"] == "enemies" and st["actors"][i]["alive"] and not st["actors"][i]["corpse"]]
    usable = {}
    for h in heroes:
        tot = sum(not sid.startswith("pass_") and (card := k.skill(sid)) is not None
                  and card.selectable and card.tags != {"move_self"} for sid in h["skills"])
        now = _usable(k, h, h["rank"], foe_ranks)
        best = max(_usable(k, h, r, foe_ranks) for r in range(1, 5))
        usable[h["index"]] = (now, best, max(1, tot))
    # Rough battle length: enemy HP / the party's mean damage per round.
    party_dmg = 0.0
    for h in heroes:
        ds = [k.skill(s).mean_dmg for s in h["skills"] if k.skill(s) and "attack" in k.skill(s).tags]
        party_dmg += max(ds) * 0.75 if ds else 0.0
    real_foes = [f for f in foes if not k.is_shield(f["id"])]
    est = sum(f["hp"] for f in real_foes) / max(1.0, party_dmg)
    key = max(foes, key=lambda f: f["max_hp"])["index"] if foes else None
    # End-of-battle recovery: one enemy left, low threat, the party is not at full health.
    recovery, last = False, None
    s = style or STYLES[DEFAULT_STYLE]
    threatening = [f for f in foes if threats[f["index"]]["threat"] > 0.0 or not k.is_shield(f["id"])]
    pre_boss_recovery = False
    if s.recover and len(threatening) == 1 and heroes:
        f = threatening[0]
        t = threats[f["index"]]
        low = min(heroes, key=lambda h: h["hp"])
        door = any(h["deaths_door"] for h in heroes)
        # Using maximum HP keeps threat independent of the current injury.
        hp_for_threat = max(1, low["max_hp"]) if FINISH_HEAL or finish_recovery else low["hp"]
        dangerous_skills = {"summon", "heal", "kill", "stun"}
        if finish_recovery:
            dangerous_skills |= {"special", "transform", "self_destruct"}
            hp_goal = 0.95 if pre_boss else 0.85
            need = any(h["hp"] < hp_goal * h["max_hp"] or h["stress"] > 4 for h in heroes)
        else:
            deficit = (sum(1 - h["hp"] / max(1, h["max_hp"]) for h in heroes)
                       + sum(h["stress"] for h in heroes) / RECOVER_STRESS_DIV)
            if STRESS_CARE:
                deficit += sum(max(0, h["stress"] - HOLD_STRESS + 1) for h in heroes) / 3.0
            need = deficit > 0.15
        door_ok = not door or (FINISH_HEAL and not finish_recovery)
        suitable = t["dmg"] <= 0.25 * hp_for_threat and not t["flags"] & dangerous_skills and door_ok
        rounds_used = 0
        if memory is not None and (not finish_recovery or suitable and need):
            rounds_used = st["round"] - memory.setdefault("recover_start", st["round"])
        if finish_recovery:
            # Consider direct recovery through the safety filter, without rewarding stalling.
            pre_boss_recovery = pre_boss and need and not suitable
        if suitable and need and rounds_used < s.recover_rounds:
            recovery, last = True, f["index"]
    elif memory is not None:
        memory.pop("recover_start", None)
    finish = False
    if FINISH_HEAL and heroes and 1 <= len(threatening) <= 2:
        low = min(heroes, key=lambda h: h["hp"])
        dmg = sum(threats[f["index"]]["dmg"] for f in threatening)
        finish = (dmg <= FINISH_DMG_FRAC * max(1, low["max_hp"])
                  and not any(threats[f["index"]]["flags"] & ({"summon", "heal"} if len(threatening) > 1 else {"summon"})
                              for f in threatening))  # a lone enemy healing itself (death's port evangelist) is fine
    return Situation(st, me, heroes, foes, threats, max_t, nxt, usable, est, key, recovery, last, finish,
                     pre_boss_recovery)


# ------------------------------------------------------------------ measuring an action


def measure(battle, act, n: int = 4, seed: int = 0) -> dict:
    """Mean effect of the current unit's action, from `n` simulator samples: per actor index
    {dhp, dstress, killed, rank, new_tokens{}, new_dots{kind}, dots_removed, lost{token: p} (when any)}."""
    st0 = json.loads(battle.state_json())
    acc: dict = {}
    try:
        outs = battle.probe_states(int(act[0]), int(act[1]), n, seed)
    except Exception:  # noqa: BLE001 - items / passes cannot be probed
        return {}
    for o in outs:
        st1 = json.loads(o)
        for a0, a1 in zip(st0["actors"], st1["actors"]):
            r = acc.setdefault(a0["index"], {"dhp": 0.0, "dstress": 0.0, "killed": 0.0, "rank": 0.0, "tokens": {}, "dots": {},
                                            "dots_removed": 0.0, "rank0": a0["rank"]})
            r["dhp"] += (a1["hp"] - a0["hp"]) / n
            r["dstress"] += (a1["stress"] - a0["stress"]) / n
            dead0 = not a0["alive"] or a0["corpse"]
            r["killed"] += (not dead0 and (not a1["alive"] or a1["corpse"])) / n
            r["rank"] += (a1["rank"] or 0) / n
            for t, v in a1["tokens"].items():
                if v > a0["tokens"].get(t, 0):
                    r["tokens"][t] = r["tokens"].get(t, 0.0) + 1.0 / n
            for t, v in a0["tokens"].items():
                if v > 0 and not a1["tokens"].get(t, 0):
                    lost = r.setdefault("lost", {})
                    lost[t] = lost.get(t, 0.0) + 1.0 / n
            k0 = {d[0] for d in a0["dots"]}
            for d in a1["dots"]:
                if d[0] not in k0:
                    r["dots"][d[0]] = r["dots"].get(d[0], 0.0) + 1.0 / n
            if len(a1["dots"]) < len(a0["dots"]):
                r["dots_removed"] += 1.0 / n
    return acc


def _dot_kind(dot_id: str) -> str | None:
    for kd in DOT_KINDS:
        if kd in dot_id:
            return kd
    return None


# ------------------------------------------------------------------ rules

B_FORMATION = 0.05
KEEP_DROPS = ("threat", "plan_focus", "dot", "finish")
KEEP_DROP = os.environ.get("DD2_BOSS_FOCUS_FIX", "1") != "0"
B_THREAT = 0.03
B_FINISH = 0.04
B_SHIELD = -0.03
B_PLAN = 0.02
B_STUN = 0.04
B_BLIND = 0.03
B_DAZE = 0.015
B_DOT = 0.03
B_RESCUE = 0.06
B_STRESS = float(os.environ.get("DD2_B_STRESS", 0.05))
B_STRESS_SRC = float(os.environ.get("DD2_B_STRESS_SRC", 0.03))
STRESS_HIGH = float(os.environ.get("DD2_STRESS_HIGH", 5))      # a hero at this stress gets stress-heal priority ...
_dt = os.environ.get("DD2_DOOR_TIE", "0.05")
DOOR_TIE = float(_dt) if _dt not in ("", "off") else None
B_STRESS_MID = float(os.environ.get("DD2_B_STRESS_MID", 0.06))
STRESS_DANGER = float(os.environ.get("DD2_STRESS_DANGER", 8))  # ... and at this one the same priority as death's door
RECOVER_STRESS_DIV = float(os.environ.get("DD2_RECOVER_STRESS_DIV", 20.0))  # stress part of the recovery need
B_GUARD = 0.04
B_RECOVER = 0.06
B_RECOVER_HIT = -0.04
# Give support actions extra weight only inside the survival tolerance.
ROLE_DUTY = os.environ.get("DD2_ROLE_DUTY", "1") not in ("", "0", "off")
B_DUTY = float(os.environ.get("DD2_B_DUTY", 0.08))
DUTY_DEATH_TIE = float(os.environ.get("DD2_DUTY_DEATH_TIE", 0.03))
DUTY_CLEAN_TIE = float(os.environ.get("DD2_DUTY_CLEAN_TIE", 0.03))
HOLD_HP_LINE = float(os.environ.get("DD2_HOLD_HP", 0.4))  # the per-round HP line (same env as the sim's)


@dataclass
class Hit:
    rule: str
    bonus: float
    reason: str


def evaluate(battle, k: Knowledge, plan=None, memory: dict | None = None, style: Style | None = None,
             acts=None, samples: int = 4, seed: int = 0, boss=None, *, pre_boss=False,
             finish_recovery=False) -> tuple[dict, Situation]:
    """Rule bonuses for the current hero's actions: {act: [Hit]} and the situation.
    `boss`: a `bossplan.BossTactic` (boss fights): adds the boss rules (`bossplan.boss_hits`)."""
    s = style or STYLES[DEFAULT_STYLE]
    st = json.loads(battle.state_json())
    sit = situation(k, st, memory, s, pre_boss=pre_boss, finish_recovery=finish_recovery)
    me = sit.me
    acts = [tuple(a) for a in (acts if acts is not None else battle.legal_actions()) if a[0] < 128]
    out: dict = {}
    foes = {f["index"]: f for f in sit.foes}
    heroes = {h["index"]: h for h in sit.heroes}
    tmax = max(sit.max_threat, 1e-6)
    hero_ranks_reached = {}
    for f in sit.foes:
        for r in sit.threats[f["index"]]["reach"]:
            hero_ranks_reached[r] = hero_ranks_reached.get(r, 0.0) + sit.threats[f["index"]]["dmg"]
    # Focus: the plan's first living focus enemy.
    plan_target = None
    if plan is not None:
        for fid, *_ in getattr(plan, "focus", []) or []:
            m = [f for f in sit.foes if f["id"].split("_ignited")[0] == str(fid).split("_ignited")[0]]
            if m:
                plan_target = m[0]["index"]
                break
    reachable_threats = set()
    misplaced = {i: u for i, u in sit.usable.items() if u[0] < 0.5 * u[2] and u[1] > u[0]}
    # Party stress pressure (0 below STRESS_HIGH-ish, 1 at a hero near meltdown).
    max_stress = max((h["stress"] for h in sit.heroes), default=0)
    mean_stress = sum(h["stress"] for h in sit.heroes) / max(1, len(sit.heroes))
    press = max(0.0, min(1.0, max((max_stress - 3) / 5, (mean_stress - 2) / 5)))
    for act in acts:
        sk, tgt = act
        sid = me["skills"][sk] if sk < len(me["skills"]) else None
        c = k.skill(sid) if sid else None
        if c is None:
            continue
        if tgt in foes and sit.threats[tgt]["threat"] > 0:
            reachable_threats.add(tgt)
    for act in acts:
        sk, tgt = act
        sid = me["skills"][sk] if sk < len(me["skills"]) else None
        c = k.skill(sid) if sid else None
        if c is None:
            continue
        hits: list[Hit] = []
        eff = measure(battle, act, samples, seed)
        t = st["actors"][tgt]
        # --- formation: party skill usability before / after (measured ranks)
        moved = any(abs(e["rank"] - (e["rank0"] or 0)) > 0.4 for i, e in eff.items() if i in heroes)
        if moved:
            before = sum(u[0] / u[2] for u in sit.usable.values())
            after = 0.0
            foe_ranks = {f["rank"] for f in sit.foes}
            for i, h in heroes.items():
                r = round(eff.get(i, {}).get("rank", h["rank"])) or h["rank"]
                after += _usable(k, h, r, foe_ranks) / sit.usable[i][2]
            d = after - before
            if d > 0.2 and misplaced:
                names = "、".join(heroes[i]["id"] for i in misplaced)
                hits.append(Hit("formation", B_FORMATION * min(1.0, d), f"阵型被打乱（{names} 一半以上技能用不了），用 {sid} 调整站位"))
            elif d >= 0.19 and sid.endswith("_move"):
                hits.append(Hit("formation_access", 0.0, f"{sid} 改善队伍的技能可用性"))
            elif d < -0.2:
                hits.append(Hit("formation_break", -B_FORMATION * min(1.0, -d), f"{sid} 会让我方站位变差，可用技能减少"))
        # --- threat focus, finishers, shields (offensive actions on an enemy)
        if tgt in foes and not c.friendly:
            th = sit.threats[tgt]
            e = eff.get(tgt, {})
            share = th["threat"] / tmax
            if "attack" in c.tags and share > 0:
                fl = "、".join({"heal": "治疗", "summon": "召唤", "stun": "眩晕", "kill": "秒杀", "self_destruct": "自爆", "stress": "打压力", "buffer": "给队友上增益", "transform": "变身", "special": "特殊机制"}[x] for x in sorted(th["flags"]) if x in ("heal", "summon", "stun", "kill", "self_destruct", "stress", "buffer", "transform", "special"))
                hits.append(Hit("threat", B_THREAT * share, f"{t['id']} 威胁 {th['threat']:.1f}（每回合约 {th['dmg']:.1f} 伤害{'，会' + fl if fl else ''}），排第 {1 + sorted((x['threat'] for x in sit.threats.values()), reverse=True).index(th['threat'])}"))
            if e.get("killed", 0) > 0.2 and share > 0:
                hits.append(Hit("finish", B_FINISH * e["killed"] * (0.5 + share), f"能补刀击杀 {t['id']}（{e['killed']:.0%}）"))
            if k.is_shield(t["id"]) and reachable_threats - {tgt}:
                hits.append(Hit("shield", B_SHIELD, f"{t['id']} 不会行动且会被刷新，先打有威胁的敌人"))
            if plan_target is not None and tgt == plan_target and "attack" in c.tags:
                hits.append(Hit("plan_focus", B_PLAN, f"开打前计划：集火 {t['id']}"))
            # --- control
            if "stun" in c.tags and e.get("tokens", {}).get("stun", 0) > 0 and not t["tokens"].get("stun") and e.get("killed", 0) < 0.5:
                soon = 1.5 if sit.next_enemies and sit.next_enemies[0] == tgt else (1.2 if tgt in sit.next_enemies else 1.0)
                hits.append(Hit("stun", B_STUN * share * soon * e["tokens"]["stun"],
                                f"眩晕 {t['id']}{'（它马上行动）' if soon > 1.4 else ''}，威胁 {th['threat']:.1f}"))
            if "blind" in c.tags and not t["tokens"].get("blind"):
                dshare = th["dmg"] / max(1e-6, max(x["dmg"] for x in sit.threats.values()))
                got = max([v for kk, v in e.get("tokens", {}).items() if kk == "blind"] + [0.0])
                if got > 0:
                    hits.append(Hit("blind", B_BLIND * dshare * got, f"致盲高伤害的 {t['id']}（每回合约 {th['dmg']:.1f}）"))
                # multi-target blind: the other targets count too
                for j, ej in eff.items():
                    if j != tgt and j in foes and ej.get("tokens", {}).get("blind", 0) > 0 and not st["actors"][j]["tokens"].get("blind"):
                        dj = sit.threats[j]["dmg"] / max(1e-6, max(x["dmg"] for x in sit.threats.values()))
                        hits.append(Hit("blind", B_BLIND * dj * ej["tokens"]["blind"] * 0.7, f"同时致盲 {st['actors'][j]['id']}"))
            # --- stress control: the party's stress is high -> hit / control the stress dealers
            if th["stress"] > 0 and press > 0 and (("attack" in c.tags and e.get("dhp", 0) < 0)
                                                    or any(e.get("tokens", {}).get(x, 0) > 0 for x in ("stun", "blind", "daze"))):
                sshare = th["stress"] / max(1e-6, max(x["stress"] for x in sit.threats.values()))
                ctl = 1.5 if any(e.get("tokens", {}).get(x, 0) > 0 for x in ("stun", "blind")) else 1.0
                hits.append(Hit("stress_source", B_STRESS_SRC * sshare * press * ctl * (1.0 + e.get("killed", 0.0)),
                                f"全队压力高（最高 {max_stress}），{t['id']} 每回合约 {th['stress']:.1f} 压力伤害，"
                                + ("先控制它" if ctl > 1 else "优先打它")))
            if "daze" in c.tags and e.get("tokens", {}).get("daze", 0) > 0 and not t["tokens"].get("daze"):
                hits.append(Hit("daze", B_DAZE * share, f"使 {t['id']} 恍惚"))
            # --- status: DoTs when the fight will be long, by the enemy's resistance
            if c.dots and sit.est_rounds >= 2.5:
                a = k.actor(t["id"])
                for kind, total in c.dots.items():
                    res = (a.resist.get(kind, 0.0) if a else 0.0)
                    if res >= 1.0:
                        continue
                    applied = sum(v for d, v in e.get("dots", {}).items() if _dot_kind(d) == kind)
                    if any(_dot_kind(d[0]) == kind for d in t["dots"]) or applied <= 0:
                        continue
                    if t["hp"] <= c.mean_dmg * 1.5 or e.get("killed", 0) > 0.3:
                        continue  # about to die: a DoT is wasted
                    hits.append(Hit("dot", B_DOT * applied * (1 - res) * min(1.0, total / max(1, t["hp"]) * 2),
                                    f"预计还要打 {sit.est_rounds:.1f} 回合，给 {t['id']} 挂{ {'bleed': '流血', 'blight': '腐蚀', 'burn': '燃烧'}[kind]}（抗性 {res:.0%}）"))
            elif c.dots and t["hp"] <= c.mean_dmg * 1.5:
                hits.append(Hit("dot_waste", -B_DOT * 0.5, f"{t['id']} 快死了，持续伤害浪费"))
        # --- rescue: heal / cleanse heroes in danger (measured hp gain / DoTs removed)
        for i, h in heroes.items():
            e = eff.get(i)
            if not e:
                continue
            frac = h["hp"] / max(1, h["max_hp"])
            danger = h["deaths_door"] or frac < 0.35
            dots = len(h["dots"])
            if danger and e["dhp"] > 0:
                rs = "在死门" if h["deaths_door"] else f"血量 {frac:.0%}"
                hits.append(Hit("rescue_heal", B_RESCUE * min(1.0, e["dhp"] / max(1, h["max_hp"]) * 3) * (1.5 if dots else 1.0),
                                f"{h['id']} {rs}{'，身上有持续伤害' if dots else ''}，优先治疗"))
            if dots and e["dots_removed"] > 0 and (danger or frac < 0.6):
                hits.append(Hit("rescue_cleanse", B_RESCUE * 0.8 * e["dots_removed"], f"解除 {h['id']} 身上的持续伤害（{dots} 个）"))
            if h["stress"] >= STRESS_HIGH and e["dstress"] < 0:
                relief = min(1.0, -e["dstress"] / 3)
                if h["stress"] >= STRESS_DANGER:
                    hits.append(Hit("stress_rescue", B_RESCUE * relief,
                                    f"{h['id']} 压力 {h['stress']}，再加 {STRESS_MAX - h['stress']} 点就崩溃，优先降压"))
                elif h["stress"] > STRESS_HIGH and B_STRESS_MID > 0:
                    hits.append(Hit("stress_mid", B_STRESS_MID * relief, f"{h['id']} 压力 {h['stress']}（高于 {STRESS_HIGH:g}），要减压"))
                else:
                    hits.append(Hit("stress", B_STRESS * relief * (h["stress"] / STRESS_MAX), f"{h['id']} 压力 {h['stress']}，降压"))
        if ROLE_DUTY:
            hits += duty_hits(k, me, heroes, eff)
        # --- guard the hero most likely to die
        if "guard" in c.tags and tgt in heroes and tgt != me["index"]:
            h = heroes[tgt]
            inc = sum(v for r, v in hero_ranks_reached.items() if h["rank"] <= r < h["rank"] + int(h.get("size") or 1))
            risk = inc / max(1, h["hp"])
            if h["tokens"].get("guarded") or h["tokens"].get("guard"):
                pass
            elif risk > 0.15:
                tag = "（计划的守护对象）" if plan is not None and getattr(plan, "guard_target", None) == h["id"] else ""
                hits.append(Hit("guard", B_GUARD * min(1.0, risk) + (B_PLAN if tag else 0.0),
                                f"守护 {h['id']}：受到威胁 {inc:.1f}，血量 {h['hp']}{tag}"))
        # --- end-of-battle recovery
        if sit.recovery or sit.pre_boss_recovery:
            # (with stress care a stress point relieved on a hero at the line weighs
            # as much as 1/3 of a hero's HP bar, else 1/5)
            gain = sum(max(0.0, e["dhp"]) / max(1, heroes[i]["max_hp"]) for i, e in eff.items() if i in heroes) \
                + sum(max(0.0, -e["dstress"]) / (3.0 if STRESS_CARE and heroes[i]["stress"] >= HOLD_STRESS else 5.0)
                      for i, e in eff.items() if i in heroes)
            if gain > 0.02 and (not finish_recovery or c.tags & {"heal", "self_heal", "stress_heal"}):
                reason = "巢穴下一战是首领，比较补刀和直接恢复的风险" if sit.pre_boss_recovery else "只剩一个低威胁敌人，优先回复血量和压力"
                hits.append(Hit("recover", B_RECOVER * min(1.0, gain * 3), reason))
            elif (not finish_recovery and sit.recovery and tgt == sit.last_enemy and eff.get(tgt, {}).get("dhp", 0) < 0
                  and not (FINISH_HEAL and any(h["deaths_door"] for h in sit.heroes))):
                hits.append(Hit("recover_wait", B_RECOVER_HIT * (0.5 if eff.get(tgt, {}).get("killed", 0) < 0.5 else 1.0),
                                "收尾阶段：先回复，暂不击杀最后一个敌人"))
        if boss is not None:
            from .bossplan import boss_hits

            hits += boss_hits(boss, st, act, eff, c)
            # Generic focus bonuses must not cancel the incentive to keep this enemy alive.
            if KEEP_DROP and tgt in foes and st["actors"][tgt]["id"] in boss.spec.get("keep", {}):
                hits = [h for h in hits if h.rule not in KEEP_DROPS]
        hits = [h for h in hits if abs(h.bonus) > 1e-4 and h.rule not in _RULES_OFF]
        if hits:
            out[act] = hits
    return out, sit


def kit_roles(k: Knowledge, hero: dict) -> set:
    """Infer support roles from equipped skill tags."""
    out = set()
    for sid in hero.get("skills") or []:
        c = k.skill(sid)
        if c is None or not c.selectable:
            continue
        if "heal" in c.tags:
            out.add("healer")
        if "stress_heal" in c.tags and (c.friendly or c.multi):
            out.add("relief")
    return out


def needs(hero: dict) -> set:
    """Identify urgent healing and stress relief needs."""
    out = set()
    if hero.get("deaths_door") or hero["hp"] / max(1, hero["max_hp"]) < HOLD_HP_LINE:
        out.add("heal")
    if hero.get("stress", 0) >= HOLD_STRESS:
        out.add("relief")
    return out


def duty_hits(k: Knowledge, me: dict, heroes: dict, eff: dict) -> list:
    """Reward effective care by a hero equipped for that role."""
    roles = kit_roles(k, me)
    out = []
    if "healer" in roles:
        got = [(h, eff[i]["dhp"]) for i, h in heroes.items() if i in eff and "heal" in needs(h) and eff[i]["dhp"] > 0]
        if got:
            h, d = max(got, key=lambda x: x[1] / max(1, x[0]["max_hp"]))
            out.append(Hit("duty_heal", B_DUTY * min(1.0, 0.5 + 2 * d / max(1, h["max_hp"])),
                           f"治疗手履职：{h['id']} 血量 {h['hp']}/{h['max_hp']} 低于 {HOLD_HP_LINE:.0%} 线，先治疗"))
    if "relief" in roles:
        got = [(h, -eff[i]["dstress"]) for i, h in heroes.items() if i in eff and "relief" in needs(h) and eff[i]["dstress"] < 0]
        if got:
            tot = sum(d for _, d in got)
            h = max(got, key=lambda x: x[0]["stress"])[0]
            out.append(Hit("duty_relief", B_DUTY * min(1.0, 0.5 + tot / 4),
                           f"减压手履职：{h['id']} 压力 {h['stress']}（≥{HOLD_STRESS}），先减压"))
    return out


def care_actions(k: Knowledge, st: dict, acts) -> list:
    """Return actions that can help an at-risk ally, most urgent first."""
    me = st["actors"][st["current"]]
    heroes = [h for h in _fighters(st, "heroes")]
    out, seen = [], set()
    urgent = sorted(heroes, key=lambda h: (-(h.get("deaths_door") or 0), h["hp"] / max(1, h["max_hp"]) - h.get("stress", 0) / 10))
    for h in urgent:
        for need in sorted(needs(h)):
            want = {"relief": {"stress_heal"}, "heal": {"heal", "self_heal", "guard"}}[need]
            for act in acts:
                sk, tgt = act
                if sk >= len(me["skills"]) or tuple(act) in seen:
                    continue
                c = k.skill(me["skills"][sk])
                if c is None or not (c.tags & want):
                    continue
                if "self_heal" in (c.tags & want) and h["index"] != me["index"]:
                    continue
                if tgt != h["index"] and not (c.multi and c.friendly and st["actors"][tgt]["team"] == "heroes"):
                    continue
                seen.add(tuple(act))
                out.append((tuple(act), h["index"], need))
    return out


def bonus_of(hits: list[Hit] | None) -> float:
    return sum(h.bonus for h in hits or [])


# ------------------------------------------------------------------ choosing

RULE_DEATH_TIE = 0.02   # rules decide only among candidates this close to the fewest deaths ...
RULE_CLEAN_TIE = 0.01   # ... and to the best P(clean win)
import os as _os

_RULES_OFF = set(filter(None, _os.environ.get("DD2_RULES_OFF", "").split(",")))
EXTRA_RULES = {"formation", "rescue_heal", "rescue_cleanse", "stress_rescue", "guard", "recover", "boss_retract",
               "duty_heal", "duty_relief"}
BOSS_DMG_W = 0.3  # boss fights: value of the boss tactic's focus damage (fraction of their hp) in the pick
REFINE_K = 3     # finalists that get fresh rollouts ...
REFINE_N = 200   # ... this many each (DD2_REFINE=0: off)
RULE_EXTRA = int(_os.environ.get("DD2_RULE_EXTRA", "3"))   # rollout the best rule-favoured actions that are not among the heuristic's top


# About one standard error for a difference near 50% with 600 independent samples per
# option even when paired samples are unavailable.
CLEAR_WIN_TIE = 0.02


def clear_order(rows):
    """Return the win-rate tie group and its preferred row, using clean wins inside the band."""
    best_win = max(st["win"] for _, st in rows)
    if best_win == 0 and any("phase_progress" in st for _, st in rows):
        ranked = sorted(rows, key=phase_order, reverse=True)
        return ranked, ranked[0]
    tied = [r for r in rows if r[1]["win"] >= best_win - CLEAR_WIN_TIE - 1e-9]
    return tied, max(tied, key=lambda r: (r[1]["clean"], r[1]["win"]))


def phase_order(row):
    stats = row[1]
    return (stats.get("phase_progress", 0.0), -stats["deaths"],
            -stats["deaths_door"], stats["hp"], -stats.get("stress", 0.0))


def finalist_actions(rows, best, ranked):
    """Independently recheck the current preference and the two survival leaders."""
    top_win = max(rows, key=lambda r: (r[1]["win"], r[1]["clean"]))
    top_clean = max(rows, key=lambda r: (r[1]["clean"], r[1]["win"], -r[1]["deaths"]))
    fin = list(dict.fromkeys((best, top_win[0], top_clean[0])))
    fin += [a for a, _ in ranked if a not in fin][:REFINE_K - len(fin)]
    return fin


def _choose_clear(battle, scored, weights, seed, rollout, n):
    from .combat_policy import usable_rollouts

    acts = [a for a, _ in scored]
    if not acts:
        return None
    table = dict(zip(acts, rollout(battle, acts, weights, seed, n)))
    finalists = [(a, st) for a, st in table.items() if usable_rollouts(st)]
    if not finalists:
        return None
    refine = int(os.environ.get("DD2_REFINE", REFINE_N))
    if refine > 0 and len(finalists) > 1:
        _, tied_best = clear_order(finalists)
        zero_win = not any(st["win"] for _, st in finalists)
        ranked = sorted(finalists, key=phase_order if zero_win else lambda r: (r[1]["win"], r[1]["clean"]),
                        reverse=True)
        fin = finalist_actions(finalists, tied_best[0], ranked)
        fresh = list(zip(fin, rollout(battle, fin, weights, (seed ^ 0x5BD1E995) & 0xFFFFFFFF, refine)))
        validated = [(a, st) for a, st in fresh if usable_rollouts(st)]
        if len(validated) >= 2:
            finalists = validated
            table.update(finalists)
    tied, (act, stats) = clear_order(finalists)
    tied_acts = {a for a, _ in tied}
    return act, stats, [], {
        "mode": "phase_progress" if not any(st["win"] for _, st in finalists) else "clear",
        "style": "clear", "safe": len(tied), "candidates": len(acts),
        "rules": [], "value": stats["win"] or stats.get("phase_progress", 0.0),
        "hold_line": False, "care": [],
        "table": [(a, st, st["win"], a in tied_acts) for a, st in table.items()],
    }


def choose(battle, scored, weights, seed: int, k: Knowledge, style: Style | str | None = None, plan=None,
           memory: dict | None = None, rollout=None, top: int = 6, use_rules: bool = True, n: int | None = None,
           boss=None, reinforcement=False, clear_first=False, pre_boss=False):
    """Pick an action: rollouts for survival, then style value + rules.

    scored: the heuristic's [(act, score)] best first. Returns (act, stats, hits, info) with
    info = {"mode", "safe", "rules" [(rule, bonus, reason)], "candidates"}."""
    from .combat_policy import ROLLOUTS, rollout_stats, usable_rollouts

    if clear_first:
        return _choose_clear(battle, scored, weights, seed, rollout or rollout_stats, n or ROLLOUTS)

    s = STYLES[style] if isinstance(style, str) else (style or STYLES[DEFAULT_STYLE])
    import os

    if os.environ.get("DD2_RULE_W"):
        s = replace(s, rule_w=float(os.environ["DD2_RULE_W"]))
    if os.environ.get("DD2_RECOVER_ROUNDS"):
        r = int(os.environ["DD2_RECOVER_ROUNDS"])
        s = replace(s, recover=r > 0, recover_rounds=r)
    if reinforcement:
        s = replace(s, recover=False)
    rollout = rollout or rollout_stats
    hits_by_act: dict = {}
    _sit = None
    finish_recovery = boss is None and not reinforcement and os.environ.get("DD2_FINISH_RECOVERY", "1") != "0"
    if use_rules:
        hits_by_act, _sit = evaluate(battle, k, plan, memory, s, acts=[a for a, _ in scored], seed=seed,
                                     boss=boss, pre_boss=pre_boss, finish_recovery=finish_recovery)
    cands = [a for a, _ in scored[:top]]
    # Limit extra candidates to actions likely to be missed by single-step scoring.
    extra = sorted((a for a in hits_by_act if a not in cands
                    and any(h.rule in EXTRA_RULES and h.bonus > 0 for h in hits_by_act[a])),
                   key=lambda a: -bonus_of(hits_by_act[a]))[:RULE_EXTRA]
    cands += extra
    # Screen more moves near a risk threshold and validate on fresh samples.
    st0 = json.loads(battle.state_json())
    hold_on = HOLD_LINE and near_line(st0)
    care = []
    if STRESS_CARE or ROLE_DUTY:
        legal = {tuple(a) for a, _ in scored}
        care = [c for c in care_actions(k, st0, [a for a, _ in scored]) if c[0] in legal]
        cands += [a for a, _, _ in care if a not in cands][:4]
    if hold_on:
        cands += [a for a, _ in scored if a not in cands][:HOLD_MAX_CANDS - len(cands)]
    if boss is not None:
        cands += [a for a, _ in scored if a not in cands]
    if not cands:
        return None
    n = n or ROLLOUTS
    stats = rollout(battle, cands, weights, seed, n)
    screened = dict(zip(cands, stats))
    rows = [(a, st) for a, st in screened.items() if usable_rollouts(st)]
    if not rows:
        return None
    order = {a: i for i, a in enumerate(cands)}

    fin_on = not reinforcement and FINISH_HEAL and (FINISH_EVERYWHERE or (_sit is not None and _sit.finish))
    def val(st, hold=hold_on):
        value = style_value(st, s, fin_on, hold, reinforcement=reinforcement)
        if boss is None and not reinforcement and not fin_on:
            value -= FINISH_LOW_W * st.get("low_hp", 0.0) + FINISH_STRESS_W * st.get("stress_hi", 0.0)
        return value

    def total(r):
        # Boss fights: when every option ends the same way (often: everyone dies), the damage
        # the tactic's focus units take decides.
        bd = BOSS_DMG_W * r[1].get("boss_dmg", 0.0) if boss is not None else 0.0
        return val(r[1]) + bd + (s.rule_w * bonus_of(hits_by_act.get(r[0])) if use_rules else 0.0)

    # Let tactical bonuses break ties only among comparable party outcomes.
    band = float(os.environ.get("DD2_STATE_BAND", s.state_band))

    current = st0.get("current")
    skills = st0["actors"][current]["skills"] if current is not None else ()

    def manual_move(action):
        return action[0] < len(skills) and skills[action[0]].endswith("_move")

    def formation_preserving_effect(action):
        if action[0] >= len(skills) or manual_move(action):
            return None
        total = 0
        for raw in battle.probe_states(*action, 2, seed):
            after = json.loads(raw)["actors"]
            for before, unit in zip(st0["actors"], after):
                if before["team"] == "heroes":
                    if unit.get("rank") != before.get("rank"):
                        return None
                    total += unit["hp"] - before["hp"] + before["stress"] - unit["stress"]
                else:
                    total += before["hp"] - unit["hp"]
        return total

    def select(rows):
        if boss is not None and not any(st["win"] for _, st in rows) and any("phase_progress" in st for _, st in rows):
            ranked = sorted(rows, key=phase_order, reverse=True)
            return ranked, ranked, ranked[0], False
        safe = safe_set(rows, s)
        top_v = max(val(r[1]) for r in safe)
        pool = safe
        if use_rules:
            # Small survival penalties can accumulate over a long fight.
            # Restrict tie-breaking to moves that are close on both survival measures.
            least = min(r[1]["deaths"] for r in safe)
            top_c = max(r[1]["clean"] for r in safe)
            best_v = max(safe, key=lambda r: val(r[1]))
            if fin_on:
                # Restrict recovery choices to the tighter survival band.
                tight = [r for r in safe if r[1]["deaths"] <= least + RULE_DEATH_TIE
                         and r[1]["clean"] >= top_c - RULE_CLEAN_TIE] or safe
                top_v = max(val(r[1]) for r in tight)
                best_v = max(tight, key=lambda r: val(r[1]))
            pool = [r for r in safe if val(r[1]) >= top_v - band
                    and r[1]["deaths"] <= least + RULE_DEATH_TIE and r[1]["clean"] >= top_c - RULE_CLEAN_TIE] or [best_v]
            if ROLE_DUTY:
                pool += [r for r in safe if r not in pool and any(h.rule.startswith("duty_") for h in hits_by_act.get(r[0], []))
                         and r[1]["deaths"] <= least + DUTY_DEATH_TIE and r[1]["clean"] >= top_c - DUTY_CLEAN_TIE]
        if DOOR_TIE is not None and len(pool) > 1 and not fin_on:  # finishing phase: low_hp covers the door
            # Among the pool keep the options whose P(death's door) is within DOOR_TIE of the lowest.
            low = min(r[1]["deaths_door"] for r in pool)
            pool = [r for r in pool if r[1]["deaths_door"] <= low + DOOR_TIE]
        best = max(pool, key=lambda r: (round(total(r), 4), -order[r[0]]))
        if finish_recovery and _sit is not None and (_sit.recovery or _sit.pre_boss_recovery):
            def recovery_value(row):
                stats = row[1]
                return stats["hp"] - stats.get("low_hp", 0.0) - 0.6 * stats.get("stress", 0.0)

            # A weak enemy may be left alive only when rollouts project a better exit state.
            # For a dangerous enemy require an immediate heal or stress relief as well.
            recovery_pool = [
                r for r in pool if r[1]["clean"] >= best[1]["clean"] - 0.01
                and r[1]["deaths"] <= best[1]["deaths"] + 0.01
                and r[1]["deaths_door"] <= best[1]["deaths_door"]
                and (r[1].get("meltdown", 0) <= best[1].get("meltdown", 0))
                and (not _sit.pre_boss_recovery or any(h.rule == "recover" for h in hits_by_act.get(r[0], ())))
            ]
            candidate = max(recovery_pool, key=recovery_value, default=best)
            if recovery_value(candidate) > recovery_value(best) + 0.01:
                best = candidate
        kept_formation = False
        if (boss is None and not reinforcement and manual_move(best[0])
                and best[1]["win"] == best[1]["clean"] == 1
                and not any(hit.rule in ("formation", "formation_access") for hit in hits_by_act.get(best[0], ()))):
            useful = [
                row for row in safe if row[1]["win"] == row[1]["clean"] == 1
                and row[1]["deaths_door"] <= best[1]["deaths_door"]
                and row[1].get("meltdown", 0) <= best[1].get("meltdown", 0)
                and row[1].get("line_hp", 0) <= best[1].get("line_hp", 0) + DOM_EPS["line_hp"]
                # Line stress is in fractions of max stress. Treat one point as sampling noise
                # in an otherwise clean ordinary fight with practically equal exit condition.
                and row[1].get("line_stress", 0) <= best[1].get("line_stress", 0) + 0.10 + 1e-9
                and row[1]["hp"] >= best[1]["hp"] - band
                and row[1].get("low_hp", 0) <= best[1].get("low_hp", 0) + DOM_EPS["line_hp"]
                and row[1].get("stress", 0) <= best[1].get("stress", 0) + 0.05
                and row[1]["rounds"] <= best[1]["rounds"] + 0.25
            ]
            keeping_ranks = [(row, effect) for row in useful
                             if (effect := formation_preserving_effect(row[0])) is not None]
            if keeping_ranks:
                best, _ = max(keeping_ranks, key=lambda pair: (
                    pair[1], total(pair[0]), -pair[0][1]["rounds"], -order[pair[0][0]]))
                kept_formation = True
        return safe, pool, best, kept_formation

    safe, pool, best, kept_formation = select(rows)
    table = dict(rows)
    refine = int(os.environ.get("DD2_REFINE", REFINE_N))
    if refine > 0 and len(rows) > 1:
        # Adaptive search: the closest candidates get fresh, independent rollouts and are
        # compared on those only (the first estimates of the winners are biased upwards).
        zero_win = boss is not None and not any(st["win"] for _, st in rows)
        ranked = (sorted(safe, key=phase_order, reverse=True) if zero_win else
                  sorted(safe, key=lambda r: (-round(total(r), 4), order[r[0]])))
        remaining = sorted((r for r in rows if r not in ranked), key=lambda r: (
            -r[1]["clean"], r[1]["deaths"], -total(r)))
        fin = finalist_actions(rows, best[0], [*ranked, *remaining])
        if hold_on and getattr(rollout, "ledger", None) is None:
            # Recheck borderline defensive actions to reduce sampling bias.
            c_top = max(r[1]["clean"] for r in rows)
            near = [r for r in rows if r[1]["clean"] >= c_top - HOLD_BAND and r[0] not in fin]
            if near:
                fin.append(max(near, key=lambda r: (val(r[1]), -order[r[0]]))[0])
        if len(fin) > 1:
            fresh = rollout(battle, fin, weights, (seed ^ 0x5BD1E995) & 0xFFFFFFFF, refine)
            validated = [(a, st) for a, st in zip(fin, fresh) if usable_rollouts(st)]
            if len(validated) >= 2:
                rows = validated
                table.update(rows)
                safe, pool, best, kept_formation = select(rows)

    # Compare relief and dominant alternatives on fresh paired samples.
    ae_note = None
    phase_tiebreak = boss is not None and all(not st["win"] for _, st in rows)
    if (STRESS_FIRST or DOMINANCE) and len(table) > 1 and not phase_tiebreak and not getattr(rollout, "used_hybrid", False):
        ae = _ae_override(battle, weights, seed, rollout, best, table, hits_by_act, st0, s)
        if ae is not None:
            act2, st2, ae_note, fresh = ae
            table.update(fresh)
            kept_formation &= act2 == best[0]
            best = (act2, st2)
            hits_by_act.setdefault(act2, [])
            hits_by_act[act2] = hits_by_act[act2] + [Hit(ae_note[0], 0.0, ae_note[1])]
    hits = hits_by_act.get(best[0], [])
    if kept_formation:
        hits = [*hits, Hit("keep_formation", 0.0, "预计都能安全获胜，优先保留站位并推进战斗")]
    mode = "phase_progress" if phase_tiebreak else ("tactics" if use_rules else "style")
    if ae_note is not None:
        mode += f" ({ae_note[0]})"
    if not phase_tiebreak and best[0] != cands[0]:
        mode += " (rules)" if hits and bonus_of(hits) > 0 and max(val(r[1]) for r in safe) - val(best[1]) > 1e-9 else " (rollout)"
    info = {"mode": mode, "style": s.name, "safe": len(safe), "candidates": len(cands),
            "rules": [(h.rule, round(h.bonus, 3), h.reason) for h in hits],
            "value": round(best[1].get("phase_progress", 0.0) if phase_tiebreak else total(best), 3),
            "hold_line": hold_on, "care": [list(a) for a, _, _ in care],
            "table": [(a, st, round(total((a, st)), 3), a == best[0] or any(a == r[0] for r in safe)) for a, st in table.items()],
            "excluded": [(a, st) for a, st in screened.items() if not usable_rollouts(st)]}
    return best[0], best[1], hits, info


# Replace the leader only when another action remains competitive on all safety measures.
STRESS_FIRST = os.environ.get("DD2_STRESS_FIRST", "0") not in ("", "0", "off")
STRESS_FIRST_AT = int(os.environ.get("DD2_STRESS_FIRST_AT", 8))
STRESS_FIRST_CLEAN = float(os.environ.get("DD2_STRESS_FIRST_CLEAN", 0.05))
STRESS_FIRST_DEATHS = float(os.environ.get("DD2_STRESS_FIRST_DEATHS", 0.10))
DOMINANCE = os.environ.get("DD2_DOMINANCE", "1") not in ("", "0", "off")
DOM_MAX = 2
DOM_KEYS = (("clean", 1), ("deaths", -1), ("line_hp", -1), ("line_stress", -1))  # (stat, +1 = higher is better)
DOM_EPS = {"clean": 0.005, "deaths": 0.01, "line_hp": 0.03, "line_stress": 0.03}  # absolute, or 1% of the value
DOM_GAIN_CLEAN = float(os.environ.get("DD2_DOM_GAIN_CLEAN", 0.01))
DOM_GAIN_DEATHS = float(os.environ.get("DD2_DOM_GAIN_DEATHS", 0.02))
AE_CONFIRM_N = int(os.environ.get("DD2_AE_CONFIRM_N", 400))


def _not_worse(a: dict, b: dict, eps: bool = True) -> bool:
    """a is not worse than b on every DOM_KEYS stat (with the noise band when eps)."""
    for k, sgn in DOM_KEYS:
        tol = max(DOM_EPS[k], 0.01 * abs(b.get(k, 0.0))) if eps else 0.0
        if sgn * (a.get(k, 0.0) - b.get(k, 0.0)) < -tol:
            return False
    return True


def dominates(a: dict, b: dict, eps: bool = True) -> bool:
    """A beats B on all four (within the noise band) and clearly on survival."""
    if not _not_worse(a, b, eps):
        return False
    gain_c, gain_d = (DOM_GAIN_CLEAN, DOM_GAIN_DEATHS) if eps else (1e-9, 1e-9)
    return a["clean"] - b["clean"] >= gain_c or b["deaths"] - a["deaths"] >= gain_d


def _stressed(st0: dict) -> list:
    """Living heroes at STRESS_FIRST_AT+ stress, the flagellant excepted (overstress = toxic)."""
    return [a for a in st0.get("actors", []) if a["team"] == "heroes" and a["alive"] and not a["corpse"]
            and a.get("stress", 0) >= STRESS_FIRST_AT and not str(a["id"]).startswith("flagellant")]


def _relieves(hits: list | None, hid: str) -> bool:
    return any(h.rule == "stress_rescue" and h.reason.startswith(f"{hid} ") for h in hits or [])


def _ae_override(battle, weights, seed, rollout, best, table, hits_by_act, st0, s):
    """Return (act, stats, (rule, reason), {act: fresh stats}) or None (keep the pick)."""
    from .combat_policy import usable_rollouts

    pick = best[0]
    # Keep the independent confirmation inside the adaptive search budget.
    roll = getattr(rollout, "confirm", rollout)
    fresh_all = {}
    note = None
    cur = (pick, table[pick])
    if STRESS_FIRST:
        need = _stressed(st0)
        if any(_relieves(hits_by_act.get(pick), h["id"]) for h in need):
            need = []

        def top_relieved(a):
            return max((h["stress"] for h in need if _relieves(hits_by_act.get(a), h["id"])), default=0)

        rel = [a for a in table if a != pick and top_relieved(a) > 0]
        if need and rel:
            rel = sorted(rel, key=lambda a: (-top_relieved(a), -table[a]["clean"], table[a]["deaths"]))[:2]
            fin = [pick] + rel
            fresh = dict(zip(fin, roll(battle, fin, weights, (seed ^ 0x3AE51) & 0xFFFFFFFF, AE_CONFIRM_N)))
            if not all(usable_rollouts(st) for st in fresh.values()):
                return None
            fresh_all.update(fresh)
            p = fresh[pick]
            ok = [a for a in rel if fresh[a]["clean"] >= p["clean"] - STRESS_FIRST_CLEAN
                  and fresh[a]["deaths"] <= p["deaths"] + STRESS_FIRST_DEATHS]
            cur = (pick, p)
            if ok:
                a = max(ok, key=lambda x: (round(fresh[x]["clean"], 3), -fresh[x]["deaths"], -fresh[x]["line_stress"]))
                who = "、".join(f"{h['id']}（压力 {h['stress']}）" for h in need)
                note = ("stress_first", f"{who} 快崩溃，减压与原首选在复测里相差不超过 "
                        f"{STRESS_FIRST_CLEAN:g} 胜率 / {STRESS_FIRST_DEATHS:g} 阵亡，先减压")
                cur = (a, fresh[a])
    if DOMINANCE:
        base = table[cur[0]] if cur[0] not in fresh_all else fresh_all[cur[0]]
        doms = [a for a in table if a != cur[0] and dominates(table[a], base, eps=False)]
        if doms:
            doms = sorted(doms, key=lambda a: (-table[a]["clean"], table[a]["deaths"]))[:DOM_MAX]
            fin = [cur[0]] + doms
            fresh = dict(zip(fin, roll(battle, fin, weights, (seed ^ 0x4D0A1) & 0xFFFFFFFF, AE_CONFIRM_N)))
            if not all(usable_rollouts(st) for st in fresh.values()):
                return None if note is None else (*cur, note, fresh_all)
            fresh_all.update(fresh)
            good = [a for a in doms if dominates(fresh[a], fresh[cur[0]])]
            if good:
                a = max(good, key=lambda x: (round(fresh[x]["clean"], 3), -fresh[x]["deaths"]))
                note = ("dominated", f"原首选在复测里被这一项在无人阵亡胜率、阵亡、血线、压力线四项上同时压过，自动换掉")
                cur = (a, fresh[a])
            elif note is not None:
                cur = (cur[0], fresh[cur[0]])
    if cur[0] == pick:
        return None
    return cur[0], cur[1], note, fresh_all
